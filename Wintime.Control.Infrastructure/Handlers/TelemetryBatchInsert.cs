using Npgsql;
using NpgsqlTypes;

namespace Wintime.Control.Infrastructure.Handlers;

/// <summary>
/// Один параметризованный INSERT через многомерный unnest (PZP-39):
/// четыре массива, а не параметр на значение. Адресованный конфликт пропускает
/// повторные доставки (и повторы внутри команды), но не подавляет ошибки PK/FK/типов.
/// </summary>
public static class TelemetryBatchInsert
{
    public const string Sql = """
        INSERT INTO "Telemetry" ("StreamId", "Timestamp", "ValueNumeric", "ValueText")
        SELECT * FROM unnest(@streamIds, @timestamps, @numerics, @texts)
        ON CONFLICT ("StreamId", "Timestamp") DO NOTHING
        """;

    public static NpgsqlParameter[] CreateParameters(
        int[] streamIds, DateTime[] timestamps, decimal?[] numerics, string?[] texts)
    {
        if (Array.Exists(timestamps, t => t.Kind != DateTimeKind.Utc))
            throw new ArgumentException(
                "Timestamp телеметрии обязан иметь DateTimeKind.Utc.", nameof(timestamps));

        return
        [
            new NpgsqlParameter<int[]>("streamIds", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = streamIds },
            new NpgsqlParameter<DateTime[]>("timestamps", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = timestamps },
            new NpgsqlParameter<decimal?[]>("numerics", NpgsqlDbType.Array | NpgsqlDbType.Numeric) { Value = numerics },
            new NpgsqlParameter<string?[]>("texts", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = texts },
        ];
    }
}
