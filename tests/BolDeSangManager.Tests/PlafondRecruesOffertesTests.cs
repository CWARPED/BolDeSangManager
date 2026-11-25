using BolDeSangManager.Data;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Plafond de recrues offertes par après-match (« Maîtres de la Non-Vie »,
/// <see cref="TeamTypeSpecialRule.LimiteParApresMatch"/>, 0 = sans limite) :
/// un réglage de l'admin ne doit être perdu ni par le clonage d'une version,
/// ni par un redémarrage du serveur.
/// </summary>
public class PlafondRecruesOffertesTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    /// <summary>Version avec deux races liées à la règle : plafond 3 et « sans limite ».</summary>
    private async Task<(int gameId, int versionId)> SeedAsync()
    {
        await using var db = _factory.CreateContext();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var regle = new SpecialRule
        {
            RulesVersionId = rv.Id, Nom = "Maîtres de la Non-Vie",
            Code = SpecialRuleCodes.RecrutementGratuitParMotCle
        };
        db.SpecialRules.Add(regle);
        var morts = new TeamType { GameId = game.Id, RulesVersionId = rv.Id, Nom = "Morts-Vivants", CoutRelance = 70_000 };
        var necro = new TeamType { GameId = game.Id, RulesVersionId = rv.Id, Nom = "Nécromantiques", CoutRelance = 70_000 };
        db.TeamTypes.AddRange(morts, necro);
        await db.SaveChangesAsync();
        db.TeamTypeSpecialRules.AddRange(
            new TeamTypeSpecialRule { TeamTypeId = morts.Id, SpecialRuleId = regle.Id, OptionsChoix = "Trois-quart", LimiteParApresMatch = 3 },
            new TeamTypeSpecialRule { TeamTypeId = necro.Id, SpecialRuleId = regle.Id, OptionsChoix = "Trois-quart", LimiteParApresMatch = 0 });
        await db.SaveChangesAsync();
        return (game.Id, rv.Id);
    }

    private async Task<Dictionary<string, int>> PlafondsAsync(int versionId)
    {
        await using var db = _factory.CreateContext();
        return await db.TeamTypeSpecialRules.Include(l => l.TeamType)
            .Where(l => l.TeamType.RulesVersionId == versionId)
            .ToDictionaryAsync(l => l.TeamType.Nom, l => l.LimiteParApresMatch);
    }

    [Fact]
    public async Task ClonerVersion_ConserveLePlafond()
    {
        var (gameId, versionId) = await SeedAsync();

        int cloneId;
        await using (var db = _factory.CreateContext())
            cloneId = (await new DataEditService(db, NullLogger<DataEditService>.Instance)
                .CreerVersionAsync(gameId, "Saison 4", versionId)).Id;

        var plafonds = await PlafondsAsync(cloneId);
        Assert.Equal(3, plafonds["Morts-Vivants"]);
        Assert.Equal(0, plafonds["Nécromantiques"]);
    }

    /// <summary>
    /// « 0 = sans limite » est un choix proposé en admin : le démarrage ne doit
    /// plus le remettre à 1 (le rattrapage d'origine est désormais une
    /// migration jouée une seule fois).
    /// </summary>
    [Fact]
    public async Task Demarrage_NeRemetPasLePlafondSansLimiteA1()
    {
        var (_, versionId) = await SeedAsync();

        await using (var db = _factory.CreateContext())
        {
            await DbSeeder.ActiverComportementsAutomatiquesAsync(db, NullLogger.Instance);
            await DbSeeder.ActiverComportementsAutomatiquesAsync(db, NullLogger.Instance);
        }

        var plafonds = await PlafondsAsync(versionId);
        Assert.Equal(0, plafonds["Nécromantiques"]);
        Assert.Equal(3, plafonds["Morts-Vivants"]);
    }

    /// <summary>
    /// Une ligue thématique supprimée en admin ne revient pas au démarrage
    /// quand la version a déjà son catalogue (il appartient à l'association).
    /// </summary>
    [Fact]
    public async Task Demarrage_NeRecreePasUneLigueThematiqueSupprimee()
    {
        var (_, versionId) = await SeedAsync();
        await using (var db = _factory.CreateContext())
        {
            db.StarPlayers.Add(new StarPlayer { RulesVersionId = versionId, Nom = "Grim", Cout = 200_000 });
            await db.SaveChangesAsync();
            await DbSeeder.SeedCoupsDePouceEtStarPlayersAsync(db, NullLogger.Instance);
        }

        await using var verif = _factory.CreateContext();
        Assert.Empty(await verif.ThemedLeagues.Where(l => l.RulesVersionId == versionId).ToListAsync());
    }

    /// <summary>Contre-épreuve : catalogue vide → les ligues initiales sont bien créées.</summary>
    [Fact]
    public async Task Demarrage_CatalogueVide_CreeLesLiguesInitiales()
    {
        var (_, versionId) = await SeedAsync();
        await using (var db = _factory.CreateContext())
            await DbSeeder.SeedCoupsDePouceEtStarPlayersAsync(db, NullLogger.Instance);

        await using var verif = _factory.CreateContext();
        var noms = await verif.ThemedLeagues.Where(l => l.RulesVersionId == versionId).Select(l => l.Nom).ToListAsync();
        Assert.Contains(BolDeSangManager.Data.Seeding.InducementSeedData.LiguesAAjouter[0], noms);
    }

    // ── Migration PlafondRecruesOffertesUneSeuleFois ────────────────────────

    /// <summary>Le 0 posé par l'AddColumn sur une règle branchée passe à 1 ; un plafond choisi (3) reste.</summary>
    [Fact]
    public async Task Migration_Repare0SurRegleBranchee_EtLaisseLesAutres()
    {
        var (_, versionId) = await SeedAsync();
        await using (var db = _factory.CreateContext())
        {
            // Une autre règle (non branchée) avec un lien à 0 : contre-épreuve.
            var autre = new SpecialRule { RulesVersionId = versionId, Nom = "Bagarreurs", Code = "" };
            db.SpecialRules.Add(autre);
            await db.SaveChangesAsync();
            var morts = await db.TeamTypes.FirstAsync(t => t.Nom == "Morts-Vivants");
            db.TeamTypeSpecialRules.Add(new TeamTypeSpecialRule { TeamTypeId = morts.Id, SpecialRuleId = autre.Id, LimiteParApresMatch = 0 });
            await db.SaveChangesAsync();

            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                BolDeSangManager.Migrations.PlafondRecruesOffertesUneSeuleFois.Sql));
            // Idempotent : rejouée, elle ne touche plus rien.
            Assert.Equal(0, await db.Database.ExecuteSqlRawAsync(
                BolDeSangManager.Migrations.PlafondRecruesOffertesUneSeuleFois.Sql));
        }

        await using var verif = _factory.CreateContext();
        var liens = await verif.TeamTypeSpecialRules.Include(l => l.TeamType).Include(l => l.SpecialRule).ToListAsync();
        Assert.Equal(1, liens.Single(l => l.TeamType.Nom == "Nécromantiques").LimiteParApresMatch);
        Assert.Equal(3, liens.Single(l => l.TeamType.Nom == "Morts-Vivants" && l.SpecialRule.Nom == "Maîtres de la Non-Vie").LimiteParApresMatch);
        Assert.Equal(0, liens.Single(l => l.SpecialRule.Nom == "Bagarreurs").LimiteParApresMatch);
    }

    /// <summary>
    /// Règle pas encore branchée (Code vide) dont les liens valent 0 : le
    /// branchement, fait une seule fois, pose la valeur du livre (1).
    /// </summary>
    [Fact]
    public async Task Branchement_PoseLePlafondDuLivre_UneSeuleFois()
    {
        var (_, versionId) = await SeedAsync();
        await using (var db = _factory.CreateContext())
        {
            var regle = await db.SpecialRules.FirstAsync(r => r.RulesVersionId == versionId);
            regle.Code = "";
            await db.SaveChangesAsync();
            await DbSeeder.ActiverComportementsAutomatiquesAsync(db, NullLogger.Instance);
        }

        Assert.Equal(1, (await PlafondsAsync(versionId))["Nécromantiques"]);

        // Après branchement, l'admin choisit « sans limite » : un redémarrage le garde.
        await using (var db = _factory.CreateContext())
        {
            var lien = await db.TeamTypeSpecialRules.Include(l => l.TeamType).FirstAsync(l => l.TeamType.Nom == "Nécromantiques");
            lien.LimiteParApresMatch = 0;
            await db.SaveChangesAsync();
            await DbSeeder.ActiverComportementsAutomatiquesAsync(db, NullLogger.Instance);
        }
        Assert.Equal(0, (await PlafondsAsync(versionId))["Nécromantiques"]);
    }
}
