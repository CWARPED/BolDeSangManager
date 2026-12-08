using BolDeSangManager.Data;
using BolDeSangManager.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BolDeSangManager.Services;

public class SettingsService(ApplicationDbContext db)
{
    public const string CleUrlExterne         = "UrlExterne";
    public const string CleEmailExpediteur    = "EmailExpediteur";
    public const string CleEmailNomExpediteur = "EmailNomExpediteur";
    public const string CleEmailMotDePasse    = "EmailMotDePasse";

    public async Task<string?> GetAsync(string cle)
    {
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Cle == cle);
        return config?.Valeur;
    }

    /// <summary>
    /// Normalise l'URL publique de l'app pour un usage en lien ABSOLU (liens des
    /// mails, QR codes des PDF) : ajoute le schéma <c>https://</c> s'il manque
    /// — sans schéma, un <c>href</c> est interprété comme RELATIF par les clients
    /// mail et ne mène nulle part — et retire le slash final. Chaîne vide si rien
    /// n'est configuré.
    /// </summary>
    public static string NormaliserUrlExterne(string? valeur)
    {
        var v = (valeur ?? "").Trim();
        if (v.Length == 0) return "";
        if (!v.Contains("://")) v = "https://" + v;
        return v.TrimEnd('/');
    }

    /// <summary>
    /// URL publique normalisée (cf. <see cref="NormaliserUrlExterne"/>), prête à
    /// être concaténée à un chemin pour fabriquer un lien absolu.
    /// </summary>
    public async Task<string> GetUrlExterneAsync() =>
        NormaliserUrlExterne(await GetAsync(CleUrlExterne));

    public async Task SetAsync(string cle, string valeur)
    {
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Cle == cle);
        if (config is null)
            db.AppConfigs.Add(new AppConfig { Cle = cle, Valeur = valeur });
        else
            config.Valeur = valeur;
        await db.SaveChangesAsync();
    }
}