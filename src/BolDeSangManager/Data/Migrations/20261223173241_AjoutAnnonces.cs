using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BolDeSangManager.Data.Migrations
{
    /// <inheritdoc />
    public partial class AjoutAnnonces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "RecevoirAnnonces",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                // ⚠️ Corrigé à la main : le scaffolder écrit `false` et ignore
                // l'initialiseur C#. Les membres existants reçoivent les annonces
                // tant qu'ils ne les coupent pas dans leur profil.
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "Annonces",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Sujet = table.Column<string>(type: "TEXT", nullable: false),
                    Message = table.Column<string>(type: "TEXT", nullable: false),
                    EnvoyeeLe = table.Column<DateTime>(type: "TEXT", nullable: false),
                    AuteurId = table.Column<string>(type: "TEXT", nullable: true),
                    AuteurPseudo = table.Column<string>(type: "TEXT", nullable: false),
                    NombreDestinataires = table.Column<int>(type: "INTEGER", nullable: false),
                    NombreEchecs = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Annonces", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Annonces");

            migrationBuilder.DropColumn(
                name: "RecevoirAnnonces",
                table: "AspNetUsers");
        }
    }
}
