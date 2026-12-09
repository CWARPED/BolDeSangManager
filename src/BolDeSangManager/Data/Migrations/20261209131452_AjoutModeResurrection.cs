using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BolDeSangManager.Data.Migrations
{
    /// <inheritdoc />
    public partial class AjoutModeResurrection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "SansEffetEquipe",
                table: "MatchSheets",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ModeResurrection",
                table: "Leagues",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SansEffetEquipe",
                table: "MatchSheets");

            migrationBuilder.DropColumn(
                name: "ModeResurrection",
                table: "Leagues");
        }
    }
}
