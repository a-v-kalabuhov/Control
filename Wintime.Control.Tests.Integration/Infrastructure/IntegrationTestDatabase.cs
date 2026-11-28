using Npgsql;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Lease конкретной тестовой БД общего сервера. Никогда не останавливает контейнер.
/// DisposeAsync очищает пул физических соединений своей строки подключения
/// и удаляет только выданную БД; повторный вызов безопасен.
/// </summary>
internal sealed class IntegrationTestDatabase : IAsyncDisposable
{
    private readonly string _adminConnectionString;
    private int _disposed;

    internal IntegrationTestDatabase(string adminConnectionString, string databaseName, string connectionString)
    {
        _adminConnectionString = adminConnectionString;
        DatabaseName = databaseName;
        ConnectionString = connectionString;
    }

    public string DatabaseName { get; }
    public string ConnectionString { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Exception? clearError = null;
        try
        {
            await using var releaseProbe = new NpgsqlConnection(ConnectionString);
            NpgsqlConnection.ClearPool(releaseProbe);
        }
        catch (Exception ex)
        {
            // Ошибка очистки пула не отменяет попытку DROP DATABASE.
            clearError = ex;
        }

        try
        {
            await using var admin = new NpgsqlConnection(_adminConnectionString);
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{DatabaseName}\" WITH (FORCE)", admin);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception dropError)
        {
            if (clearError != null)
                throw new AggregateException(
                    $"Ошибки удаления тестовой БД '{DatabaseName}'.", clearError, dropError);
            throw;
        }

        if (clearError != null)
            throw new InvalidOperationException(
                $"БД '{DatabaseName}' удалена, но очистка пула завершилась ошибкой.", clearError);
    }
}
