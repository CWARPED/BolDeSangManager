using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BolDeSangManager.Services;

/// <summary>Un évènement placé sur un jour précis (un évènement annuel en produit un par an).</summary>
public record OccurrenceEvenement(EvenementAsso Evenement, DateTime Jour);

/// <summary>
/// Évènements de l'association au calendrier général (#27). Tout membre
/// connecté les voit ; seuls les admins et grands commissaires les créent,
/// modifient et suppriment — vérifié ici, pas seulement à l'écran.
/// </summary>
public class EvenementService(
    ApplicationDbContext db,
    IAuthorizationService auth,
    ILogger<EvenementService> logger)
{
    public const int TitreLongueurMax = 100;
    public const int LieuLongueurMax = 200;
    public const int DescriptionLongueurMax = 2000;
    public const string MessageRefus = "Seuls les admins et les grands commissaires gèrent les évènements.";

    public Task<bool> PeutGererAsync(string userId) => auth.PeutEditerDonneesAsync(userId);

    public static string Icone(TypeEvenement type) => type switch
    {
        TypeEvenement.Tournoi      => "🏆",
        TypeEvenement.Rencontre    => "🤝",
        TypeEvenement.Anniversaire => "🎂",
        _                          => "📌"
    };

    public static string Libelle(TypeEvenement type) => type switch
    {
        TypeEvenement.Tournoi      => "Tournoi",
        TypeEvenement.Rencontre    => "Rencontre",
        TypeEvenement.Anniversaire => "Anniversaire",
        _                          => "Autre"
    };

    /// <summary>Occurrences entre deux jours INCLUS, triées par jour puis heure.</summary>
    public async Task<List<OccurrenceEvenement>> GetEntreAsync(DateTime debut, DateTime fin)
    {
        debut = debut.Date; fin = fin.Date;
        var evenements = await db.EvenementsAsso.AsNoTracking()
            .Where(e => e.ChaqueAnnee ? e.Date <= fin : e.Date >= debut && e.Date <= fin)
            .ToListAsync();
        return Occurrences(evenements, debut, fin);
    }

    /// <summary>
    /// Fonction pure. Un évènement annuel revient chaque année à partir de sa
    /// date d'origine ; un 29 février tombe le 28 les années non bissextiles.
    /// </summary>
    public static List<OccurrenceEvenement> Occurrences(
        IEnumerable<EvenementAsso> evenements, DateTime debut, DateTime fin)
    {
        debut = debut.Date; fin = fin.Date;
        var resultat = new List<OccurrenceEvenement>();
        foreach (var e in evenements)
        {
            var origine = e.Date.Date;
            if (!e.ChaqueAnnee)
            {
                if (origine >= debut && origine <= fin) resultat.Add(new(e, origine));
                continue;
            }

            for (var annee = Math.Max(debut.Year, origine.Year); annee <= fin.Year; annee++)
            {
                var jour = new DateTime(annee, origine.Month,
                    Math.Min(origine.Day, DateTime.DaysInMonth(annee, origine.Month)));
                if (jour >= debut && jour <= fin && jour >= origine) resultat.Add(new(e, jour));
            }
        }
        return resultat
            .OrderBy(o => o.Jour).ThenBy(o => o.Evenement.Heure ?? TimeSpan.Zero).ThenBy(o => o.Evenement.Titre)
            .ToList();
    }

    /// <summary>Crée (Id = 0) ou modifie un évènement.</summary>
    public async Task<EvenementAsso> EnregistrerAsync(string userId, EvenementAsso saisie)
    {
        if (!await PeutGererAsync(userId)) throw new InvalidOperationException(MessageRefus);

        var titre = (saisie.Titre ?? string.Empty).Trim();
        if (titre.Length == 0) throw new InvalidOperationException("Le titre est obligatoire.");
        if (titre.Length > TitreLongueurMax)
            throw new InvalidOperationException($"Le titre ne peut pas dépasser {TitreLongueurMax} caractères.");
        if (saisie.Date == default) throw new InvalidOperationException("La date est obligatoire.");
        if (!Enum.IsDefined(saisie.Type)) throw new InvalidOperationException("Type d'évènement inconnu.");
        var lieu = Nettoyer(saisie.Lieu, LieuLongueurMax, "Le lieu");
        var description = Nettoyer(saisie.Description, DescriptionLongueurMax, "La description");

        EvenementAsso cible;
        if (saisie.Id == 0)
        {
            cible = new EvenementAsso { CreeParId = userId };
            db.EvenementsAsso.Add(cible);
        }
        else
        {
            cible = await db.EvenementsAsso.FirstOrDefaultAsync(e => e.Id == saisie.Id)
                ?? throw new InvalidOperationException("Évènement introuvable.");
        }

        cible.Titre = titre;
        cible.Type = saisie.Type;
        cible.Date = saisie.Date.Date;
        cible.Heure = saisie.Heure;
        cible.Lieu = lieu;
        cible.Description = description;
        cible.ChaqueAnnee = saisie.ChaqueAnnee;
        await db.SaveChangesAsync();

        logger.LogInformation("Évènement id={Id} « {Titre} » enregistré par {UserId}", cible.Id, titre, userId);
        return cible;
    }

    public async Task SupprimerAsync(string userId, int id)
    {
        if (!await PeutGererAsync(userId)) throw new InvalidOperationException(MessageRefus);
        var cible = await db.EvenementsAsso.FirstOrDefaultAsync(e => e.Id == id);
        if (cible is null) return;
        db.EvenementsAsso.Remove(cible);
        await db.SaveChangesAsync();
        logger.LogInformation("Évènement id={Id} supprimé par {UserId}", id, userId);
    }

    private static string? Nettoyer(string? texte, int max, string nom)
    {
        var propre = texte?.Trim();
        if (string.IsNullOrEmpty(propre)) return null;
        if (propre.Length > max) throw new InvalidOperationException($"{nom} ne peut pas dépasser {max} caractères.");
        return propre;
    }
}
