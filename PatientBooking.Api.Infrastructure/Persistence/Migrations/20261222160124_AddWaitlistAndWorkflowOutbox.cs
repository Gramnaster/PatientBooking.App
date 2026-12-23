using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PatientBooking.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261222160124_AddWaitlistAndWorkflowOutbox : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "InboxMessageConsumers",
            columns: table => new
            {
                MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                ConsumerName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                ProcessedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InboxMessageConsumers", x => new { x.MessageId, x.ConsumerName });
            });

        migrationBuilder.CreateTable(
            name: "OutboxMessages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Transport = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Destination = table.Column<string>(type: "text", nullable: false),
                MessageKey = table.Column<string>(type: "text", nullable: false),
                EventType = table.Column<string>(type: "text", nullable: false),
                SchemaVersion = table.Column<int>(type: "integer", nullable: false),
                Payload = table.Column<string>(type: "text", nullable: false),
                TraceParent = table.Column<string>(type: "text", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                DispatchedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                DispatchAttempts = table.Column<int>(type: "integer", nullable: false),
                NextAttemptAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastError = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OutboxMessages", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "WaitlistEntries",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ClinicId = table.Column<int>(type: "integer", nullable: false),
                PatientId = table.Column<int>(type: "integer", nullable: false),
                PreferredDateUtc = table.Column<DateOnly>(type: "date", nullable: false),
                DurationMinutes = table.Column<int>(type: "integer", nullable: false),
                Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                OfferedSlotStartUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                OfferedSlotEndUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                OfferExpiresAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WaitlistEntries", x => x.Id);
                table.CheckConstraint("CK_WaitlistEntries_OfferedHasSlot", "\"Status\" <> 'Offered' OR (\"OfferedSlotStartUtc\" IS NOT NULL AND \"OfferedSlotEndUtc\" IS NOT NULL AND \"OfferExpiresAtUtc\" IS NOT NULL)");
                table.ForeignKey(
                    name: "FK_WaitlistEntries_Clinics_ClinicId",
                    column: x => x.ClinicId,
                    principalTable: "Clinics",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_WaitlistEntries_Patients_PatientId",
                    column: x => x.PatientId,
                    principalTable: "Patients",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_CreatedAtUtc",
            table: "OutboxMessages",
            column: "CreatedAtUtc",
            filter: "\"DispatchedAtUtc\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_DispatchedAtUtc",
            table: "OutboxMessages",
            column: "DispatchedAtUtc",
            filter: "\"DispatchedAtUtc\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_WaitlistEntries_ClinicId_PatientId_PreferredDateUtc",
            table: "WaitlistEntries",
            columns: new[] { "ClinicId", "PatientId", "PreferredDateUtc" },
            unique: true,
            filter: "\"Status\" IN ('Waiting', 'Offered')");

        migrationBuilder.CreateIndex(
            name: "IX_WaitlistEntries_ClinicId_PreferredDateUtc_CreatedAtUtc_Id",
            table: "WaitlistEntries",
            columns: new[] { "ClinicId", "PreferredDateUtc", "CreatedAtUtc", "Id" },
            filter: "\"Status\" = 'Waiting'");

        migrationBuilder.CreateIndex(
            name: "IX_WaitlistEntries_PatientId",
            table: "WaitlistEntries",
            column: "PatientId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "InboxMessageConsumers");

        migrationBuilder.DropTable(
            name: "OutboxMessages");

        migrationBuilder.DropTable(
            name: "WaitlistEntries");
    }
}
