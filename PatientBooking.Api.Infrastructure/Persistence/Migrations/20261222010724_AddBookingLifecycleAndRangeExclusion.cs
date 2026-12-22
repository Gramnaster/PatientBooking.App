using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace PatientBooking.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddBookingLifecycleAndRangeExclusion : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Fail fast instead of queueing every booking query behind the table lock.
        migrationBuilder.Sql("SET LOCAL lock_timeout = '10s';");

        // GiST equality on an integer column needs btree_gist.
        migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AppointmentEndUtc",
            table: "Bookings",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CheckedInAtUtc",
            table: "Bookings",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CompletedAtUtc",
            table: "Bookings",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ConsultationStartedAtUtc",
            table: "Bookings",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Status",
            table: "Bookings",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "Scheduled");

        migrationBuilder.Sql(
            """
            UPDATE "Bookings"
            SET "Status" = CASE WHEN "DeletedAtUtc" IS NOT NULL THEN 'Cancelled' ELSE 'Scheduled' END,
                "AppointmentEndUtc" = "AppointmentStartUtc" + interval '30 minutes';
            """);

        migrationBuilder.AlterColumn<DateTimeOffset>(
            name: "AppointmentEndUtc",
            table: "Bookings",
            type: "timestamp with time zone",
            nullable: false,
            oldClrType: typeof(DateTimeOffset),
            oldType: "timestamp with time zone",
            oldNullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Bookings_AppointmentEndAfterStart",
            table: "Bookings",
            sql: "\"AppointmentEndUtc\" > \"AppointmentStartUtc\"");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Bookings_CancelledIffDeleted",
            table: "Bookings",
            sql: "(\"DeletedAtUtc\" IS NOT NULL) = (\"Status\" = 'Cancelled')");

        migrationBuilder.AddColumn<NpgsqlRange<DateTimeOffset>>(
            name: "AppointmentPeriod",
            table: "Bookings",
            type: "tstzrange",
            nullable: false,
            computedColumnSql: "tstzrange(\"AppointmentStartUtc\", \"AppointmentEndUtc\", '[)')",
            stored: true);

        // Names the offending rows, which the constraint's own error would report less clearly.
        migrationBuilder.Sql(
            """
            DO $$
            DECLARE
                clash record;
            BEGIN
                SELECT a."Id" AS first_id, b."Id" AS second_id, a."ClinicId" AS clinic_id
                INTO clash
                FROM "Bookings" a
                JOIN "Bookings" b
                    ON b."ClinicId" = a."ClinicId"
                    AND b."Id" > a."Id"
                    AND b."AppointmentPeriod" && a."AppointmentPeriod"
                WHERE a."DeletedAtUtc" IS NULL AND a."Status" <> 'NoShow'
                    AND b."DeletedAtUtc" IS NULL AND b."Status" <> 'NoShow'
                LIMIT 1;

                IF FOUND THEN
                    RAISE EXCEPTION 'Cannot add the booking overlap constraint: bookings % and % at clinic % overlap. Cancel or move one, then rerun the migration.',
                        clash.first_id, clash.second_id, clash.clinic_id;
                END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "IX_Bookings_ClinicId_AppointmentStartUtc",
            table: "Bookings");

        migrationBuilder.Sql(
            """
            ALTER TABLE "Bookings"
            ADD CONSTRAINT "EX_Bookings_ClinicId_AppointmentPeriod"
            EXCLUDE USING gist ("ClinicId" WITH =, "AppointmentPeriod" WITH &&)
            WHERE ("DeletedAtUtc" IS NULL AND "Status" <> 'NoShow');
            """);

        migrationBuilder.CreateIndex(
            name: "IX_Bookings_ClinicId_AppointmentDateUtc",
            table: "Bookings",
            columns: new[] { "ClinicId", "AppointmentDateUtc" },
            filter: "\"DeletedAtUtc\" IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("SET LOCAL lock_timeout = '10s';");

        migrationBuilder.Sql(
            """ALTER TABLE "Bookings" DROP CONSTRAINT "EX_Bookings_ClinicId_AppointmentPeriod";""");

        migrationBuilder.DropIndex(
            name: "IX_Bookings_ClinicId_AppointmentDateUtc",
            table: "Bookings");

        migrationBuilder.DropColumn(
            name: "AppointmentPeriod",
            table: "Bookings");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Bookings_AppointmentEndAfterStart",
            table: "Bookings");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Bookings_CancelledIffDeleted",
            table: "Bookings");

        migrationBuilder.DropColumn(
            name: "AppointmentEndUtc",
            table: "Bookings");

        migrationBuilder.DropColumn(
            name: "CheckedInAtUtc",
            table: "Bookings");

        migrationBuilder.DropColumn(
            name: "CompletedAtUtc",
            table: "Bookings");

        migrationBuilder.DropColumn(
            name: "ConsultationStartedAtUtc",
            table: "Bookings");

        migrationBuilder.DropColumn(
            name: "Status",
            table: "Bookings");

        // Fails if live bookings now share a start time, such as a NoShow and its rebooking.
        migrationBuilder.CreateIndex(
            name: "IX_Bookings_ClinicId_AppointmentStartUtc",
            table: "Bookings",
            columns: new[] { "ClinicId", "AppointmentStartUtc" },
            unique: true,
            filter: "\"DeletedAtUtc\" IS NULL");
    }
}
