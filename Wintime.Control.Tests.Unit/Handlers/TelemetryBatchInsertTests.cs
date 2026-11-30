using FluentAssertions;
using NpgsqlTypes;
using Wintime.Control.Infrastructure.Handlers;
using Xunit;

namespace Wintime.Control.Tests.Unit.Handlers;

public class TelemetryBatchInsertTests
{
    private static Npgsql.NpgsqlParameter[] CreateParams(DateTime? timestamp = null) =>
        TelemetryBatchInsert.CreateParameters(
            [1], [timestamp ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)],
            [1.5m], [null]);

    [Fact]
    public void Sql_IsAddressedOnConflictDoNothing()
    {
        TelemetryBatchInsert.Sql.Should().Contain("ON CONFLICT (\"StreamId\", \"Timestamp\") DO NOTHING");
    }

    [Fact]
    public void Parameters_HaveExplicitArrayTypes()
    {
        var parameters = CreateParams();
        parameters.Should().HaveCount(4);
        parameters.Single(p => p.ParameterName == "streamIds").NpgsqlDbType
            .Should().Be(NpgsqlDbType.Array | NpgsqlDbType.Integer);
        parameters.Single(p => p.ParameterName == "timestamps").NpgsqlDbType
            .Should().Be(NpgsqlDbType.Array | NpgsqlDbType.TimestampTz);
        parameters.Single(p => p.ParameterName == "numerics").NpgsqlDbType
            .Should().Be(NpgsqlDbType.Array | NpgsqlDbType.Numeric);
        parameters.Single(p => p.ParameterName == "texts").NpgsqlDbType
            .Should().Be(NpgsqlDbType.Array | NpgsqlDbType.Text);
    }

    [Fact]
    public void Parameters_NonUtcTimestamp_ThrowsBeforeSql()
    {
        var actUnspecified = () => CreateParams(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified));
        var actLocal = () => CreateParams(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local));
        actUnspecified.Should().Throw<ArgumentException>();
        actLocal.Should().Throw<ArgumentException>();
    }
}
