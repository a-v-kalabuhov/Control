using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Tasks;
using Control.Core.DTOs.ProductType;
using Control.Core.Entities;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Tasks;

[Collection("Integration")]
public class TaskPartWeightApiTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public TaskPartWeightApiTests(IntegrationTestFactory factory) => _factory = factory;

    private async Task<HttpClient> ClientAsync()
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    private async Task<(Guid ImmId, Guid MoldId, Guid ProductId, Guid TypeId)> SeedAsync(decimal weight)
    {
        var immId = await _factory.CreateFreshImmAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var suffix = Guid.NewGuid().ToString("N");
        var type = new ProductType { Article = $"W-{suffix}".ToUpperInvariant(), Name = "Весовой тип" };
        var product = new Product
        {
            ProductTypeId = type.Id, Article = "0", Name = "Деталь", FullArticle = type.Article + ".0",
            PartWeightGrams = weight, RunnerWeightGrams = 3
        };
        var mold = new Mold
        {
            ProductType = type, Name = "Весовая ПФ", FormId = $"WF-{suffix}", Cavities = 2
        };
        type.Products.Add(product);
        db.ProductTypes.Add(type);
        db.Molds.Add(mold);
        await db.SaveChangesAsync();
        return (immId, mold.Id, product.Id, type.Id);
    }

    private static CreateTaskRequestDto CreateRequest(Guid immId, Guid moldId, Guid productId) => new()
    {
        ImmId = immId, MoldId = moldId, ProductId = productId, PlanQuantity = 100,
        PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1), PlannedFullCycleSeconds = 60
    };

    private async Task SeedSuccessfulCycleAsync(Guid immId, Guid moldId, Guid taskId, decimal storedWeight)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.ImmCycles.Add(new ImmCycle
        {
            ImmId = immId, MoldId = moldId, TaskId = taskId, Cavities = 2, IsSuccessful = true,
            StartTime = DateTime.UtcNow.AddMinutes(-2), EndTime = DateTime.UtcNow.AddMinutes(-1), DurationSeconds = 60
        });
        var task = await db.ShiftTasks.FindAsync(taskId);
        task!.ActualMaterialWeightGrams = storedWeight;
        await db.SaveChangesAsync();
    }

    private async Task<Guid> AddProductAsync(Guid typeId, decimal partWeight, decimal runnerWeight)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var product = new Product
        {
            ProductTypeId = typeId, Article = "BLK", Name = "Чёрная деталь",
            FullArticle = $"SECOND-{Guid.NewGuid():N}", PartWeightGrams = partWeight, RunnerWeightGrams = runnerWeight
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product.Id;
    }

    [Fact]
    public async Task CreateTask_CopiesProductPartWeight()
    {
        var (immId, moldId, productId, _) = await SeedAsync(12.5m);
        var client = await ClientAsync();

        var response = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var task = await response.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        task!.PartWeightGrams.Should().Be(12.5m);
    }

    [Fact]
    public async Task CreateTask_ExplicitPartWeightOverridesProductDefault()
    {
        var (immId, moldId, productId, _) = await SeedAsync(12.5m);
        var client = await ClientAsync();
        var request = CreateRequest(immId, moldId, productId);
        request.PartWeightGrams = 14m;

        var response = await client.PostAsJsonAsync("/api/tasks", request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var task = await response.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        task!.PartWeightGrams.Should().Be(14m);
    }

    [Fact]
    public async Task ChangeProduct_RefreshesTaskPartWeightSnapshot()
    {
        var (immId, moldId, productId, typeId) = await SeedAsync(12.5m);
        Guid secondProductId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var second = new Product
            {
                ProductTypeId = typeId, Article = "BLK", Name = "Чёрная деталь",
                FullArticle = $"SECOND-{Guid.NewGuid():N}", PartWeightGrams = 30m
            };
            db.Products.Add(second);
            await db.SaveChangesAsync();
            secondProductId = second.Id;
        }
        var client = await ClientAsync();
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);

        var response = await client.PutAsJsonAsync($"/api/tasks/{task!.Id}",
            new UpdateTaskRequestDto { ProductId = secondProductId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var updated = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{task.Id}", JsonOptions);
        updated!.PartWeightGrams.Should().Be(30m);
    }

    [Fact]
    public async Task ChangeProduct_RecalculatesMaterialWithNewProductRunner()
    {
        var (immId, moldId, productId, typeId) = await SeedAsync(10m);
        var client = await ClientAsync();
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        await SeedSuccessfulCycleAsync(immId, moldId, task!.Id, storedWeight: 23m);
        var secondProductId = await AddProductAsync(typeId, partWeight: 30m, runnerWeight: 5m);

        var response = await client.PutAsJsonAsync($"/api/tasks/{task.Id}",
            new UpdateTaskRequestDto { ProductId = secondProductId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var updated = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{task.Id}", JsonOptions);
        updated!.PartWeightGrams.Should().Be(30m);
        updated.ActualMaterialWeightGrams.Should().Be(65m); // 2 детали × 30 г + литник нового изделия 5 г
    }

    [Fact]
    public async Task ChangeProductWithSamePartWeight_RecalculatesMaterialWithNewRunner()
    {
        var (immId, moldId, productId, typeId) = await SeedAsync(10m);
        var client = await ClientAsync();
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        await SeedSuccessfulCycleAsync(immId, moldId, task!.Id, storedWeight: 23m);
        var secondProductId = await AddProductAsync(typeId, partWeight: 10m, runnerWeight: 5m);

        var response = await client.PutAsJsonAsync($"/api/tasks/{task.Id}",
            new UpdateTaskRequestDto { ProductId = secondProductId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var updated = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{task.Id}", JsonOptions);
        updated!.PartWeightGrams.Should().Be(10m);
        updated.ActualMaterialWeightGrams.Should().Be(25m);
    }

    [Fact]
    public async Task CreateTask_CopiesProductRunnerWeight_ExplicitValueWins()
    {
        var (immId, moldId, productId, _) = await SeedAsync(10m);
        var client = await ClientAsync();
        var request = CreateRequest(immId, moldId, productId);

        var copied = await (await client.PostAsJsonAsync("/api/tasks", request)).Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        request.RunnerWeightGrams = 1.5m;
        var explicitValue = await (await client.PostAsJsonAsync("/api/tasks", request)).Content.ReadFromJsonAsync<TaskDto>(JsonOptions);

        copied!.RunnerWeightGrams.Should().Be(3m);
        explicitValue!.RunnerWeightGrams.Should().Be(1.5m);
    }

    [Fact]
    public async Task UpdateProductRunner_DoesNotChangeExistingTask()
    {
        var (immId, moldId, productId, typeId) = await SeedAsync(10m);
        var client = await ClientAsync();
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        await SeedSuccessfulCycleAsync(immId, moldId, task!.Id, storedWeight: 23m);

        var response = await client.PutAsJsonAsync($"/api/producttypes/{typeId}/products/{productId}",
            new UpdateProductRequestDto { RunnerWeightGrams = 5m });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var updated = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{task.Id}", JsonOptions);
        updated!.RunnerWeightGrams.Should().Be(3m);
        updated.ActualMaterialWeightGrams.Should().Be(23m);
    }

    [Fact]
    public async Task UpdateTaskRunner_RecalculatesMaterial_ForClosedTask()
    {
        var (immId, moldId, productId, _) = await SeedAsync(10m);
        var client = await ClientAsync();
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        await SeedSuccessfulCycleAsync(immId, moldId, task!.Id, storedWeight: 23m);
        (await client.PostAsJsonAsync($"/api/tasks/{task.Id}/close", new { closeReason = "тест" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await client.PutAsJsonAsync($"/api/tasks/{task.Id}",
            new UpdateTaskRequestDto { RunnerWeightGrams = 5m });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var updated = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{task.Id}", JsonOptions);
        updated!.ActualMaterialWeightGrams.Should().Be(25m); // 2 детали × 10 г + литник 5 г
    }

    [Fact]
    public async Task UpdateTaskRunner_Negative_BadRequest()
    {
        var (immId, moldId, productId, _) = await SeedAsync(10m);
        var client = await ClientAsync();
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);

        var response = await client.PutAsJsonAsync($"/api/tasks/{task!.Id}",
            new UpdateTaskRequestDto { RunnerWeightGrams = -1m });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SetProductRecipe_ChangesRunnerWeight_OnlyWhenPassed()
    {
        var (_, _, productId, typeId) = await SeedAsync(10m);
        var client = await ClientAsync();
        var url = $"/api/producttypes/{typeId}/products/{productId}/recipe";

        var kept = await (await client.PutAsJsonAsync(url, new { ingredients = Array.Empty<object>() }))
            .Content.ReadFromJsonAsync<ProductDto>(JsonOptions);
        var changed = await (await client.PutAsJsonAsync(url, new { ingredients = Array.Empty<object>(), runnerWeightGrams = 7.5m }))
            .Content.ReadFromJsonAsync<ProductDto>(JsonOptions);
        var negative = await client.PutAsJsonAsync(url, new { ingredients = Array.Empty<object>(), runnerWeightGrams = -1m });

        kept!.RunnerWeightGrams.Should().Be(3m);
        changed!.RunnerWeightGrams.Should().Be(7.5m);
        negative.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<Guid> SeedTaskWithOutputAsync(HttpClient client, int defectQuantity = 0)
    {
        var (immId, moldId, productId, _) = await SeedAsync(10m);
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        await SeedSuccessfulCycleAsync(immId, moldId, task!.Id, storedWeight: 23m);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var stored = await db.ShiftTasks.FindAsync(task.Id);
        stored!.ActualQuantity = 2;
        stored.DefectQuantity = defectQuantity;
        await db.SaveChangesAsync();
        return task.Id;
    }

    [Fact]
    public async Task ChangeCavities_WithOutput_AsksAndSavesNothing()
    {
        var client = await ClientAsync();
        var taskId = await SeedTaskWithOutputAsync(client);

        var response = await client.PutAsJsonAsync($"/api/tasks/{taskId}",
            new UpdateTaskRequestDto { Cavities = 1, Note = "не сохраняется" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var info = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outputRecalculation");
        info.GetProperty("currentQuantity").GetInt32().Should().Be(2);
        info.GetProperty("recalculatedQuantity").GetInt32().Should().Be(1);
        info.GetProperty("hasClosedShiftCycles").GetBoolean().Should().BeFalse();
        var task = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}", JsonOptions);
        task!.Cavities.Should().Be(2);
        task.Note.Should().BeNull();
    }

    [Theory]
    [InlineData(true, 1, 14)]  // 1 деталь × 10 г + литник 4 г
    [InlineData(false, 2, 24)] // циклы остались по 2 детали, вес литника изменён
    public async Task ChangeCavities_AppliesUserChoice(bool recalculate, int quantity, int material)
    {
        var client = await ClientAsync();
        var taskId = await SeedTaskWithOutputAsync(client);

        var response = await client.PutAsJsonAsync($"/api/tasks/{taskId}",
            new UpdateTaskRequestDto { Cavities = 1, RunnerWeightGrams = 4m, RecalculateOutput = recalculate });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var task = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}", JsonOptions);
        task!.Cavities.Should().Be(1);
        task.RunnerWeightGrams.Should().Be(4m);
        task.ActualQuantity.Should().Be(quantity);
        task.ActualMaterialWeightGrams.Should().Be(material);
    }

    [Fact]
    public async Task ChangeCavities_RecalculatedOutputBelowDefect_BadRequestAndNothingChanges()
    {
        var client = await ClientAsync();
        var taskId = await SeedTaskWithOutputAsync(client, defectQuantity: 2);

        var response = await client.PutAsJsonAsync($"/api/tasks/{taskId}",
            new UpdateTaskRequestDto { Cavities = 1, RecalculateOutput = true });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var task = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}", JsonOptions);
        task!.Cavities.Should().Be(2);
        task.ActualQuantity.Should().Be(2);
    }

    [Fact]
    public async Task UpdateTask_ClearsInjectionCycle()
    {
        var (immId, moldId, productId, _) = await SeedAsync(12.5m);
        var client = await ClientAsync();
        var request = CreateRequest(immId, moldId, productId);
        request.PlannedInjectionCycleSeconds = 25;
        var created = await client.PostAsJsonAsync("/api/tasks", request);
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);

        var response = await client.PutAsJsonAsync($"/api/tasks/{task!.Id}",
            new UpdateTaskRequestDto { ClearPlannedInjectionCycleSeconds = true });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var updated = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{task.Id}", JsonOptions);
        updated!.PlannedInjectionCycleSeconds.Should().BeNull();
    }

    [Fact]
    public async Task UpdateTask_RecalculatesAccumulatedMaterialFromCycles()
    {
        var (immId, moldId, productId, _) = await SeedAsync(10m);
        var client = await ClientAsync();
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            for (var i = 0; i < 2; i++)
            {
                db.ImmCycles.Add(new ImmCycle
                {
                    ImmId = immId, MoldId = moldId, TaskId = task!.Id, Cavities = 2, IsSuccessful = true,
                    StartTime = DateTime.UtcNow.AddMinutes(-i - 2), EndTime = DateTime.UtcNow.AddMinutes(-i - 1),
                    DurationSeconds = 60
                });
            }
            var stored = await db.ShiftTasks.FindAsync(task!.Id);
            stored!.ActualMaterialWeightGrams = 46; // 2 × (2 детали × 10 г + литник 3 г)
            await db.SaveChangesAsync();
        }

        var response = await client.PutAsJsonAsync($"/api/tasks/{task!.Id}",
            new UpdateTaskRequestDto { PartWeightGrams = 20 });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var updated = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{task.Id}", JsonOptions);
        updated!.ActualMaterialWeightGrams.Should().Be(86); // 2 × (2 детали × 20 г + литник 3 г)
    }

    [Fact]
    public async Task UpdateTask_AllowsPartWeightChangeForClosedTask()
    {
        var (immId, moldId, productId, _) = await SeedAsync(12.5m);
        var client = await ClientAsync();
        var created = await client.PostAsJsonAsync("/api/tasks", CreateRequest(immId, moldId, productId));
        var task = await created.Content.ReadFromJsonAsync<TaskDto>(JsonOptions);
        var closed = await client.PostAsJsonAsync($"/api/tasks/{task!.Id}/close", new { closeReason = "тест" });
        closed.StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await client.PutAsJsonAsync($"/api/tasks/{task.Id}",
            new UpdateTaskRequestDto { PartWeightGrams = 18.5m });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var updated = await client.GetFromJsonAsync<TaskDto>($"/api/tasks/{task.Id}", JsonOptions);
        updated!.Status.Should().Be(TaskStatus.Closed);
        updated.PartWeightGrams.Should().Be(18.5m);
    }
}
