using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Control.Tests.Integration.Migrations;

/// <summary>BL-55: задания получают вес литника своего изделия, накопленный расход не меняется.</summary>
public class TaskRunnerWeightMigrationTests : IAsyncLifetime
{
    private IntegrationTestDatabase? _db;

    public async Task InitializeAsync() =>
        _db = await IntegrationPostgresServer.CreateEmptyDatabaseAsync();

    public async Task DisposeAsync()
    {
        if (_db != null)
            await _db.DisposeAsync();
    }

    [Fact]
    public async Task Up_CopiesProductRunnerWeightToTask()
    {
        await using var db = new ControlDbContext(
            new DbContextOptionsBuilder<ControlDbContext>().UseNpgsql(_db!.ConnectionString).Options);
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith("_TaskRunnerWeight"));
        await migrator.MigrateAsync(all[all.IndexOf(target) - 1]);

        await using var conn = new NpgsqlConnection(_db!.ConnectionString);
        await conn.OpenAsync();
        await using (var seed = new NpgsqlCommand(@"
INSERT INTO ""Templates"" (""Id"",""Author"",""CreatedAt"",""IsActive"",""JsonConfig"",""Manufacturer"",""Model"",""Name"",""UpdatedAt"",""Version"")
VALUES (gen_random_uuid(),'t',now(),TRUE,'{}','m','m','tpl',now(),'1');
INSERT INTO ""Imms"" (""Id"",""CreatedAt"",""IsActive"",""Name"",""TemplateId"")
SELECT gen_random_uuid(),now(),TRUE,'ТПА-1',""Id"" FROM ""Templates"";
INSERT INTO ""ProductTypes"" (""Id"",""Article"",""CreatedAt"",""IsActive"",""Name"")
VALUES (gen_random_uuid(),'RUN',now(),TRUE,'Тип');
INSERT INTO ""Products"" (""Id"",""Article"",""CreatedAt"",""FullArticle"",""IsActive"",""Name"",""ProductTypeId"",""PartWeightGrams"",""RunnerWeightGrams"")
SELECT gen_random_uuid(),'0',now(),'RUN.0',TRUE,'Деталь',""Id"",10,2.5 FROM ""ProductTypes"";
INSERT INTO ""Molds"" (""Id"",""Cavities"",""CreatedAt"",""FormId"",""IsActive"",""MaxResourceCycles"",""Name"",""ProductTypeId"")
SELECT gen_random_uuid(),2,now(),'RUN-1',TRUE,100000,'Форма',""Id"" FROM ""ProductTypes"";
INSERT INTO ""ShiftTasks"" (""Id"",""ActualMaterialWeightGrams"",""ActualQuantity"",""CreatedAt"",""DefectQuantity"",""ImmId"",""MoldId"",""ProductId"",""PartWeightGrams"",""Cavities"",""PlanQuantity"",""PlannedDate"",""PlannedSetupMinutes"",""ReleaseBufferFixedMinutes"",""ReleaseBufferPercent"",""Status"",""WorkMode"")
SELECT gen_random_uuid(),22.5,2,now(),0,i.""Id"",m.""Id"",p.""Id"",10,2,100,current_date,0,0,0,0,0
FROM ""Imms"" i, ""Molds"" m, ""Products"" p;", conn))
            await seed.ExecuteNonQueryAsync();

        await migrator.MigrateAsync(target);

        await using var verify = new NpgsqlCommand(
            "SELECT \"RunnerWeightGrams\", \"ActualMaterialWeightGrams\" FROM \"ShiftTasks\"", conn);
        await using var reader = await verify.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetDecimal(0).Should().Be(2.5m);
        reader.GetDecimal(1).Should().Be(22.5m);
    }
}
