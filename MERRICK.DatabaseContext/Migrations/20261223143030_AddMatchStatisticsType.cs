using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MERRICK.DatabaseContext.Migrations;

/// <inheritdoc />
public partial class _20261223143030_AddMatchStatisticsType : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "StatisticsType",
            schema: "stat",
            table: "MatchParticipantStatistics",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_MatchParticipantStatistics_AccountID_StatisticsType",
            schema: "stat",
            table: "MatchParticipantStatistics",
            columns: new[] { "AccountID", "StatisticsType" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_MatchParticipantStatistics_AccountID_StatisticsType",
            schema: "stat",
            table: "MatchParticipantStatistics");

        migrationBuilder.DropColumn(
            name: "StatisticsType",
            schema: "stat",
            table: "MatchParticipantStatistics");
    }
}
