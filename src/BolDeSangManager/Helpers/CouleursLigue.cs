using System.Globalization;
using System.Text.RegularExpressions;
using BolDeSangManager.Data.Models;

namespace BolDeSangManager.Helpers;

/// <summary>
/// Couleur d'une ligue sur le calendrier de l'accueil.
///
/// <list type="bullet">
///   <item><see cref="Effective"/> est la SEULE lecture : couleur choisie, sinon
///   une teinte dérivée de l'Id. Une ligue antérieure à la fonctionnalité a donc
///   une couleur stable sans backfill.</item>
///   <item><see cref="Proposer"/> sert à la création : la teinte la plus éloignée
///   de celles déjà prises.</item>
///   <item>La lisibilité ne dépend jamais du choix du commissaire (sélecteur
///   libre) : fond translucide (<see cref="Fond"/>) et texte calé sur la
///   luminance (<see cref="Texte"/>).</item>
/// </list>
/// </summary>
public static partial class CouleursLigue
{
    // Saturation / luminosité des teintes générées : vives mais lisibles sur le thème sombre.
    const double Saturation = 0.70;
    const double Luminosite = 0.55;

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex FormatHex();

    public static bool EstValide(string? hex) => hex is not null && FormatHex().IsMatch(hex);

    /// <summary>« #abc123 » ou « abc123 » → « #ABC123 » ; null si illisible.</summary>
    public static string? Normaliser(string? saisie)
    {
        if (string.IsNullOrWhiteSpace(saisie)) return null;
        var s = saisie.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        // Le sélecteur MudBlazor peut renvoyer « #rrggbbaa » : on ignore l'alpha.
        if (s.Length == 9) s = s[..7];
        return EstValide(s) ? s.ToUpperInvariant() : null;
    }

    /// <summary>Couleur affichée : la choisie, sinon dérivée de l'Id (angle d'or : voisines bien séparées).</summary>
    public static string Effective(League ligue) =>
        EstValide(ligue.Couleur) ? ligue.Couleur!.ToUpperInvariant() : DepuisTeinte(TeinteDerivee(ligue.Id));

    static double TeinteDerivee(int id) => (id * 137.508) % 360.0;

    /// <summary>
    /// Teinte la plus éloignée de toutes celles de <paramref name="prises"/>
    /// (couleurs des ligues non terminées). Aucune prise : rouge maison.
    /// </summary>
    public static string Proposer(IEnumerable<string> prises)
    {
        var teintes = prises.Select(Normaliser).OfType<string>().Select(Teinte).ToList();
        if (teintes.Count == 0) return DepuisTeinte(0);

        double meilleure = 0, ecartMax = -1;
        for (var h = 0; h < 360; h += 5)
        {
            var ecart = teintes.Min(t => DistanceTeinte(h, t));
            if (ecart > ecartMax) { ecartMax = ecart; meilleure = h; }
        }
        return DepuisTeinte(meilleure);
    }

    /// <summary>
    /// Donne une couleur à chaque ligue qui n'en a pas, une par une, chacune la
    /// plus éloignée de toutes les couleurs déjà en place. Ligues non terminées
    /// d'abord : ce sont elles qui se côtoient sur le calendrier. Ne touche
    /// JAMAIS une couleur existante (choix d'un commissaire). Renvoie le nombre
    /// de ligues colorées.
    /// </summary>
    public static int AttribuerManquantes(IReadOnlyCollection<League> ligues)
    {
        var prises = ligues.Where(l => EstValide(l.Couleur)).Select(l => l.Couleur!).ToList();
        var sansCouleur = ligues.Where(l => !EstValide(l.Couleur))
            .OrderBy(l => l.Statut == Data.Enums.LeagueStatus.Termine).ThenBy(l => l.Id).ToList();
        foreach (var l in sansCouleur)
        {
            l.Couleur = Proposer(prises);
            prises.Add(l.Couleur);
        }
        return sansCouleur.Count;
    }

    static double DistanceTeinte(double a, double b)
    {
        var d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }

    // ── Rendu ────────────────────────────────────────────────────────────────

    /// <summary>Fond translucide : lisible quelle que soit la couleur choisie.</summary>
    public static string Fond(string hex, double opacite = 0.30)
    {
        var (r, g, b) = Rgb(hex);
        return $"rgba({r}, {g}, {b}, {opacite.ToString(CultureInfo.InvariantCulture)})";
    }

    /// <summary>Texte posé SUR la couleur pleine (pastille) : noir ou blanc selon la luminance.</summary>
    public static string Texte(string hex)
    {
        var (r, g, b) = Rgb(hex);
        var luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
        return luminance > 0.6 ? "#000000" : "#FFFFFF";
    }

    // ── Conversions ──────────────────────────────────────────────────────────

    static (int r, int g, int b) Rgb(string hex)
    {
        var h = Normaliser(hex) ?? "#C62828";
        return (Convert.ToInt32(h[1..3], 16), Convert.ToInt32(h[3..5], 16), Convert.ToInt32(h[5..7], 16));
    }

    static double Teinte(string hex)
    {
        var (r, g, b) = Rgb(hex);
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf)), d = max - min;
        if (d == 0) return 0;
        double h = max == rf ? ((gf - bf) / d) % 6 : max == gf ? (bf - rf) / d + 2 : (rf - gf) / d + 4;
        h *= 60;
        return h < 0 ? h + 360 : h;
    }

    static string DepuisTeinte(double h)
    {
        double c = (1 - Math.Abs(2 * Luminosite - 1)) * Saturation;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = Luminosite - c / 2;
        var (r, g, b) = h switch
        {
            < 60  => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _     => (c, 0.0, x)
        };
        static int V(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return $"#{V(r + m):X2}{V(g + m):X2}{V(b + m):X2}";
    }
}
