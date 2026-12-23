using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BolDeSangManager.Data.Migrations
{
    /// <inheritdoc />
    public partial class AjoutChoixAnnulesParCorrection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChoixAnnulesDomicile",
                table: "MatchSheets",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ChoixAnnulesExterieur",
                table: "MatchSheets",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChoixAnnulesDomicile",
                table: "MatchSheets");

            migrationBuilder.DropColumn(
                name: "ChoixAnnulesExterieur",
                table: "MatchSheets");
        }
    }
}
