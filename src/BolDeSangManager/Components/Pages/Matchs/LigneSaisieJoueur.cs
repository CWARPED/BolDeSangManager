using BolDeSangManager.Data.Enums;

namespace BolDeSangManager.Components.Pages.Matchs;

/// <summary>
/// Une ligne joueur d'une feuille de match EN COURS DE SAISIE, partagée par
/// la saisie (<c>Feuille.razor</c>) et la correction commissaire
/// (<c>Detail.razor</c>), et par leurs deux modes d'affichage (cartes et
/// tableau). Les deux modes lisent et écrivent ces MÊMES objets : c'est ce qui
/// permet de basculer de l'un à l'autre sans rien perdre.
/// </summary>
public sealed class LigneSaisieJoueur
{
    public int           TeamPlayerId          { get; set; }
    public int           Numero                { get; set; }
    public string        NomJoueur             { get; set; } = "";
    public string        PositionNom           { get; set; } = "";
    public bool          EstCoteDomicile       { get; set; }

    /// <summary>JPV. Plusieurs joueurs d'une même équipe peuvent l'être.</summary>
    public bool          EstMVP                { get; set; }

    public int           Touchdowns            { get; set; }
    public int           Passes                { get; set; }
    public int           Interceptions         { get; set; }
    public int           EliminationsInfligees { get; set; }
    public int           Deviations            { get; set; }
    public int           Agressions            { get; set; }
    public InjuryType?   Blessure              { get; set; }
    public AffectedStat? StatAffectee          { get; set; }
    public string?       HaineCible            { get; set; }

    /// <summary>Compétence du catalogue gagnée pendant le match (Solitaire…).</summary>
    public int?          CompetenceGagneeSkillId { get; set; }

    /// <summary>PSP forcée à la main. null = suivre le barème.</summary>
    public int?          PspSaisie             { get; set; }

    public static LigneSaisieJoueur Depuis(SelecteurJoueurMatch.JoueurDisponible p, bool domicile) => new()
    {
        TeamPlayerId = p.Id, Numero = p.Numero, NomJoueur = p.Nom,
        PositionNom = p.Position, EstCoteDomicile = domicile
    };

    public SelecteurJoueurMatch.JoueurDisponible VersDisponible() =>
        new(TeamPlayerId, Numero, NomJoueur, PositionNom);
}
