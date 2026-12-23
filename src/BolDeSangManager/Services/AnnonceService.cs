using BolDeSangManager.Data;
using BolDeSangManager.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BolDeSangManager.Services;

/// <summary>Ce dont <see cref="AnnonceService"/> a besoin pour faire partir un mail.</summary>
public interface IDiffuseurAnnonce
{
    Task<bool> EstConfigureAsync();

    /// <summary>Envoie UNE annonce à UNE adresse. Lève en cas d'échec.</summary>
    Task EnvoyerAnnonceAsync(string to, string sujet, string corpsHtml, string? lienProfil);
}

public record ResultatAnnonce(int Envoyes, int Echecs);

/// <summary>
/// Annonces de l'association par e-mail (#11) : un admin ou un grand
/// commissaire écrit à tous les membres qui n'ont pas coupé les annonces.
///
/// Destinataires : comptes non supprimés, adresse confirmée, annonces
/// acceptées (<c>ApplicationUser.RecevoirAnnonces</c>). Un mail PAR membre —
/// personne ne voit l'adresse des autres. Le message est du Markdown, rendu par
/// <see cref="MarkdownService"/> (HTML brut échappé). Chaque envoi est tracé
/// dans <see cref="Annonce"/>.
/// </summary>
public class AnnonceService(
    ApplicationDbContext db,
    IAuthorizationService auth,
    IDiffuseurAnnonce diffuseur,
    MarkdownService markdown,
    SettingsService settings,
    ILogger<AnnonceService> logger)
{
    public const int SujetLongueurMax = 150;
    public const int MessageLongueurMax = 10_000;
    public const string MessageRefus = "Seuls les admins et les grands commissaires peuvent écrire aux membres.";

    /// <summary>Admin ou grand commissaire.</summary>
    public Task<bool> PeutEcrireAsync(string userId) => auth.PeutEditerDonneesAsync(userId);

    private IQueryable<ApplicationUser> Destinataires() =>
        db.Users.Where(u => !u.EstSupprime && u.EmailConfirmed && u.RecevoirAnnonces && u.Email != null);

    public Task<int> CompterDestinatairesAsync() => Destinataires().CountAsync();

    public async Task<List<Annonce>> GetHistoriqueAsync(string userId)
    {
        if (!await PeutEcrireAsync(userId)) return [];
        return await db.Annonces.OrderByDescending(a => a.EnvoyeeLe).Take(30).ToListAsync();
    }

    public async Task<ResultatAnnonce> EnvoyerAsync(string userId, string sujet, string message)
    {
        if (!await PeutEcrireAsync(userId))
            throw new InvalidOperationException(MessageRefus);

        sujet = (sujet ?? string.Empty).Trim();
        message = (message ?? string.Empty).Trim();
        if (sujet.Length == 0) throw new InvalidOperationException("Le sujet est obligatoire.");
        if (message.Length == 0) throw new InvalidOperationException("Le message est obligatoire.");
        if (sujet.Length > SujetLongueurMax)
            throw new InvalidOperationException($"Le sujet ne peut pas dépasser {SujetLongueurMax} caractères.");
        if (message.Length > MessageLongueurMax)
            throw new InvalidOperationException($"Le message ne peut pas dépasser {MessageLongueurMax} caractères.");

        // Sans compte d'envoi, rien ne partirait : le dire plutôt qu'annoncer un faux succès.
        if (!await diffuseur.EstConfigureAsync())
            throw new InvalidOperationException(
                "L'envoi d'e-mails n'est pas configuré (Administration → Email).");

        var adresses = await Destinataires().OrderBy(u => u.Email).Select(u => u.Email!).ToListAsync();
        if (adresses.Count == 0)
            throw new InvalidOperationException("Aucun membre ne reçoit les annonces.");

        var corps = markdown.VersHtml(message);
        var url = await settings.GetUrlExterneAsync();
        var lienProfil = string.IsNullOrEmpty(url) ? null : $"{url}/profil";

        int envoyes = 0, echecs = 0;
        foreach (var adresse in adresses)
        {
            try
            {
                await diffuseur.EnvoyerAnnonceAsync(adresse, sujet, corps, lienProfil);
                envoyes++;
            }
            catch (Exception ex)
            {
                // Une adresse en échec ne doit pas priver les autres membres du message.
                echecs++;
                logger.LogWarning(ex, "Annonce : échec d'envoi vers {Adresse}", adresse);
            }
        }

        var pseudo = await db.Users.Where(u => u.Id == userId).Select(u => u.PseudoCoach).FirstOrDefaultAsync();
        db.Annonces.Add(new Annonce
        {
            Sujet = sujet,
            Message = message,
            AuteurId = userId,
            AuteurPseudo = string.IsNullOrWhiteSpace(pseudo) ? "—" : pseudo.Trim(),
            NombreDestinataires = envoyes,
            NombreEchecs = echecs
        });
        await db.SaveChangesAsync();

        logger.LogInformation("Annonce « {Sujet} » envoyée par {UserId} : {Envoyes} envoi(s), {Echecs} échec(s)",
            sujet, userId, envoyes, echecs);
        return new ResultatAnnonce(envoyes, echecs);
    }
}
