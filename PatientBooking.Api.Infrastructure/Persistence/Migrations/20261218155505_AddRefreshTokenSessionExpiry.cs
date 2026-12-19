using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PatientBooking.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddRefreshTokenSessionExpiry : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SessionExpiresAtUtc",
            table: "RefreshTokens",
            type: "datetimeoffset",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SessionExpiresAtUtc",
            table: "RefreshTokens");
    }
}
