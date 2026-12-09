using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace BolDeSangManager.Services;

/// <summary>
/// Préférences d'affichage mémorisées sur le compte d'un membre.
/// </summary>
public class PreferencesMembreService(ApplicationDbContext db)
{
    /// <summary>Dernier mode de saisie d'une feuille de match ; cartes par défaut.</summary>
    public async Task<ModeSaisieFeuille> GetModeSaisieFeuilleAsync(string userId) =>
        await db.Users
            .Where(u => u.Id == userId)
            .Select(u => u.ModeSaisieFeuille)
            .FirstOrDefaultAsync() ?? ModeSaisieFeuille.Cartes;

    public async Task SetModeSaisieFeuilleAsync(string userId, ModeSaisieFeuille mode)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null || user.ModeSaisieFeuille == mode) return;
        user.ModeSaisieFeuille = mode;
        await db.SaveChangesAsync();
    }
}
