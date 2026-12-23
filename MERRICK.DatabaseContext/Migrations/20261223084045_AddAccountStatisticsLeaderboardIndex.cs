using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MERRICK.DatabaseContext.Migrations;

/// <inheritdoc />
public partial class _20261223084045_AddAccountStatisticsLeaderboardIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_AccountStatistics_Type_SkillRating",
            schema: "stat",
            table: "AccountStatistics",
            columns: new[] { "Type", "SkillRating" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_AccountStatistics_Type_SkillRating",
            schema: "stat",
            table: "AccountStatistics");
    }
}
