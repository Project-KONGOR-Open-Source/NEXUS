using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MERRICK.DatabaseContext.Migrations;

/// <inheritdoc />
public partial class _20261213105523_AddMatchLeaves : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MatchLeaves",
            schema: "stat",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                TimestampRecorded = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                AccountID = table.Column<int>(type: "int", nullable: false),
                MatchID = table.Column<int>(type: "int", nullable: false),
                StatisticsType = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MatchLeaves", x => x.ID);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MatchLeaves_AccountID_MatchID",
            schema: "stat",
            table: "MatchLeaves",
            columns: new[] { "AccountID", "MatchID" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "MatchLeaves",
            schema: "stat");
    }
}
