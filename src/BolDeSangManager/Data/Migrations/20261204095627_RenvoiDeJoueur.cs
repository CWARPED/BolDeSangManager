using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BolDeSangManager.Migrations
{
    /// <inheritdoc />
    public partial class RenvoiDeJoueur : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "RenvoyeLe",
                table: "TeamPlayers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MinJoueursApresRenvoi",
                table: "RulesVersions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // LRB Saison 3 : pas de renvoi qui laisse moins de 11 joueurs
            // éligibles. Les versions Blood Bowl existantes prennent 11 (le
            // défaut SQL 0 = « aucun minimum » ne vaut que pour Dungeon Bowl).
            // Idempotent : ne touche que les versions encore à 0.
            migrationBuilder.Sql(
                "UPDATE RulesVersions SET MinJoueursApresRenvoi = 11 " +
                "WHERE MinJoueursApresRenvoi = 0 " +
                "AND GameId IN (SELECT Id FROM Games WHERE Type = 0);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RenvoyeLe",
                table: "TeamPlayers");

            migrationBuilder.DropColumn(
                name: "MinJoueursApresRenvoi",
                table: "RulesVersions");
        }
    }
}
