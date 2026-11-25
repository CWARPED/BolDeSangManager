using System.Collections.Concurrent;

namespace BolDeSangManager.Services;

/// <summary>Famille de mail soumise au délai : un délai par adresse ET par type.</summary>
public enum TypeEnvoiMail
{
    /// <summary>Lien de confirmation de l'adresse (inscription, renvoi).</summary>
    Confirmation,
    /// <summary>Lien de réinitialisation du mot de passe (« mot de passe oublié »).</summary>
    Reinitialisation
}

/// <summary>
/// Singleton — dernière date d'envoi par adresse et par type de mail. Sans ce
/// délai, un script pouvait inonder une adresse et épuiser le quota Gmail de
/// l'association (plus aucun mail de l'application ne partait).
/// Thread-safe : le service est partagé par toutes les requêtes.
/// </summary>
public class EmailResendCooldownService
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, DateTime> _lastSent = new(StringComparer.OrdinalIgnoreCase);

    private static string Cle(string email, TypeEnvoiMail type) => $"{type}|{email.Trim()}";

    public bool PeutEnvoyer(string email, TypeEnvoiMail type = TypeEnvoiMail.Confirmation) =>
        TempsRestant(email, type) is null;

    public TimeSpan? TempsRestant(string email, TypeEnvoiMail type = TypeEnvoiMail.Confirmation)
    {
        if (!_lastSent.TryGetValue(Cle(email, type), out var last)) return null;
        var ecoule = DateTime.UtcNow - last;
        return ecoule < Cooldown ? Cooldown - ecoule : null;
    }

    public void Enregistrer(string email, TypeEnvoiMail type = TypeEnvoiMail.Confirmation) =>
        _lastSent[Cle(email, type)] = DateTime.UtcNow;
}
