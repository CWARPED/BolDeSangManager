using BolDeSangManager.Data;
using BolDeSangManager.Helpers;
using Microsoft.EntityFrameworkCore;

namespace BolDeSangManager.Services;

/// <summary>
/// Lit et enregistre la personnalisation de la page d'accueil d'un membre
/// (blocs affichés + ordre, #27 lot 2). La config est portée par le compte.
/// </summary>
public class AccueilService(ApplicationDbContext db)
{
    /// <summary>Réglages résolus (config enregistrée fusionnée avec le catalogue).</summary>
    public async Task<List<AccueilConfigHelpers.Reglage>> GetReglagesAsync(string userId)
    {
        var cfg = await db.Users
            .Where(u => u.Id == userId)
            .Select(u => u.AccueilConfig)
            .FirstOrDefaultAsync();

        return AccueilConfigHelpers.Fusionner(cfg);
    }

    /// <summary>Enregistre l'ordre et la visibilité choisis par le membre.</summary>
    public async Task SauvegarderAsync(string userId, IEnumerable<AccueilConfigHelpers.Reglage> reglages)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return;

        user.AccueilConfig = AccueilConfigHelpers.Serialiser(reglages);
        await db.SaveChangesAsync();
    }
}
