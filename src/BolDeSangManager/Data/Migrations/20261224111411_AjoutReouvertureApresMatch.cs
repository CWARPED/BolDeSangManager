using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BolDeSangManager.Data.Migrations
{
    /// <inheritdoc />
    public partial class AjoutReouvertureApresMatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CoutRecrutementPaye",
                table: "TeamPlayers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecruteApresMatchId",
                table: "TeamPlayers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RenvoyeApresMatchId",
                table: "TeamPlayers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApresMatchRouvertDomicileLe",
                table: "MatchSheets",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApresMatchRouvertExterieurLe",
                table: "MatchSheets",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CoutRecrutementPaye",
                table: "TeamPlayers");

            migrationBuilder.DropColumn(
                name: "RecruteApresMatchId",
                table: "TeamPlayers");

            migrationBuilder.DropColumn(
                name: "RenvoyeApresMatchId",
                table: "TeamPlayers");

            migrationBuilder.DropColumn(
                name: "ApresMatchRouvertDomicileLe",
                table: "MatchSheets");

            migrationBuilder.DropColumn(
                name: "ApresMatchRouvertExterieurLe",
                table: "MatchSheets");
        }
    }
}
