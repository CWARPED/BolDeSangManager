using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Helpers;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Couleur de ligue sur le calendrier de l'accueil : attribuée à la création,
/// dérivée de l'Id pour les ligues antérieures (pas de backfill), modifiable à
/// tout moment par qui gère la ligue, portée par l'export/import.
/// </summary>
public class CouleurLigueTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static LeagueService Ligues(ApplicationDbContext db, bool commissaire = true) =>
        new(db, NullLogger<LeagueService>.Instance, new AutorisationFactice(commissaireDeLigue: commissaire),
            new StaffService(db, NullLogger<StaffService>.Instance));

    private async Task<(int gameId, int versionId, string commId)> SetupAsync()
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("comm");
        db.Users.Add(comm);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        return (game.Id, rv.Id, comm.Id);
    }

    // ── Fonctions pures ──────────────────────────────────────────────────────

    [Fact]
    public void Effective_SansCouleur_DeriveeDeLId_StableEtDistincteDeLaVoisine()
    {
        var a = CouleursLigue.Effective(new League { Id = 7 });
        Assert.True(CouleursLigue.EstValide(a));
        Assert.Equal(a, CouleursLigue.Effective(new League { Id = 7 }));
        Assert.NotEqual(a, CouleursLigue.Effective(new League { Id = 8 }));
    }

    [Fact]
    public void Effective_CouleurChoisie_Prioritaire_ChampIllisible_Ignore()
    {
        Assert.Equal("#ABCDEF", CouleursLigue.Effective(new League { Id = 1, Couleur = "#abcdef" }));
        Assert.Equal(CouleursLigue.Effective(new League { Id = 1 }),
                     CouleursLigue.Effective(new League { Id = 1, Couleur = "rouge" }));
    }

    [Theory]
    [InlineData("abc123", "#ABC123")]
    [InlineData(" #ABC123 ", "#ABC123")]
    [InlineData("#abc12380", "#ABC123")]   // alpha ignoré
    [InlineData("rouge", null)]
    [InlineData("", null)]
    public void Normaliser(string saisie, string? attendu) =>
        Assert.Equal(attendu, CouleursLigue.Normaliser(saisie));

    /// <summary>Rouge déjà pris : la proposition part à l'opposé du cercle (cyan), pas un rouge voisin.</summary>
    [Fact]
    public void Proposer_ChoisitLaTeinteLaPlusEloignee()
    {
        var c = CouleursLigue.Proposer(["#FF0000"]);
        var (r, g, b) = (Convert.ToInt32(c[1..3], 16), Convert.ToInt32(c[3..5], 16), Convert.ToInt32(c[5..7], 16));
        Assert.True(g > r && b > r, $"{c} devrait être cyan");
    }

    [Fact]
    public void Texte_CaleSurLaLuminance()
    {
        Assert.Equal("#000000", CouleursLigue.Texte("#FFFF00"));
        Assert.Equal("#FFFFFF", CouleursLigue.Texte("#0000AA"));
        Assert.Equal("rgba(255, 0, 0, 0.3)", CouleursLigue.Fond("#FF0000"));
    }

    /// <summary>
    /// Démarrage sur une base antérieure : chaque ligue sans couleur en reçoit
    /// une, une couleur déjà choisie n'est JAMAIS écrasée, et 11 ligues actives
    /// restent toutes à 20° de teinte au moins les unes des autres (la teinte
    /// dérivée de l'Id donnait trois jaunes voisins sur la base de dev).
    /// </summary>
    [Fact]
    public void AttribuerManquantes_RemplitLesVides_SansToucherAuxChoix_EtEspaceLesActives()
    {
        var ligues = Enumerable.Range(1, 11)
            .Select(i => new League { Id = i, Statut = LeagueStatus.EnCours }).ToList();
        ligues[0].Couleur = "#FF0000";
        ligues.Add(new League { Id = 50, Statut = LeagueStatus.Termine });

        var n = CouleursLigue.AttribuerManquantes(ligues);

        Assert.Equal(11, n);
        Assert.Equal("#FF0000", ligues[0].Couleur);
        Assert.All(ligues, l => Assert.True(CouleursLigue.EstValide(l.Couleur)));
        var teintes = ligues.Where(l => l.Statut != LeagueStatus.Termine)
            .Select(l => Teinte(l.Couleur!)).ToList();
        for (int a = 0; a < teintes.Count; a++)
            for (int b = a + 1; b < teintes.Count; b++)
            {
                var d = Math.Abs(teintes[a] - teintes[b]) % 360;
                Assert.True(Math.Min(d, 360 - d) >= 20, $"teintes trop proches : {teintes[a]:F0}° / {teintes[b]:F0}°");
            }
    }

    [Fact]
    public async Task Demarrage_ColoreLesLiguesAnterieures_PuisNeTouchePlusRien()
    {
        var (gameId, versionId, commId) = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            await DataSeeder.SeedLeagueAsync(db, gameId, versionId, commId, LeagueStatus.EnCours);
            var choisie = await DataSeeder.SeedLeagueAsync(db, gameId, versionId, commId, LeagueStatus.EnCours);
            choisie.Couleur = "#00FF00";
            await db.SaveChangesAsync();
        }

        await using (var db = _factory.CreateContext())
            await DbSeeder.AttribuerCouleursLiguesAsync(db, NullLogger.Instance);
        List<string?> premiere;
        await using (var db = _factory.CreateContext())
            premiere = await db.Leagues.OrderBy(l => l.Id).Select(l => l.Couleur).ToListAsync();
        Assert.All(premiere, c => Assert.True(CouleursLigue.EstValide(c)));
        Assert.Equal("#00FF00", premiere[1]);

        await using (var db = _factory.CreateContext())
            await DbSeeder.AttribuerCouleursLiguesAsync(db, NullLogger.Instance);
        await using var verif = _factory.CreateContext();
        Assert.Equal(premiere, await verif.Leagues.OrderBy(l => l.Id).Select(l => l.Couleur).ToListAsync());
    }

    static double Teinte(string hex)
    {
        double r = Convert.ToInt32(hex[1..3], 16) / 255.0, g = Convert.ToInt32(hex[3..5], 16) / 255.0, b = Convert.ToInt32(hex[5..7], 16) / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        if (d == 0) return 0;
        double h = max == r ? ((g - b) / d) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h *= 60;
        return h < 0 ? h + 360 : h;
    }

    // ── Service ──────────────────────────────────────────────────────────────

    /// <summary>La nouvelle ligue reçoit une couleur éloignée des ligues EN COURS ; une ligue terminée ne compte pas.</summary>
    [Fact]
    public async Task Creer_AttribueUneCouleurEloigneeDesLiguesActives()
    {
        var (gameId, versionId, commId) = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            var active = await DataSeeder.SeedLeagueAsync(db, gameId, versionId, commId, LeagueStatus.EnCours);
            active.Couleur = "#FF0000";
            var terminee = await DataSeeder.SeedLeagueAsync(db, gameId, versionId, commId, LeagueStatus.Termine);
            terminee.Couleur = "#00FFFF";   // ignorée : sinon la proposition fuirait le cyan
            await db.SaveChangesAsync();
        }

        League creee;
        await using (var db = _factory.CreateContext())
            creee = await Ligues(db).CreerLigueAsync(
                new League { Nom = "Nouvelle", GameId = gameId, RulesVersionId = versionId }, commId);

        await using var verif = _factory.CreateContext();
        var couleur = (await verif.Leagues.FindAsync(creee.Id))!.Couleur;
        Assert.Equal(CouleursLigue.Proposer(["#FF0000"]), couleur);
    }

    /// <summary>Modifiable saison LANCÉE (ModifierLigueAsync refuse tout dès EnCours) ; valeur normalisée.</summary>
    [Fact]
    public async Task DefinirCouleur_SaisonLancee_Enregistree()
    {
        var (gameId, versionId, commId) = await SetupAsync();
        int id;
        await using (var db = _factory.CreateContext())
            id = (await DataSeeder.SeedLeagueAsync(db, gameId, versionId, commId, LeagueStatus.EnCours)).Id;

        await using (var db = _factory.CreateContext())
            await Ligues(db).DefinirCouleurAsync(id, "#12ab34", commId);

        await using var verif = _factory.CreateContext();
        Assert.Equal("#12AB34", (await verif.Leagues.FindAsync(id))!.Couleur);
    }

    [Fact]
    public async Task DefinirCouleur_SansDroit_OuInvalide_Refusee()
    {
        var (gameId, versionId, commId) = await SetupAsync();
        int id;
        await using (var db = _factory.CreateContext())
            id = (await DataSeeder.SeedLeagueAsync(db, gameId, versionId, commId)).Id;

        await using (var db = _factory.CreateContext())
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Ligues(db, commissaire: false).DefinirCouleurAsync(id, "#123456", "intrus"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Ligues(db).DefinirCouleurAsync(id, "javascript:alert(1)", commId));
        }

        await using var verif = _factory.CreateContext();
        Assert.Null((await verif.Leagues.FindAsync(id))!.Couleur);
    }

    [Fact]
    public async Task ExportImport_CouleurConservee()
    {
        var (gameId, versionId, commId) = await SetupAsync();
        int id;
        await using (var db = _factory.CreateContext())
        {
            var l = await DataSeeder.SeedLeagueAsync(db, gameId, versionId, commId);
            l.Couleur = "#123456";
            await db.SaveChangesAsync();
            id = l.Id;
        }

        static LeagueExportService Export(ApplicationDbContext db) =>
            new(db, NullLogger<LeagueExportService>.Instance, new StaffService(db, NullLogger<StaffService>.Instance));

        byte[] bytes;
        await using (var db = _factory.CreateContext())
            bytes = await Export(db).ExportAsync(id);
        League importee;
        await using (var db = _factory.CreateContext())
        {
            using var flux = new MemoryStream(bytes);
            importee = await Export(db).ImportAsync(flux, commId);
        }

        await using var verif = _factory.CreateContext();
        Assert.Equal("#123456", (await verif.Leagues.FindAsync(importee.Id))!.Couleur);
    }
}
