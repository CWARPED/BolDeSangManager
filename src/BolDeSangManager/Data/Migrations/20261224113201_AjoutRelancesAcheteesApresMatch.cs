using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BolDeSangManager.Data.Migrations
{
    /// <inheritdoc />
    public partial class AjoutRelancesAcheteesApresMatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CoutRelancesDomicile",
                table: "MatchSheets",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CoutRelancesExterieur",
                table: "MatchSheets",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RelancesAcheteesDomicile",
                table: "MatchSheets",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RelancesAcheteesExterieur",
                table: "MatchSheets",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CoutRelancesDomicile",
                table: "MatchSheets");

            migrationBuilder.DropColumn(
                name: "CoutRelancesExterieur",
                table: "MatchSheets");

            migrationBuilder.DropColumn(
                name: "RelancesAcheteesDomicile",
                table: "MatchSheets");

            migrationBuilder.DropColumn(
                name: "RelancesAcheteesExterieur",
                table: "MatchSheets");
        }
    }
}
