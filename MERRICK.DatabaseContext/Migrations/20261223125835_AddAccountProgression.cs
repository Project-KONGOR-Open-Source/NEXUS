using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MERRICK.DatabaseContext.Migrations;

/// <inheritdoc />
public partial class _20261223125835_AddAccountProgression : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "TotalLevel",
            schema: "core",
            table: "Users");

        migrationBuilder.AddColumn<string>(
            name: "AccountProgression",
            schema: "stat",
            table: "MatchParticipantStatistics",
            type: "nvarchar(max)",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AccountProgression",
            schema: "stat",
            table: "MatchParticipantStatistics");

        migrationBuilder.AddColumn<int>(
            name: "TotalLevel",
            schema: "core",
            table: "Users",
            type: "int",
            nullable: false,
            defaultValue: 0);
    }
}
