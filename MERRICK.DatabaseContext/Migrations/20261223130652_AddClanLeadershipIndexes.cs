using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MERRICK.DatabaseContext.Migrations;

/// <inheritdoc />
public partial class _20261223130652_AddClanLeadershipIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Clans_Name_Tag",
            schema: "core",
            table: "Clans");

        migrationBuilder.CreateIndex(
            name: "IX_Clans_Name",
            schema: "core",
            table: "Clans",
            column: "Name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Clans_Tag",
            schema: "core",
            table: "Clans",
            column: "Tag",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Accounts_ClanID_ClanTier",
            schema: "core",
            table: "Accounts",
            columns: new[] { "ClanID", "ClanTier" },
            unique: true,
            filter: "[ClanTier] = 3");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Clans_Name",
            schema: "core",
            table: "Clans");

        migrationBuilder.DropIndex(
            name: "IX_Clans_Tag",
            schema: "core",
            table: "Clans");

        migrationBuilder.DropIndex(
            name: "IX_Accounts_ClanID_ClanTier",
            schema: "core",
            table: "Accounts");

        migrationBuilder.CreateIndex(
            name: "IX_Clans_Name_Tag",
            schema: "core",
            table: "Clans",
            columns: new[] { "Name", "Tag" },
            unique: true);
    }
}
