using BolDeSangManager.Services;

namespace BolDeSangManager.Tests.Helpers;

/// <summary>
/// Doublure partagée de <see cref="IAuthorizationService"/> : chaque droit est
/// un booléen fixe. À utiliser dans les nouveaux tests plutôt que de recopier
/// une classe privée de plus (une quinzaine de copies existent déjà).
/// </summary>
public sealed class AutorisationFactice(
    bool admin = false, bool grandCommissaire = false, bool commissaireDeLigue = false,
    bool editerDonnees = false, bool settings = false) : IAuthorizationService
{
    public Task<bool> EstAdminAsync(string userId) => Task.FromResult(admin);
    public Task<bool> EstGrandCommissaireAsync(string userId) => Task.FromResult(grandCommissaire);
    public Task<bool> EstCommissaireDeLigueAsync(string userId, int ligueId) => Task.FromResult(commissaireDeLigue);
    public Task<bool> PeutGererLigueAsync(string userId, int ligueId) =>
        Task.FromResult(admin || grandCommissaire || commissaireDeLigue);
    public Task<bool> PeutEditerDonneesAsync(string userId) => Task.FromResult(editerDonnees || admin);
    public Task<bool> PeutGererSettingsAsync(string userId) => Task.FromResult(settings || admin);
}
