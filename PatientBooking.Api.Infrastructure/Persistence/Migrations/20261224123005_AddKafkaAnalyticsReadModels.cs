using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PatientBooking.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261224123005_AddKafkaAnalyticsReadModels : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_OutboxMessages_CreatedAtUtc",
            table: "OutboxMessages");

        migrationBuilder.CreateTable(
            name: "ClinicDailyMetrics",
            columns: table => new
            {
                ClinicId = table.Column<int>(type: "integer", nullable: false),
                DateUtc = table.Column<DateOnly>(type: "date", nullable: false),
                CreatedCount = table.Column<int>(type: "integer", nullable: false),
                CheckedInCount = table.Column<int>(type: "integer", nullable: false),
                CompletedCount = table.Column<int>(type: "integer", nullable: false),
                CancelledCount = table.Column<int>(type: "integer", nullable: false),
                NoShowCount = table.Column<int>(type: "integer", nullable: false),
                TotalWaitSeconds = table.Column<long>(type: "bigint", nullable: false),
                WaitSampleCount = table.Column<int>(type: "integer", nullable: false),
                ConfirmedRevenue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ClinicDailyMetrics", x => new { x.ClinicId, x.DateUtc });
            });

        migrationBuilder.CreateTable(
            name: "ProcessedKafkaEvents",
            columns: table => new
            {
                ConsumerGroup = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                EventId = table.Column<Guid>(type: "uuid", nullable: false),
                ProcessedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProcessedKafkaEvents", x => new { x.ConsumerGroup, x.EventId });
            });

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_Transport_CreatedAtUtc",
            table: "OutboxMessages",
            columns: new[] { "Transport", "CreatedAtUtc" },
            filter: "\"DispatchedAtUtc\" IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ClinicDailyMetrics");

        migrationBuilder.DropTable(
            name: "ProcessedKafkaEvents");

        migrationBuilder.DropIndex(
            name: "IX_OutboxMessages_Transport_CreatedAtUtc",
            table: "OutboxMessages");

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_CreatedAtUtc",
            table: "OutboxMessages",
            column: "CreatedAtUtc",
            filter: "\"DispatchedAtUtc\" IS NULL");
    }
}
