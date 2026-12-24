using System.Text;
using System.Text.Json.Nodes;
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
/// Renvoi d'un joueur à l'après-match (LRB, « Embauches, Renvois et Retraites
/// Temporaires », étape 3) : le joueur quitte la Liste d'Équipe, son
/// historique de matchs reste. On ne peut pas renvoyer un joueur si cela
/// amène à moins de N le nombre de joueurs éligibles pour le prochain match —
/// N réglé par version de règles (11 en Blood Bowl, aucun en Dungeon Bowl).
/// </summary>
public class RenvoiJoueurTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static TeamService Teams(ApplicationDbContext db) => new(db, NullLogger<TeamService>.Instance);

    private static MatchService Matchs(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance, new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private record Ctx(int VersionId, int TeamId, int AdversaireId, int PositionId, int MatchId, List<int> Joueurs, int AutreJoueur);

    /// <summary>Équipe de <paramref name="nbJoueurs"/> joueurs, match en après-match.</summary>
    private async Task<Ctx> SetupAsync(int nbJoueurs, int? minimum = null)
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("comm");
        var c1 = DataSeeder.CreateUser("c1");
        var c2 = DataSeeder.CreateUser("c2");
        db.Users.AddRange(comm, c1, c2);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        if (minimum is int m) rv.MinJoueursApresRenvoi = m;
        var (tt, pos) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        pos.QuantiteMax = 16;
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);
        var equipe = await DataSeeder.SeedTeamAsync(db, ligue.Id, c1.Id, tt.Id, "Les Rouges");
        equipe.Tresorerie = 500_000;
        var adv = await DataSeeder.SeedTeamAsync(db, ligue.Id, c2.Id, tt.Id, "Les Bleus");
        var joueurs = new List<int>();
        for (var i = 1; i <= nbJoueurs; i++)
            joueurs.Add((await DataSeeder.SeedPlayerAsync(db, equipe.Id, pos.Id, $"J{i}", i)).Id);
        var autre = await DataSeeder.SeedPlayerAsync(db, adv.Id, pos.Id, "Adverse", 1);
        var match = await DataSeeder.SeedMatchAsync(db, equipe.Id, adv.Id);
        match.Statut = MatchStatus.ValidationCompetences;
        var feuille = new MatchSheet { MatchId = match.Id, SaisiParId = c2.Id };
        db.MatchSheets.Add(feuille);
        await db.SaveChangesAsync();
        // Historique : le joueur 1 a joué ce match.
        db.MatchPlayerRecords.Add(new MatchPlayerRecord { MatchSheetId = feuille.Id, TeamPlayerId = joueurs[0], EstCoteDomicile = true, Touchdowns = 2 });
        await db.SaveChangesAsync();
        return new(rv.Id, equipe.Id, adv.Id, pos.Id, match.Id, joueurs, autre.Id);
    }

    private async Task ValiderAsync(Ctx c, List<int> renvois, int recrues = 0, int relances = 0)
    {
        await using var db = _factory.CreateContext();
        var nouveaux = Enumerable.Range(0, recrues).Select(i => (c.PositionId, $"Recrue{i}", 50 + i)).ToList();
        await Matchs(db).ValiderApresMatchCoachAsync(c.MatchId, c.TeamId, [], nouveaux, relances, Teams(db), renvois);
    }

    private async Task<TeamPlayer> JoueurAsync(int id)
    {
        await using var db = _factory.CreateContext();
        return await db.TeamPlayers.AsNoTracking().SingleAsync(j => j.Id == id);
    }

    [Fact]
    public async Task Renvoi_QuitteLEffectifEtLaVea_HistoriqueConserve()
    {
        var c = await SetupAsync(13);
        int veaAvant;
        await using (var db = _factory.CreateContext())
            veaAvant = VeaCalculator.Calculer((await Teams(db).GetEquipeAsync(c.TeamId))!);

        await ValiderAsync(c, [c.Joueurs[0]]);

        var j = await JoueurAsync(c.Joueurs[0]);
        Assert.True(j.EstRetraite);
        Assert.NotNull(j.RenvoyeLe);
        await using var verif = _factory.CreateContext();
        Assert.Equal(1, await verif.MatchPlayerRecords.CountAsync(r => r.TeamPlayerId == j.Id));
        var t = (await Teams(verif).GetEquipeAsync(c.TeamId))!;
        Assert.Equal(12, t.Joueurs.Count(x => !x.EstMort && !x.EstRetraite));
        Assert.True(VeaCalculator.Calculer(t) < veaAvant);
        Assert.True((await verif.MatchSheets.SingleAsync()).ApresMatchDomicileValide);
    }

    /// <summary>
    /// LRB : pas de renvoi qui laisse moins de 11 joueurs éligibles. Le refus
    /// tombe AVANT toute écriture : ni relance achetée, ni après-match validé.
    /// </summary>
    [Fact]
    public async Task Renvoi_SousLeMinimum_Refuse_RienNestEcrit()
    {
        var c = await SetupAsync(11);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c, [c.Joueurs[1]], relances: 1));
        Assert.Contains("11", ex.Message);

        Assert.False((await JoueurAsync(c.Joueurs[1])).EstRetraite);
        await using var verif = _factory.CreateContext();
        Assert.Equal(500_000, (await verif.Teams.SingleAsync(t => t.Id == c.TeamId)).Tresorerie);
        Assert.False((await verif.MatchSheets.SingleAsync()).ApresMatchDomicileValide);
    }

    /// <summary>
    /// Après-match tout ou rien : un refus APRÈS les embauches et le renvoi
    /// (relances impayables) n'en laisse aucune trace.
    /// </summary>
    [Fact]
    public async Task ApresMatch_RefusEnCoursDeRoute_RienNestEcrit()
    {
        var c = await SetupAsync(13);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c, [c.Joueurs[1]], recrues: 1, relances: 10));

        Assert.Null((await JoueurAsync(c.Joueurs[1])).RenvoyeLe);
        await using var verif = _factory.CreateContext();
        Assert.Equal(13, await verif.TeamPlayers.CountAsync(j => j.TeamId == c.TeamId));
        Assert.Equal(500_000, (await verif.Teams.SingleAsync(t => t.Id == c.TeamId)).Tresorerie);
        Assert.False((await verif.MatchSheets.SingleAsync()).ApresMatchDomicileValide);
    }

    /// <summary>Étape 2 avant l'étape 3 : les recrues du même après-match comptent.</summary>
    [Fact]
    public async Task Renvoi_RecrueDuMemeApresMatch_Comptee()
    {
        var c = await SetupAsync(11);
        await ValiderAsync(c, [c.Joueurs[1]], recrues: 1);
        Assert.True((await JoueurAsync(c.Joueurs[1])).EstRetraite);
    }

    /// <summary>Un joueur qui rate le prochain match n'est pas « éligible ».</summary>
    [Fact]
    public async Task Renvoi_JoueurQuiRateLeProchainMatch_NeComptePas()
    {
        var c = await SetupAsync(12);
        await using (var db = _factory.CreateContext())
        {
            (await db.TeamPlayers.FindAsync(c.Joueurs[2]))!.ManqueSuivantMatch = true;
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c, [c.Joueurs[1]]));
    }

    /// <summary>
    /// Équipe déjà sous le minimum : renvoyer un joueur en retraite temporaire
    /// ne fait pas baisser l'effectif éligible (autorisé) ; un joueur éligible, si.
    /// </summary>
    [Fact]
    public async Task Renvoi_DejaSousLeMinimum_RetraiteTemporaireAutorisee_EligibleRefuse()
    {
        var c = await SetupAsync(11);
        await using (var db = _factory.CreateContext())
        {
            (await db.TeamPlayers.FindAsync(c.Joueurs[10]))!.EstRetraite = true;   // 10 éligibles
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c, [c.Joueurs[1]]));
        await ValiderAsync(c, [c.Joueurs[10]]);
        Assert.NotNull((await JoueurAsync(c.Joueurs[10])).RenvoyeLe);
    }

    /// <summary>Dungeon Bowl : aucun minimum, la version le règle à 0.</summary>
    [Fact]
    public async Task Renvoi_SansMinimum_Autorise()
    {
        var c = await SetupAsync(3, minimum: 0);
        await ValiderAsync(c, [c.Joueurs[0], c.Joueurs[1]]);
        Assert.True((await JoueurAsync(c.Joueurs[1])).EstRetraite);
    }

    [Fact]
    public async Task Renvoi_JoueurDUneAutreEquipe_Refuse()
    {
        var c = await SetupAsync(13);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c, [c.AutreJoueur]));
        Assert.False((await JoueurAsync(c.AutreJoueur)).EstRetraite);
    }

    [Fact]
    public async Task Renvoi_JoueurDejaAbsent_Refuse()
    {
        var c = await SetupAsync(13);
        await using (var db = _factory.CreateContext())
        {
            (await db.TeamPlayers.FindAsync(c.Joueurs[3]))!.EstMort = true;
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c, [c.Joueurs[3]]));
        Assert.Null((await JoueurAsync(c.Joueurs[3])).RenvoyeLe);
    }

    [Fact]
    public async Task Renvoi_DejaRenvoye_Refuse()
    {
        var c = await SetupAsync(13);
        await ValiderAsync(c, [c.Joueurs[5]]);
        await using (var db = _factory.CreateContext())
        {
            var f = await db.MatchSheets.SingleAsync();
            f.ApresMatchDomicileValide = false;
            (await db.Matches.FindAsync(c.MatchId))!.Statut = MatchStatus.ValidationCompetences;
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c, [c.Joueurs[5]]));
    }

    [Fact]
    public async Task Renvoi_Capitaine_PerdSonTitre()
    {
        var c = await SetupAsync(13);
        await using (var db = _factory.CreateContext())
        {
            (await db.TeamPlayers.FindAsync(c.Joueurs[4]))!.EstCapitaine = true;
            await db.SaveChangesAsync();
        }
        await ValiderAsync(c, [c.Joueurs[4]]);
        Assert.False((await JoueurAsync(c.Joueurs[4])).EstCapitaine);
    }

    /// <summary>
    /// Un joueur mis en retraite temporaire PUIS renvoyé à l'après-match d'un
    /// AUTRE match (ou en saisie libre) : corriger la feuille inverse la
    /// retraite temporaire, mais ne doit pas le faire revenir.
    /// </summary>
    [Fact]
    public async Task CorrectionFeuille_InversionRetraiteTemporaire_NeRamenePasUnRenvoyeDAilleurs()
    {
        var c = await SetupAsync(13);
        await using (var db = _factory.CreateContext())
        {
            var j = (await db.TeamPlayers.FindAsync(c.Joueurs[0]))!;
            j.EstRetraite = true;
            db.PlayerInjuries.Add(new PlayerInjury { TeamPlayerId = j.Id, MatchId = c.MatchId, Type = InjuryType.RetraiteTemporaire });
            Teams(db).AppliquerRenvois([j]);                // renvoi sans lien avec ce match
            await db.SaveChangesAsync();
        }

        await using (var db = _factory.CreateContext())
            await Matchs(db).ModifierFeuilleAsync(c.MatchId, new MatchSheet(), []);

        var apres = await JoueurAsync(c.Joueurs[0]);
        Assert.True(apres.EstRetraite);
        Assert.NotNull(apres.RenvoyeLe);
    }

    /// <summary>
    /// Le renvoi fait à l'après-match DE CE match, lui, est un choix que la
    /// correction annule avec le reste : le joueur revient (et la retraite
    /// temporaire que portait l'ancienne feuille est inversée avec elle).
    /// </summary>
    [Fact]
    public async Task CorrectionFeuille_AnnuleLeRenvoiDeSonApresMatch()
    {
        var c = await SetupAsync(13);
        await using (var db = _factory.CreateContext())
        {
            var j = (await db.TeamPlayers.FindAsync(c.Joueurs[0]))!;
            j.EstRetraite = true;
            db.PlayerInjuries.Add(new PlayerInjury { TeamPlayerId = j.Id, MatchId = c.MatchId, Type = InjuryType.RetraiteTemporaire });
            await db.SaveChangesAsync();
        }
        await ValiderAsync(c, [c.Joueurs[0]]);
        Assert.Equal(c.MatchId, (await JoueurAsync(c.Joueurs[0])).RenvoyeApresMatchId);

        await using (var db = _factory.CreateContext())
            await Matchs(db).ModifierFeuilleAsync(c.MatchId, new MatchSheet(), []);

        var apres = await JoueurAsync(c.Joueurs[0]);
        Assert.False(apres.EstRetraite);
        Assert.Null(apres.RenvoyeLe);
    }

    // ── Réglage par version : clonage, export/import ─────────────────────────

    [Fact]
    public async Task MinimumParVersion_Clone_EtExportImport()
    {
        int gameId, versionId;
        await using (var db = _factory.CreateContext())
        {
            var (game, v) = await DataSeeder.SeedGameAsync(db);
            v.MinJoueursApresRenvoi = 7;
            await db.SaveChangesAsync();
            (gameId, versionId) = (game.Id, v.Id);
        }

        await using (var db = _factory.CreateContext())
        {
            var clone = await new DataEditService(db, NullLogger<DataEditService>.Instance).CreerVersionAsync(gameId, "Clone", versionId);
            Assert.Equal(7, (await db.RulesVersions.AsNoTracking().SingleAsync(v => v.Id == clone.Id)).MinJoueursApresRenvoi);
        }

        byte[] json;
        await using (var db = _factory.CreateContext())
            json = await new GameDataExportService(db, NullLogger<GameDataExportService>.Instance).ExportAsync(versionId);
        await using (var db = _factory.CreateContext())
        {
            var (ok, err) = await new GameDataExportService(db, NullLogger<GameDataExportService>.Instance)
                .ImportAsync(new MemoryStream(json), gameId, "Réimportée");
            Assert.True(ok, string.Join(" ; ", err));
            Assert.Equal(7, (await db.RulesVersions.SingleAsync(v => v.Nom == "Réimportée")).MinJoueursApresRenvoi);
        }
    }

    /// <summary>Fichier exporté avant le réglage : valeur du jeu (11 en Blood Bowl, 0 en Dungeon Bowl).</summary>
    [Theory]
    [InlineData(GameType.BloodBowl, 11)]
    [InlineData(GameType.DungeonBowl, 0)]
    public async Task MinimumParVersion_ImportDUnAncienFichier_ValeurDuJeu(GameType type, int attendu)
    {
        int gameId, versionId;
        await using (var db = _factory.CreateContext())
        {
            var (game, v) = await DataSeeder.SeedGameAsync(db);
            game.Type = type;
            await db.SaveChangesAsync();
            (gameId, versionId) = (game.Id, v.Id);
        }
        byte[] json;
        await using (var db = _factory.CreateContext())
            json = await new GameDataExportService(db, NullLogger<GameDataExportService>.Instance).ExportAsync(versionId);
        var noeud = JsonNode.Parse(json)!.AsObject();
        var cle = noeud.Select(kv => kv.Key).Single(k => k.Equals("MinJoueursApresRenvoi", StringComparison.OrdinalIgnoreCase));
        noeud.Remove(cle);

        await using (var db = _factory.CreateContext())
        {
            var (ok, err) = await new GameDataExportService(db, NullLogger<GameDataExportService>.Instance)
                .ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(noeud.ToJsonString())), gameId, "Ancienne");
            Assert.True(ok, string.Join(" ; ", err));
            Assert.Equal(attendu, (await db.RulesVersions.SingleAsync(v => v.Nom == "Ancienne")).MinJoueursApresRenvoi);
        }
    }

    [Fact]
    public async Task MinimumParVersion_Modifiable_Borne()
    {
        int versionId;
        await using (var db = _factory.CreateContext())
            versionId = (await DataSeeder.SeedGameAsync(db)).version.Id;
        await using (var db = _factory.CreateContext())
        {
            var svc = new DataEditService(db, NullLogger<DataEditService>.Instance);
            await svc.ModifierMinJoueursApresRenvoiAsync(versionId, 6);
            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.ModifierMinJoueursApresRenvoiAsync(versionId, -1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.ModifierMinJoueursApresRenvoiAsync(versionId, 17));
        }
        await using var verif = _factory.CreateContext();
        Assert.Equal(6, (await verif.RulesVersions.SingleAsync()).MinJoueursApresRenvoi);
    }
}
