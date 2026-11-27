using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wintime.Control.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OptimizeTelemetryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Telemetry_Imm_Param_Time",
                table: "Telemetry");

            migrationBuilder.DropIndex(
                name: "IX_Telemetry_ImmId_Timestamp",
                table: "Telemetry");

            migrationBuilder.DropIndex(
                name: "IX_Telemetry_ParameterName",
                table: "Telemetry");

            migrationBuilder.CreateIndex(
                name: "IX_Telemetry_ImmId_Timestamp_ParameterName",
                table: "Telemetry",
                columns: new[] { "ImmId", "Timestamp", "ParameterName" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Telemetry_ImmId_Timestamp_ParameterName",
                table: "Telemetry");

            migrationBuilder.CreateIndex(
                name: "IX_Telemetry_Imm_Param_Time",
                table: "Telemetry",
                columns: new[] { "ImmId", "ParameterName", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_Telemetry_ImmId_Timestamp",
                table: "Telemetry",
                columns: new[] { "ImmId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_Telemetry_ParameterName",
                table: "Telemetry",
                column: "ParameterName");
        }
    }
}
