using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Wintime.Control.Tests.Integration.TelemetryStreams;

[Collection("Integration")]
public class TelemetryStreamResolverTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public TelemetryStreamResolverTests(IntegrationTestFactory factory) => _factory = factory;

    private ITelemetryStreamResolver Resolver =>
        _factory.Services.GetRequiredService<ITelemetryStreamResolver>();

    [Fact]
    public async Task ResolveForWrite_CreatesMissingStreamAndReusesIt()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var name = $"sig-{Guid.NewGuid():N}";

        var first = await Resolver.ResolveForWriteAsync(immId, new[] { name });
        var second = await Resolver.ResolveForWriteAsync(immId, new[] { name });

        first[name].Should().BeGreaterThan(0);
        second[name].Should().Be(first[name]);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        (await db.TelemetryStreams.CountAsync(s => s.ImmId == immId && s.ParameterName == name))
            .Should().Be(1);
    }

    [Fact]
    public async Task ResolveForWrite_CachesPositiveResultPermanently()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var name = $"sig-{Guid.NewGuid():N}";
        var resolved = await Resolver.ResolveForWriteAsync(immId, new[] { name });

        // Строка удалена «внешне» — кеш продолжает возвращать прежний Id без обращения к БД.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            await db.TelemetryStreams.Where(s => s.ImmId == immId && s.ParameterName == name)
                .ExecuteDeleteAsync();
        }

        var again = await Resolver.ResolveForWriteAsync(immId, new[] { name });
        again[name].Should().Be(resolved[name]);
    }

    [Fact]
    public async Task ResolveForRead_DoesNotCreateAndDoesNotCacheNegative()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var name = $"sig-{Guid.NewGuid():N}";

        (await Resolver.ResolveForReadAsync(immId, new[] { name })).Should().BeEmpty();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            db.TelemetryStreams.Should().NotBeNull();
            db.TelemetryStreams.Add(new Core.Entities.TelemetryStream { ImmId = immId, ParameterName = name });
            await db.SaveChangesAsync();
        }

        // Отрицательный результат не кешировался: поток, созданный «другим экземпляром», находится.
        var after = await Resolver.ResolveForReadAsync(immId, new[] { name });
        after.Should().ContainKey(name);
    }

    [Fact]
    public async Task ResolveForWrite_ConcurrentCreation_ResolvesToSingleStream()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var name = $"sig-{Guid.NewGuid():N}";

        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => Resolver.ResolveForWriteAsync(immId, new[] { name })));

        var ids = results.Select(r => r[name]).Distinct().ToArray();
        ids.Should().HaveCount(1);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        (await db.TelemetryStreams.CountAsync(s => s.ImmId == immId && s.ParameterName == name))
            .Should().Be(1);
    }
}
