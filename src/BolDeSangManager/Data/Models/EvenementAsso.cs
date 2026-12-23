using BolDeSangManager.Data.Enums;

namespace BolDeSangManager.Data.Models;

/// <summary>
/// Évènement de l'association affiché au calendrier général de l'accueil (#27) :
/// tournoi, rencontre, anniversaire… Hors ligue, sans lien avec un match.
///
/// <see cref="Date"/> est un JOUR de calendrier (heure à minuit, aucune
/// conversion de fuseau) ; l'heure éventuelle est à part, en heure locale.
/// ⚠️ <see cref="CreeParId"/> n'est PAS une clé étrangère : elle bloquerait la
/// suppression du compte.
/// </summary>
public class EvenementAsso
{
    public int Id { get; set; }
    public string Titre { get; set; } = string.Empty;
    public TypeEvenement Type { get; set; }
    public DateTime Date { get; set; }

    /// <summary>Heure de début (locale) ; null = toute la journée.</summary>
    public TimeSpan? Heure { get; set; }

    public string? Lieu { get; set; }
    public string? Description { get; set; }

    /// <summary>Revient chaque année à la même date (anniversaire, tournoi annuel).</summary>
    public bool ChaqueAnnee { get; set; }

    public string? CreeParId { get; set; }
    public DateTime CreeLe { get; set; } = DateTime.UtcNow;
}
