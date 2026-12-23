using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using Microsoft.AspNetCore.Identity;

namespace BolDeSangManager.Data;

public class ApplicationUser : IdentityUser
{
    public string PseudoCoach { get; set; } = string.Empty;
    public DateTime CreeLe { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Compte anonymisé : les données personnelles ont été effacées mais la ligne
    /// AspNetUsers subsiste, car des équipes, ligues et feuilles de match y font
    /// référence en Restrict. Supprimer la ligne détruirait cet historique.
    /// Un compte anonymisé ne peut plus se connecter.
    /// </summary>
    public bool EstSupprime { get; set; }

    public DateTime? SupprimeLe { get; set; }

    /// <summary>Id de l'admin auteur de la suppression, ou "self" si le coach l'a demandée.</summary>
    public string? SupprimePar { get; set; }

    /// <summary>
    /// Secret de l'URL d'abonnement iCalendar (« S'abonner à mes matchs »).
    ///
    /// Nullable et généré À LA DEMANDE : un compte qui n'a jamais demandé
    /// d'abonnement n'expose aucune adresse. Le jeton tient lieu de mot de passe
    /// (le flux est servi sans authentification, un agenda tiers n'ayant pas de
    /// cookie) — il est donc tiré de RandomNumberGenerator, jamais d'un Guid.
    /// Le régénérer invalide immédiatement l'ancien lien.
    /// </summary>
    public string? JetonCalendrier { get; set; }

    /// <summary>
    /// Personnalisation de la page d'accueil par le membre (#27, lot 2) :
    /// JSON ordonné des blocs à afficher/masquer. Null = disposition par défaut.
    /// Colonne portée par le compte → effacée avec lui (aucun impact RGPD/FK).
    /// </summary>
    public string? AccueilConfig { get; set; }

    /// <summary>
    /// Dernier mode de saisie des actions choisi sur une feuille de match
    /// (cartes ou tableau), rouvert tel quel à la feuille suivante — saisie ET
    /// correction. Null = jamais choisi → cartes. Porté par le compte : suit le
    /// membre du téléphone au PC.
    /// </summary>
    public ModeSaisieFeuille? ModeSaisieFeuille { get; set; }

    /// <summary>
    /// Le membre accepte de recevoir par e-mail les annonces de l'association
    /// (#11). Vrai par défaut ; chacun le coupe depuis son profil. Ne concerne
    /// pas les mails de fonctionnement (confirmation de feuille, mot de passe).
    /// </summary>
    public bool RecevoirAnnonces { get; set; } = true;

    public ICollection<Team> Equipes { get; set; } = [];
    public ICollection<League> LiguesCommissaireees { get; set; } = [];
}
