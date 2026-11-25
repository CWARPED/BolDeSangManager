using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BolDeSangManager.Migrations
{
    /// <summary>
    /// Rattrapage des relances achetées APRÈS la création (après-match, phase de
    /// repos) avant le correctif du 25/11/2026 : elles étaient débitées de la
    /// trésorerie mais écrites seulement dans la colonne historique
    /// <c>Teams.NombreRelances</c>, jamais dans la ligne de staff
    /// <c>TeamStaffs</c> « Relances » — que lisent la VEA, la fiche et le PDF.
    ///
    /// Argument de sûreté : depuis la conversion au staff configurable
    /// (AddStaffConfigurable, 26/08/2026), aucun écran n'édite la colonne
    /// historique ; tous les chemins qui fixent le staff (création,
    /// modification, saisie libre, import de ligue) l'écrivent ÉGALE à la ligne
    /// de staff. Le seul chemin qui la faisait dépasser la ligne de staff est
    /// l'achat corrigé ici. Donc « colonne > staff » = relances payées et
    /// perdues, jamais un choix. Portée volontairement étroite :
    ///  - seulement si la colonne DÉPASSE le staff (l'inverse n'est pas touché) ;
    ///  - seulement pour une équipe qui a déjà au moins une ligne de staff : une
    ///    équipe sans aucune ligne est affichée par le repli sur les colonnes
    ///    historiques (fiche, PDF), lui créer une ligne masquerait ses autres
    ///    colonnes ;
    ///  - seulement si la ligue a un staff « Relances ».
    /// Idempotent ; Down vide (les valeurs d'avant étaient les fausses).
    /// Effet visible : la VEA des équipes concernées remonte du prix des
    /// relances retrouvées.
    /// </summary>
    public partial class RattraperRelancesAcheteesEnCours : Migration
    {
        /// <summary>SQL exécuté, partagé avec le test qui le prouve.</summary>
        public const string Sql = """
            UPDATE TeamStaffs
            SET Quantite = (SELECT t.NombreRelances FROM Teams t WHERE t.Id = TeamStaffs.TeamId)
            WHERE LeagueStaffTypeId = (SELECT MIN(l.Id) FROM LeagueStaffTypes l JOIN Teams t ON t.LeagueId = l.LeagueId
                                       WHERE t.Id = TeamStaffs.TeamId AND l.Nom = 'Relances')
              AND Quantite < (SELECT t.NombreRelances FROM Teams t WHERE t.Id = TeamStaffs.TeamId);

            INSERT INTO TeamStaffs (TeamId, LeagueStaffTypeId, Quantite)
            SELECT t.Id,
                   (SELECT MIN(l.Id) FROM LeagueStaffTypes l WHERE l.LeagueId = t.LeagueId AND l.Nom = 'Relances'),
                   t.NombreRelances
            FROM Teams t
            WHERE t.NombreRelances > 0
              AND EXISTS (SELECT 1 FROM TeamStaffs s WHERE s.TeamId = t.Id)
              AND EXISTS (SELECT 1 FROM LeagueStaffTypes l WHERE l.LeagueId = t.LeagueId AND l.Nom = 'Relances')
              AND NOT EXISTS (SELECT 1 FROM TeamStaffs s JOIN LeagueStaffTypes l ON l.Id = s.LeagueStaffTypeId
                              WHERE s.TeamId = t.Id AND l.Nom = 'Relances');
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
