using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BolDeSangManager.Migrations
{
    /// <summary>
    /// Plafond de recrues offertes (« Maîtres de la Non-Vie »,
    /// <c>TeamTypeSpecialRules.LimiteParApresMatch</c>) : rattrapage joué UNE
    /// seule fois, en remplacement du code du DbSeeder qui le rejouait à chaque
    /// démarrage.
    ///
    /// Pourquoi : l'AddColumn d'origine (AddLimiteRecrueGratuite, 29/08/2026) a
    /// posé 0 = « sans limite » sur les liens existants, d'où un rattrapage à 1
    /// (valeur du livre de règles). Placé dans le seeder, il annulait aussi à
    /// chaque redémarrage le choix « 0 = sans limite » que l'admin propose.
    ///
    /// Argument de sûreté : jusqu'à cette migration, le seeder remettait tout 0
    /// à 1 au démarrage. Un 0 présent au moment de la mise à jour vient donc soit
    /// de l'AddColumn, soit d'un choix d'admin fait depuis le dernier
    /// redémarrage, que l'ancien code aurait annulé au redémarrage suivant de
    /// toute façon. Cette migration reproduit ce dernier passage, puis plus
    /// jamais : un 0 posé APRÈS la mise à jour est conservé.
    ///
    /// Idempotent ; Down vide (les 0 d'avant n'étaient pas des choix).
    /// </summary>
    public partial class PlafondRecruesOffertesUneSeuleFois : Migration
    {
        /// <summary>SQL exécuté, partagé avec le test qui le prouve.</summary>
        public const string Sql = """
            UPDATE TeamTypeSpecialRules
            SET LimiteParApresMatch = 1
            WHERE LimiteParApresMatch = 0
              AND SpecialRuleId IN (SELECT Id FROM SpecialRules WHERE Code = 'RecrutementGratuitParMotCle');
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
