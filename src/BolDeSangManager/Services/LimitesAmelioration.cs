using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;

namespace BolDeSangManager.Services;

/// <summary>
/// Une amélioration choisie par le coach à l'après-match ou en phase de repos :
/// une compétence (<see cref="SkillId"/>) OU une caractéristique (<see cref="Stat"/>).
/// </summary>
public record AmeliorationChoisie(
    int JoueurId,
    ImprovementType Type,
    int? SkillId,
    AffectedStat? Stat,
    int PspDepensee)
{
    public static AmeliorationChoisie Competence(int joueurId, int skillId, bool estPrincipale, int psp) =>
        new(joueurId,
            estPrincipale ? ImprovementType.SelectionPrimaire : ImprovementType.SelectionSecondaire,
            skillId, null, psp);

    public static AmeliorationChoisie Caracteristique(int joueurId, AffectedStat stat, int psp) =>
        new(joueurId, LimitesAmelioration.TypePour(stat), null, stat, psp);
}

/// <summary>
/// Limites LRB Saison 3 (p.58 et p.25) sur la progression d'un joueur :
/// <list type="bullet">
///   <item>6 améliorations au plus (Expérimenté → Légende : le Tableau des
///   Améliorations s'arrête au 6e rang) ;</item>
///   <item>jamais plus de deux hausses sur une même caractéristique ;</item>
///   <item>jamais au-delà du maximum : M 9, F 8, AG 1+, CP 1+, AR 11+.</item>
/// </list>
/// Fonctions PURES, partagées par l'écran (qui grise) et le service (qui refuse) :
/// l'écran ne fait jamais autorité.
/// </summary>
public static class LimitesAmelioration
{
    public const int MaxAmeliorations = 6;
    public const int MaxHaussesParCarac = 2;

    public const int MaxMouvement = 9;
    public const int MaxForce = 8;
    /// <summary>AG, CP : valeur cible, plus petite = meilleure. 1+ au mieux.</summary>
    public const int MeilleureCible = 1;
    public const int MaxArmure = 11;

    public static readonly AffectedStat[] Stats =
        [AffectedStat.Mouvement, AffectedStat.Force, AffectedStat.Agilite, AffectedStat.CapacitePasse, AffectedStat.Armure];

    /// <summary>F et AR relèvent de la ligne « Force/Armure » de l'enum, le reste de « Carac ».</summary>
    public static ImprovementType TypePour(AffectedStat stat) =>
        stat is AffectedStat.Force or AffectedStat.Armure
            ? ImprovementType.AmeliorationForceArmure
            : ImprovementType.AmeliorationCarac;

    public static string Abrev(AffectedStat stat) => stat switch
    {
        AffectedStat.Mouvement     => "M",
        AffectedStat.Force         => "F",
        AffectedStat.Agilite       => "AG",
        AffectedStat.CapacitePasse => "CP",
        AffectedStat.Armure        => "AR",
        _ => stat.ToString()
    };

    /// <summary>
    /// Améliorations qui comptent pour la progression (limite des 6 et rang du
    /// coût PSP). Une compétence gagnée en match n'en fait pas partie.
    /// </summary>
    public static int NombreProgressions(TeamPlayer joueur) =>
        joueur.Improvements.Count(i => i.Type != ImprovementType.CompetenceGagneeEnMatch);

    /// <summary>Refus si le joueur a déjà atteint le maximum, en comptant les <paramref name="enAttente"/> lignes de l'écran.</summary>
    public static string? RefusNombre(TeamPlayer joueur, int enAttente = 0) =>
        NombreProgressions(joueur) + enAttente >= MaxAmeliorations
            ? $"{joueur.Nom} a déjà {MaxAmeliorations} améliorations (maximum LRB)."
            : null;

    /// <summary>
    /// Refus d'une hausse de <paramref name="stat"/>, ou <c>null</c> si elle est
    /// permise. <paramref name="enAttente"/> : hausses de la même carac déjà
    /// choisies sur l'écran mais pas encore appliquées.
    /// </summary>
    public static string? RefusCarac(TeamPlayer joueur, AffectedStat stat, int enAttente = 0)
    {
        var deja = joueur.Improvements.Count(i => i.SkillId is null && i.StatAmelioree == stat) + enAttente;
        if (deja >= MaxHaussesParCarac)
            return $"{Abrev(stat)} de {joueur.Nom} déjà améliorée {MaxHaussesParCarac} fois (maximum LRB).";

        var pos = joueur.PlayerPosition;
        if (pos is null) return null;   // sans poste chargé, on ne juge que le nombre

        // Valeur effective APRÈS cette hausse (modificateurs = améliorations + séquelles).
        var mod = Mod(joueur, stat) + enAttente + 1;
        bool depasse = stat switch
        {
            AffectedStat.Mouvement => pos.Mouvement + mod > MaxMouvement,
            AffectedStat.Force     => pos.Force + mod > MaxForce,
            AffectedStat.Agilite   => Cible(pos.Agilite) is not int ag || ag - mod < MeilleureCible,
            AffectedStat.CapacitePasse => Cible(pos.CapacitePasse) is not int cp || cp - mod < MeilleureCible,
            AffectedStat.Armure    => Cible(pos.Armure) is not int ar || ar + mod > MaxArmure,
            _ => false
        };

        if (!depasse) return null;
        return stat == AffectedStat.CapacitePasse && Cible(pos.CapacitePasse) is null
            ? $"{joueur.Nom} n'a pas de CP : elle ne peut pas être améliorée."
            : $"{Abrev(stat)} de {joueur.Nom} déjà au maximum LRB.";
    }

    static int Mod(TeamPlayer j, AffectedStat stat) => stat switch
    {
        AffectedStat.Mouvement     => j.ModMouvement,
        AffectedStat.Force         => j.ModForce,
        AffectedStat.Agilite       => j.ModAgilite,
        AffectedStat.CapacitePasse => j.ModCapacitePasse,
        AffectedStat.Armure        => j.ModArmure,
        _ => 0
    };

    /// <summary>« 3+ » → 3 ; « - » ou illisible → null.</summary>
    static int? Cible(string valeur) =>
        int.TryParse(valeur.Trim().TrimEnd('+'), out var n) ? n : null;
}
