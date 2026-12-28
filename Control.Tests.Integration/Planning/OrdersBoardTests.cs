using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Order;
using Control.Core.DTOs.Planning;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Planning;

/// <summary>PZP-07e: план-график по заказам — состав заказов, срок по поясу завода, покрытие и предупреждения.</summary>
[Collection("Integration")]
public class OrdersBoardTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public OrdersBoardTests(IntegrationTestFactory factory) => _factory = factory;

    // Enum-статусы приходят строками (JsonStringEnumConverter в Program.cs)
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private async Task<HttpClient> ClientAsync(string login = "test_manager", string password = "Manager123!")
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, login, password);
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    private static string Url(DateTime from, DateTime to) =>
        $"/api/planning/orders-board?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";

    private async Task<OrdersBoardDto> GetAsync(Guid? orderId = null)
    {
        var client = await ClientAsync();
        var response = await client.GetAsync(Url(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(6))
            + (orderId == null ? "" : $"&orderId={orderId}"));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<OrdersBoardDto>(JsonOptions))!;
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<Guid> SeedOrderAsync(int quantity, DateTime dueDate, OrderStatus status = OrderStatus.Active)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var order = new Order
        {
            Number = $"ORD-{Guid.NewGuid():N}"[..12], DueDate = dueDate, Quantity = quantity, Status = status,
            ProductId = _factory.TestProductId
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    private async Task<Guid> SeedMoldAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var mold = new Mold
        {
            Name = "M-07a", FormId = $"FORM-{Guid.NewGuid():N}", Cavities = 2, IsActive = true,
            ProductTypeId = _factory.TestProductTypeId
        };
        db.Molds.Add(mold);
        await db.SaveChangesAsync();
        return mold.Id;
    }

    // План 100 шт, 2 гнезда, эталон 60 с → выпуск 50 × 60 = 3000 с; наладка 30 мин; буфер 0
    private async Task<Guid> SeedTaskAsync(Guid immId, Guid moldId, Action<ShiftTask> setup)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var task = new ShiftTask
        {
            ImmId = immId, MoldId = moldId, ProductId = _factory.TestProductId, PlanQuantity = 100, Cavities = 2, PlannedFullCycleSeconds = 60,
            PlannedSetupMinutes = 30, Status = TaskStatus.Planned,
            PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow), PlannedSetupStartTime = new TimeOnly(10, 0)
        };
        setup(task);
        db.ShiftTasks.Add(task);
        await db.SaveChangesAsync();
        return task.Id;
    }

    [Fact]
    public async Task Active_order_has_its_task_on_board_with_coverage_and_shortage()
    {
        var orderId = await SeedOrderAsync(400, DateTime.UtcNow.Date.AddDays(10));
        var immId = await _factory.CreateFreshImmAsync();
        var taskId = await SeedTaskAsync(immId, await SeedMoldAsync(), t =>
        {
            t.PlannedDate = Today.AddDays(1);
            t.OrderId = orderId;
        });

        var data = await GetAsync();

        var order = data.Orders.Single(o => o.Id == orderId);
        order.CoveredQuantity.Should().Be(100);
        order.ShortageQuantity.Should().Be(300);
        order.ForecastAt.Should().BeNull();
        order.LateSeconds.Should().BeNull();
        var item = data.Board.Rows.Single(r => r.Imm.Id == immId).Tasks.Single();
        item.Task.OrderId.Should().Be(orderId);
        var mark = order.Tasks.Single();
        mark.TaskId.Should().Be(taskId);
        mark.EndAt.Should().Be(item.Plan.BufferEnd);
        (mark.PlanPercent, mark.TotalPercent, mark.FactPercent).Should().Be((25d, 25d, (double?)null));
    }

    [Fact]
    public async Task Due_is_start_of_due_date_by_factory_clock_and_task_ending_after_it_is_late()
    {
        var due = DateTime.UtcNow.Date.AddDays(2); // так срок сохраняет форма заказа: полночь UTC
        var orderId = await SeedOrderAsync(100, due);
        await SeedTaskAsync(await _factory.CreateFreshImmAsync(), await SeedMoldAsync(), t =>
        {
            t.PlannedDate = DateOnly.FromDateTime(due);
            t.OrderId = orderId;
        });
        DateTime expected;
        using (var scope = _factory.Services.CreateScope())
        {
            var schedule = await scope.ServiceProvider.GetRequiredService<IFactoryClock>().GetScheduleAsync(default);
            expected = schedule.PlannedStartUtc(DateOnly.FromDateTime(due), TimeOnly.MinValue);
        }

        var order = (await GetAsync()).Orders.Single(o => o.Id == orderId);

        order.DueDate.Should().Be(DateOnly.FromDateTime(due));
        order.DueAt.Should().Be(expected);
        order.ShortageQuantity.Should().Be(0);
        // 10:00 + наладка 30 мин + выпуск 50 мин от начала даты срока
        order.LateSeconds.Should().Be((long)TimeSpan.FromMinutes(11 * 60 + 20).TotalSeconds);
        order.Tasks.Single().IsLate.Should().BeTrue();
        order.ForecastAt.Should().Be(order.Tasks.Single().EndAt);
        order.ForecastDate.Should().Be(order.DueDate);
    }

    [Fact]
    public async Task Inactive_orders_are_listed_only_with_tasks_on_board_and_give_no_warnings()
    {
        var past = DateTime.UtcNow.Date.AddDays(-3);
        var withoutTasks = await SeedOrderAsync(500, past, OrderStatus.Cancelled);
        var withTask = await SeedOrderAsync(500, past, OrderStatus.Cancelled);
        var activeEmpty = await SeedOrderAsync(500, past);
        await SeedTaskAsync(await _factory.CreateFreshImmAsync(), await SeedMoldAsync(), t =>
        {
            t.PlannedDate = Today.AddDays(1);
            t.OrderId = withTask;
        });

        var orders = (await GetAsync()).Orders;

        orders.Should().NotContain(o => o.Id == withoutTasks);
        var cancelled = orders.Single(o => o.Id == withTask);
        (cancelled.ShortageQuantity, cancelled.LateSeconds).Should().Be((0, (long?)null));
        cancelled.Tasks.Single().IsLate.Should().BeFalse();
        cancelled.ForecastAt.Should().BeNull();
        orders.Single(o => o.Id == activeEmpty).ShortageQuantity.Should().Be(500);
        orders.Select(o => o.DueAt).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task Requested_order_is_listed_even_when_inactive_and_without_tasks_on_board()
    {
        var requested = await SeedOrderAsync(500, DateTime.UtcNow.Date.AddDays(-30), OrderStatus.Completed);
        var other = await SeedOrderAsync(500, DateTime.UtcNow.Date.AddDays(-30), OrderStatus.Completed);

        var orders = (await GetAsync(requested)).Orders;

        orders.Should().ContainSingle(o => o.Id == requested);
        orders.Should().NotContain(o => o.Id == other);
    }

    [Fact]
    public async Task Orders_list_and_details_show_the_same_forecast_as_the_board()
    {
        var late = await SeedOrderAsync(100, DateTime.UtcNow.Date.AddDays(-2));
        var short_ = await SeedOrderAsync(101, DateTime.UtcNow.Date.AddDays(30));
        var cancelled = await SeedOrderAsync(100, DateTime.UtcNow.Date.AddDays(30), OrderStatus.Cancelled);
        foreach (var orderId in new[] { late, short_, cancelled })
            await SeedTaskAsync(await _factory.CreateFreshImmAsync(), await SeedMoldAsync(), t =>
            {
                t.PlannedDate = Today.AddDays(1);
                t.OrderId = orderId;
            });

        var board = (await GetAsync()).Orders;
        var client = await ClientAsync();
        var list = (await client.GetFromJsonAsync<List<OrderDto>>("/api/orders", JsonOptions))!;
        var details = (await client.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{late}", JsonOptions))!;

        var row = list.Single(o => o.Id == late);
        row.ForecastDate.Should().NotBeNull().And.Be(board.Single(o => o.Id == late).ForecastDate);
        row.ForecastIsLate.Should().BeTrue();
        details.ForecastDate.Should().Be(row.ForecastDate);
        list.Single(o => o.Id == short_).ForecastDate.Should().BeNull();
        list.Single(o => o.Id == cancelled).ForecastDate.Should().BeNull();
    }

    [Fact]
    public async Task Order_warnings_are_the_problem_orders_of_the_board()
    {
        var shortage = await SeedOrderAsync(500, DateTime.UtcNow.Date.AddDays(40));
        var cancelled = await SeedOrderAsync(500, DateTime.UtcNow.Date.AddDays(40), OrderStatus.Cancelled);
        var healthy = await SeedOrderAsync(100, DateTime.UtcNow.Date.AddDays(40));
        var late = await SeedOrderAsync(100, DateTime.UtcNow.Date.AddDays(-2));
        foreach (var orderId in new[] { healthy, late })
            await SeedTaskAsync(await _factory.CreateFreshImmAsync(), await SeedMoldAsync(), t =>
            {
                t.PlannedDate = Today.AddDays(1);
                t.OrderId = orderId;
            });

        var client = await ClientAsync("test_observer", "Observer123!");
        var warnings = (await client.GetFromJsonAsync<List<BoardOrderDto>>("/api/planning/order-warnings", JsonOptions))!;

        warnings.Should().Contain(o => o.Id == shortage && o.ShortageQuantity == 500 && o.LateSeconds == null);
        warnings.Should().Contain(o => o.Id == late && o.ShortageQuantity == 0 && o.LateSeconds > 0);
        warnings.Should().NotContain(o => o.Id == cancelled || o.Id == healthy);
        warnings.Select(o => o.Id).Should().Equal((await GetAsync()).Orders
            .Where(o => o.ShortageQuantity > 0 || o.LateSeconds != null).Select(o => o.Id));

        var adjuster = await ClientAsync("test_adjuster", "Adjuster123!");
        (await adjuster.GetAsync("/api/planning/order-warnings")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Order_card_explains_the_shortage_shown_on_the_board()
    {
        var orderId = await SeedOrderAsync(400, DateTime.UtcNow.Date.AddDays(40));
        var cancelledId = await SeedOrderAsync(400, DateTime.UtcNow.Date.AddDays(40), OrderStatus.Cancelled);
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await SeedMoldAsync();
        await SeedTaskAsync(immId, moldId, t => { t.PlannedDate = Today.AddDays(1); t.OrderId = orderId; });
        await SeedTaskAsync(immId, moldId, t =>
        {
            t.OrderId = orderId;
            t.Status = TaskStatus.Completed;
            t.PlanQuantity = 200;
            t.ActualQuantity = 200;
            t.DefectQuantity = 15;
            t.SetupStartedAt = DateTime.UtcNow.AddHours(-5);
            t.StartedAt = DateTime.UtcNow.AddHours(-4);
            t.CompletedAt = DateTime.UtcNow.AddHours(-1);
        });

        var client = await ClientAsync();
        var card = (await client.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{orderId}", JsonOptions))!;
        var cancelled = (await client.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{cancelledId}", JsonOptions))!;
        var board = (await GetAsync()).Orders.Single(o => o.Id == orderId);

        (card.FinishedGoodQuantity, card.UnfinishedPlanQuantity, card.ShortageQuantity).Should().Be((185, 100, 115));
        board.CoveredQuantity.Should().Be(card.FinishedGoodQuantity + card.UnfinishedPlanQuantity);
        board.ShortageQuantity.Should().Be(card.ShortageQuantity);
        cancelled.ShortageQuantity.Should().Be(0);
    }

    [Fact]
    public async Task Bad_period_is_rejected()
    {
        var client = await ClientAsync();
        var now = DateTime.UtcNow;

        (await client.GetAsync(Url(now, now))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync(Url(now, now.AddDays(63)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("test_observer", "Observer123!", HttpStatusCode.OK)]
    [InlineData("test_adjuster", "Adjuster123!", HttpStatusCode.Forbidden)]
    public async Task Access_by_role(string login, string password, HttpStatusCode expected)
    {
        var client = await ClientAsync(login, password);

        var response = await client.GetAsync(Url(DateTime.UtcNow, DateTime.UtcNow.AddDays(7)));

        response.StatusCode.Should().Be(expected);
    }
}
