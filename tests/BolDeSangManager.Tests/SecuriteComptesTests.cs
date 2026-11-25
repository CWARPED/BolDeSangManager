using BolDeSangManager.Components.Account;
using BolDeSangManager.Data;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Durcissement des comptes (audit de sécurité, lot A) :
/// 1. aucun mot de passe admin par défaut, et jamais de recréation d'un Admin
///    quand il en existe déjà un ;
/// 2. verrouillage 5 min après 5 échecs de connexion ;
/// 3. pas de redirection vers un autre site après connexion ;
/// 4. délai entre deux mails de réinitialisation / confirmation.
/// </summary>
public class SecuriteComptesTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private async Task<(UserManager<ApplicationUser> um, ApplicationDbContext db)> IdentityAsync()
    {
        var db = _factory.CreateContext();
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddIdentityCore<ApplicationUser>(ConfigurationIdentite.Appliquer)
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddLogging();
        var sp = services.BuildServiceProvider();
        var rm = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { "Admin", "GrandCommissaire", "Coach" })
            if (!await rm.RoleExistsAsync(role))
                await rm.CreateAsync(new IdentityRole(role));
        return (sp.GetRequiredService<UserManager<ApplicationUser>>(), db);
    }

    private static IConfiguration Config(string? email = null, string? motDePasse = null)
    {
        var valeurs = new Dictionary<string, string?>();
        if (email is not null) valeurs["BolDeSang:AdminEmail"] = email;
        if (motDePasse is not null) valeurs["BolDeSang:AdminPassword"] = motDePasse;
        return new ConfigurationBuilder().AddInMemoryCollection(valeurs).Build();
    }

    private static async Task<ApplicationUser> CreerAsync(UserManager<ApplicationUser> um, string email, string? role)
    {
        var u = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, PseudoCoach = email };
        Assert.True((await um.CreateAsync(u, "Motdepasse123")).Succeeded);
        if (role is not null) await um.AddToRoleAsync(u, role);
        return u;
    }

    // ── 1. Compte Admin initial ─────────────────────────────────────────────

    [Fact]
    public async Task AdminInitial_SansMotDePasseConfigure_AucunCompteCree()
    {
        var (um, db) = await IdentityAsync();
        await DbSeeder.SeedAdminUserAsync(um, Config(), NullLogger.Instance);
        Assert.Equal(0, await db.Users.CountAsync());
    }

    [Fact]
    public async Task AdminInitial_MotDePasseConfigure_BaseVierge_CreeLAdmin()
    {
        var (um, _) = await IdentityAsync();
        await DbSeeder.SeedAdminUserAsync(um, Config("chef@asso.fr", "UnVraiSecret42"), NullLogger.Instance);

        var admin = await um.FindByEmailAsync("chef@asso.fr");
        Assert.NotNull(admin);
        Assert.True(await um.IsInRoleAsync(admin, "Admin"));
        Assert.True(await um.CheckPasswordAsync(admin, "UnVraiSecret42"));
    }

    /// <summary>
    /// Cas qui recréait un Admin au mot de passe connu : l'admin a changé son
    /// e-mail, celui de la configuration n'existe plus.
    /// </summary>
    [Fact]
    public async Task AdminInitial_UnAdminExisteDeja_RienNEstCree()
    {
        var (um, db) = await IdentityAsync();
        await CreerAsync(um, "nouvelle-adresse@asso.fr", "Admin");

        await DbSeeder.SeedAdminUserAsync(um, Config("commissaire@boldesang.fr", "UnVraiSecret42"), NullLogger.Instance);

        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Null(await um.FindByEmailAsync("commissaire@boldesang.fr"));
    }

    /// <summary>Un compte ordinaire qui porte l'e-mail configuré n'est jamais promu Admin.</summary>
    [Fact]
    public async Task AdminInitial_EmailPrisParUnCoach_PasDePromotion()
    {
        var (um, _) = await IdentityAsync();
        var coach = await CreerAsync(um, "commissaire@boldesang.fr", "Coach");

        await DbSeeder.SeedAdminUserAsync(um, Config("commissaire@boldesang.fr", "UnVraiSecret42"), NullLogger.Instance);

        Assert.False(await um.IsInRoleAsync(coach, "Admin"));
        Assert.True(await um.CheckPasswordAsync(coach, "Motdepasse123"));
    }

    // ── 2. Verrouillage après échecs ────────────────────────────────────────

    [Fact]
    public async Task Verrouillage_CinqEchecs_CompteBloqueCinqMinutes()
    {
        var (um, _) = await IdentityAsync();
        var u = await CreerAsync(um, "coach@asso.fr", "Coach");

        for (var i = 0; i < 4; i++) await um.AccessFailedAsync(u);
        Assert.False(await um.IsLockedOutAsync(u));

        await um.AccessFailedAsync(u);
        Assert.True(await um.IsLockedOutAsync(u));
        var fin = (await um.GetLockoutEndDateAsync(u))!.Value;
        var duree = fin - DateTimeOffset.UtcNow;
        Assert.InRange(duree.TotalMinutes, 4.9, 5.0);
    }

    [Fact]
    public async Task Verrouillage_ActifPourLesNouveauxComptes()
    {
        var (um, _) = await IdentityAsync();
        var u = await CreerAsync(um, "nouveau@asso.fr", "Coach");
        Assert.True(await um.GetLockoutEnabledAsync(u));
    }

    // ── 3. Redirection après connexion ──────────────────────────────────────

    [Theory]
    [InlineData("//evil.com", "/")]
    [InlineData("//evil.com/Account/Login", "/")]
    [InlineData("/\\evil.com", "/")]
    [InlineData("\\\\evil.com", "/")]
    [InlineData("https://evil.com/", "/")]
    [InlineData("http://boldesang.test.evil.com/", "/")]
    [InlineData("javascript:alert(1)", "/")]
    [InlineData("/\t/evil.com", "/")]
    public void Redirection_VersUnAutreSite_RameneALAccueil(string demande, string attendu) =>
        Assert.Equal(attendu, RedirectionLocale.Chemin(demande, "http://boldesang.test/"));

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("/ligues/3", "/ligues/3")]
    [InlineData("Account/Lockout", "Account/Lockout")]
    [InlineData("/equipes/rejoindre?ligueId=40", "/equipes/rejoindre?ligueId=40")]
    [InlineData("http://boldesang.test/Account/ConfirmEmail?code=abc", "Account/ConfirmEmail?code=abc")]
    public void Redirection_InterneAuSite_Conservee(string? demande, string attendu) =>
        Assert.Equal(attendu, RedirectionLocale.Chemin(demande, "http://boldesang.test/"));

    // ── 4. Délai entre deux mails ───────────────────────────────────────────

    [Fact]
    public void DelaiMails_UnEnvoiParAdresseEtParTypeToutesLesCinqMinutes()
    {
        var svc = new EmailResendCooldownService();
        Assert.True(svc.PeutEnvoyer("victime@asso.fr", TypeEnvoiMail.Reinitialisation));
        svc.Enregistrer("victime@asso.fr", TypeEnvoiMail.Reinitialisation);

        Assert.False(svc.PeutEnvoyer("VICTIME@asso.fr", TypeEnvoiMail.Reinitialisation));
        // Un autre type de mail ou une autre adresse ne sont pas bloqués.
        Assert.True(svc.PeutEnvoyer("victime@asso.fr", TypeEnvoiMail.Confirmation));
        Assert.True(svc.PeutEnvoyer("autre@asso.fr", TypeEnvoiMail.Reinitialisation));
    }

    /// <summary>Service singleton : appels simultanés sans exception.</summary>
    [Fact]
    public void DelaiMails_AppelsConcurrents_SansErreur()
    {
        var svc = new EmailResendCooldownService();
        Parallel.For(0, 5000, i =>
        {
            var email = $"u{i % 50}@asso.fr";
            svc.PeutEnvoyer(email, TypeEnvoiMail.Confirmation);
            svc.Enregistrer(email, TypeEnvoiMail.Confirmation);
            svc.TempsRestant(email, TypeEnvoiMail.Confirmation);
        });
        Assert.False(svc.PeutEnvoyer("u1@asso.fr", TypeEnvoiMail.Confirmation));
    }
}
