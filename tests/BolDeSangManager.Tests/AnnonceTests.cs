using BolDeSangManager.Data;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>Annonces de l'association par e-mail (#11).</summary>
public class AnnonceTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    /// <summary>Doublure d'envoi : note les adresses servies, échoue sur demande.</summary>
    private sealed class Diffuseur(bool configure = true, string? adresseEnEchec = null) : IDiffuseurAnnonce
    {
        public List<(string To, string Sujet, string Html, string? Lien)> Envois { get; } = [];
        public Task<bool> EstConfigureAsync() => Task.FromResult(configure);
        public Task EnvoyerAnnonceAsync(string to, string sujet, string corpsHtml, string? lienProfil)
        {
            if (to == adresseEnEchec) throw new InvalidOperationException("boîte pleine");
            Envois.Add((to, sujet, corpsHtml, lienProfil));
            return Task.CompletedTask;
        }
    }

    private AnnonceService Svc(ApplicationDbContext db, Diffuseur d, bool admin = false, bool grandCommissaire = false) =>
        new(db, new AutorisationFactice(admin: admin, grandCommissaire: grandCommissaire, editerDonnees: grandCommissaire), d,
            new MarkdownService(), new SettingsService(db), NullLogger<AnnonceService>.Instance);

    private string Membre(string suffixe, Action<ApplicationUser>? regler = null)
    {
        using var db = _factory.CreateContext();
        var u = DataSeeder.CreateUser(suffixe);
        regler?.Invoke(u);
        db.Users.Add(u);
        db.SaveChanges();
        return u.Id;
    }

    [Fact]
    public void UnNouveauMembre_RecoitLesAnnoncesParDefaut() =>
        Assert.True(new ApplicationUser().RecevoirAnnonces);

    [Fact]
    public async Task Envoyer_UnMailParMembre_SaufDesinscritsSupprimesEtNonConfirmes()
    {
        var auteur = Membre("auteur");
        Membre("ok");
        Membre("desinscrit", u => u.RecevoirAnnonces = false);
        Membre("supprime", u => u.EstSupprime = true);
        Membre("nonconfirme", u => u.EmailConfirmed = false);

        var d = new Diffuseur();
        using var db = _factory.CreateContext();
        var r = await Svc(db, d, grandCommissaire: true).EnvoyerAsync(auteur, " Tournoi de Noël ", "Rendez-vous **samedi**.");

        Assert.Equal(new ResultatAnnonce(2, 0), r);
        Assert.Equal(["userauteur@test.fr", "userok@test.fr"], d.Envois.Select(e => e.To).Order());
        Assert.All(d.Envois, e => Assert.Equal("Tournoi de Noël", e.Sujet));
        Assert.Contains("<strong>samedi</strong>", d.Envois[0].Html);

        var trace = await db.Annonces.SingleAsync();
        Assert.Equal("Tournoi de Noël", trace.Sujet);
        Assert.Equal("Coachauteur", trace.AuteurPseudo);
        Assert.Equal(2, trace.NombreDestinataires);
    }

    [Fact]
    public async Task Envoyer_ParUnSimpleCoach_EstRefuse_RienNePart()
    {
        var coach = Membre("coach");
        var d = new Diffuseur();
        using var db = _factory.CreateContext();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(db, d).EnvoyerAsync(coach, "Sujet", "Message"));

        Assert.Equal(AnnonceService.MessageRefus, ex.Message);
        Assert.Empty(d.Envois);
        Assert.Empty(await db.Annonces.ToListAsync());
    }

    [Fact]
    public async Task Envoyer_SansCompteDEnvoiConfigure_EstRefuse_PasDeFauxSucces()
    {
        var admin = Membre("admin");
        using var db = _factory.CreateContext();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(db, new Diffuseur(configure: false), admin: true).EnvoyerAsync(admin, "Sujet", "Message"));

        Assert.Contains("configuré", ex.Message);
        Assert.Empty(await db.Annonces.ToListAsync());
    }

    [Theory]
    [InlineData("", "Message")]
    [InlineData("Sujet", "   ")]
    public async Task Envoyer_SujetOuMessageVide_EstRefuse(string sujet, string message)
    {
        var admin = Membre("admin");
        var d = new Diffuseur();
        using var db = _factory.CreateContext();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(db, d, admin: true).EnvoyerAsync(admin, sujet, message));
        Assert.Empty(d.Envois);
    }

    /// <summary>Une adresse en échec ne prive pas les autres membres du message.</summary>
    [Fact]
    public async Task Envoyer_UneAdresseEnEchec_LesAutresPartentEtLEchecEstCompte()
    {
        var admin = Membre("admin");
        Membre("b");
        Membre("c");
        var d = new Diffuseur(adresseEnEchec: "userb@test.fr");
        using var db = _factory.CreateContext();

        var r = await Svc(db, d, admin: true).EnvoyerAsync(admin, "Sujet", "Message");

        Assert.Equal(new ResultatAnnonce(2, 1), r);
        Assert.Equal(1, (await db.Annonces.SingleAsync()).NombreEchecs);
    }

    [Fact]
    public async Task LeLienDeDesinscription_PointeVersLeProfil_QuandLUrlEstConnue()
    {
        var admin = Membre("admin");
        using (var db = _factory.CreateContext())
            await new SettingsService(db).SetAsync(SettingsService.CleUrlExterne, "boldesang.example.fr/");

        var d = new Diffuseur();
        using (var db = _factory.CreateContext())
            await Svc(db, d, admin: true).EnvoyerAsync(admin, "Sujet", "Message");

        Assert.Equal("https://boldesang.example.fr/profil", d.Envois.Single().Lien);
    }

    [Fact]
    public void LeSujet_EstEchappeDansLeMail() =>
        Assert.Contains("&lt;script&gt;", GmailEmailSender.BuildAnnonce("<script>", "<p>ok</p>", null));

    [Fact]
    public async Task Preference_SeCoupeEtSeRemet()
    {
        var id = Membre("m");
        using (var db = _factory.CreateContext())
            await new PreferencesMembreService(db).SetRecevoirAnnoncesAsync(id, false);
        using (var db = _factory.CreateContext())
        {
            Assert.False(await new PreferencesMembreService(db).GetRecevoirAnnoncesAsync(id));
            Assert.Equal(0, await Svc(db, new Diffuseur(), admin: true).CompterDestinatairesAsync());
            await new PreferencesMembreService(db).SetRecevoirAnnoncesAsync(id, true);
        }
        using (var db = _factory.CreateContext())
            Assert.Equal(1, await Svc(db, new Diffuseur(), admin: true).CompterDestinatairesAsync());
    }

    [Fact]
    public async Task Historique_ReserveAuxAuteursPossibles()
    {
        var admin = Membre("admin");
        using var db = _factory.CreateContext();
        await Svc(db, new Diffuseur(), admin: true).EnvoyerAsync(admin, "Sujet", "Message");

        Assert.Single(await Svc(db, new Diffuseur(), admin: true).GetHistoriqueAsync(admin));
        Assert.Empty(await Svc(db, new Diffuseur()).GetHistoriqueAsync("un-coach"));
    }
}
