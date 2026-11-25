using Microsoft.AspNetCore.Identity;

namespace BolDeSangManager.Services;

/// <summary>
/// Réglages Identity de l'application, partagés par Program.cs et les tests
/// (qui prouvent ainsi la configuration réellement utilisée).
/// </summary>
public static class ConfigurationIdentite
{
    /// <summary>Échecs de connexion consécutifs avant verrouillage.</summary>
    public const int EchecsAvantVerrouillage = 5;

    /// <summary>Durée du verrouillage : on peut retenter la connexion après ce délai.</summary>
    public static readonly TimeSpan DureeVerrouillage = TimeSpan.FromMinutes(5);

    public static void Appliquer(IdentityOptions options)
    {
        options.SignIn.RequireConfirmedAccount = true;
        options.Password.RequireDigit = true;
        options.Password.RequiredLength = 8;
        options.Password.RequireNonAlphanumeric = false;

        // Sans verrouillage, un mot de passe se devine par essais illimités.
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = EchecsAvantVerrouillage;
        options.Lockout.DefaultLockoutTimeSpan = DureeVerrouillage;
    }
}
