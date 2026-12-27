using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Control.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TaskRunnerWeight : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "RunnerWeightGrams",
                table: "ShiftTasks",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            // До BL-55 расчёты брали литник из изделия: копия с тем же значением не меняет накопленный расход.
            migrationBuilder.Sql("""
                UPDATE "ShiftTasks" AS t
                SET "RunnerWeightGrams" = p."RunnerWeightGrams"
                FROM "Products" AS p
                WHERE p."Id" = t."ProductId";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RunnerWeightGrams",
                table: "ShiftTasks");
        }
    }
}
