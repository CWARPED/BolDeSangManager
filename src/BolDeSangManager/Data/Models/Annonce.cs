namespace BolDeSangManager.Data.Models;

/// <summary>
/// Annonce envoyée par e-mail à tous les membres (#11) : trace de ce qui est
/// parti, par qui et à combien de personnes.
///
/// ⚠️ <see cref="AuteurId"/> n'est PAS une clé étrangère (ni navigation, ni
/// contrainte) : une FK vers le compte bloquerait la suppression de ce compte.
/// Le pseudo est copié au moment de l'envoi pour rester lisible ensuite.
/// </summary>
public class Annonce
{
    public int Id { get; set; }
    public string Sujet { get; set; } = string.Empty;

    /// <summary>Texte saisi (Markdown), tel qu'il a été envoyé.</summary>
    public string Message { get; set; } = string.Empty;

    public DateTime EnvoyeeLe { get; set; } = DateTime.UtcNow;
    public string? AuteurId { get; set; }
    public string AuteurPseudo { get; set; } = string.Empty;
    public int NombreDestinataires { get; set; }
    public int NombreEchecs { get; set; }
}
