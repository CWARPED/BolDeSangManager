using System.Text.Json;

namespace BolDeSangManager.Helpers;

/// <summary>
/// Personnalisation de la page d'accueil par le membre (#27, lot 2) :
/// quels blocs afficher et dans quel ordre.
///
/// La configuration est stockée sur le compte (ApplicationUser.AccueilConfig)
/// sous forme d'une liste JSON ordonnée de { Cle, Visible }. Ce helper est pur
/// (aucun accès base) pour rester testable : il fait le pont entre cette chaîne
/// et le catalogue des blocs réellement proposés par le code.
/// </summary>
public static class AccueilConfigHelpers
{
    /// <summary>Un bloc du catalogue : clé technique stable + libellé affiché.</summary>
    public readonly record struct BlocAccueil(string Cle, string Nom);

    /// <summary>Réglage résolu d'un bloc pour un membre : son ordre (position
    /// dans la liste) et s'il est visible.</summary>
    public sealed record Reglage(string Cle, string Nom, bool Visible);

    /// <summary>
    /// Catalogue ORDONNÉ par défaut des blocs de l'accueil. L'ordre ici est la
    /// disposition par défaut (membre qui n'a jamais personnalisé).
    /// Ajouter un bloc = l'ajouter à cette liste ; il apparaîtra chez tout le
    /// monde (visible), même ceux ayant déjà une config enregistrée.
    /// </summary>
    public static readonly IReadOnlyList<BlocAccueil> Catalogue =
    [
        new("calendrier", "Calendrier"),
        new("mesMatchs", "Mes matchs"),
        new("derniersMatchs", "Derniers matchs joués"),
        new("ligues", "Ligues en cours"),
        new("mesEquipes", "Mes équipes"),
    ];

    /// <summary>Forme stockée en base (volontairement minimale : pas le libellé,
    /// qui vit dans le code et peut changer).</summary>
    private sealed record Entree(string Cle, bool Visible);

    /// <summary>
    /// Fusionne la config enregistrée avec le catalogue :
    /// <list type="bullet">
    /// <item>garde l'ordre et la visibilité enregistrés, pour les clés connues ;</item>
    /// <item>ignore les clés inconnues (bloc retiré du code) et les doublons ;</item>
    /// <item>ajoute à la fin, <b>visibles</b>, les blocs du catalogue absents de la
    ///       config (nouveau bloc livré après la dernière personnalisation).</item>
    /// </list>
    /// Config nulle ou illisible → catalogue complet dans l'ordre par défaut.
    /// </summary>
    public static List<Reglage> Fusionner(string? configJson)
    {
        var noms = Catalogue.ToDictionary(b => b.Cle, b => b.Nom);

        List<Entree> enregistres = [];
        if (!string.IsNullOrWhiteSpace(configJson))
        {
            try { enregistres = JsonSerializer.Deserialize<List<Entree>>(configJson) ?? []; }
            catch (JsonException) { enregistres = []; }
        }

        var resultat = new List<Reglage>();
        var vus = new HashSet<string>();

        foreach (var e in enregistres)
        {
            if (e is null || !noms.TryGetValue(e.Cle, out var nom) || !vus.Add(e.Cle))
                continue;
            resultat.Add(new Reglage(e.Cle, nom, e.Visible));
        }

        foreach (var b in Catalogue)
            if (vus.Add(b.Cle))
                resultat.Add(new Reglage(b.Cle, b.Nom, true));

        return resultat;
    }

    /// <summary>Sérialise des réglages vers la chaîne à stocker en base.</summary>
    public static string Serialiser(IEnumerable<Reglage> reglages) =>
        JsonSerializer.Serialize(reglages.Select(r => new Entree(r.Cle, r.Visible)).ToList());
}
