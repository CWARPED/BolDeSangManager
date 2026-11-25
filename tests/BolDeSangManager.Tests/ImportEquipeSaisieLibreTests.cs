using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Saisie libre — importer une de SES équipes d'une autre ligue de la même
/// version de règles, pour continuer de jouer avec. C'est une COPIE :
/// l'originale reste intacte dans sa ligue (ses matchs la référencent).
/// </summary>
public class ImportEquipeSaisieLibreTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static TeamService Teams(ApplicationDbContext db) => new(db, NullLogger<TeamService>.Instance);

    private static SaisieLibreService Libre(ApplicationDbContext db, bool commissaire = false) =>
        new(db, new StubAuth(commissaire), Teams(db),
            new JoueurEditionService(db, new StubAuth(commissaire), NullLogger<JoueurEditionService>.Instance),
            NullLogger<SaisieLibreService>.Instance);

    private sealed class StubAuth(bool commissaire) : IAuthorizationService
    {
        public Task<bool> EstAdminAsync(string userId) => Task.FromResult(false);
        public Task<bool> EstGrandCommissaireAsync(string userId) => Task.FromResult(false);
        public Task<bool> EstCommissaireDeLigueAsync(string userId, int ligueId) => Task.FromResult(commissaire);
        public Task<bool> PeutGererLigueAsync(string userId, int ligueId) => Task.FromResult(commissaire);
        public Task<bool> PeutEditerDonneesAsync(string userId) => Task.FromResult(false);
        public Task<bool> PeutGererSettingsAsync(string userId) => Task.FromResult(false);
    }

    private record Contexte(string Coach, string Autre, int VersionId, int GameId, int SourceLigueId,
        int CibleLigueId, int SourceTeamId, int PositionId, int SkillId, int InducementId, int MatchId);

    /// <summary>
    /// Ligue source classique en cours, équipe « vécue » du coach : un joueur
    /// progressé (PSP, compétence, amélioration, +1 AG, BP liée à un match, RPM,
    /// Haine, capitaine), un mort, un retraité, 3 relances, 1 apothicaire, un
    /// coup de pouce, des stats de classement. Ligue cible en saisie libre,
    /// inscriptions ouvertes, même version.
    /// </summary>
    private async Task<Contexte> SetupAsync(bool cibleLibre = true,
        LeagueStatus cibleStatut = LeagueStatus.Inscription)
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("comm");
        var coach = DataSeeder.CreateUser("coach");
        var autre = DataSeeder.CreateUser("autre");
        db.Users.AddRange(comm, coach, autre);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (tt, pos) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var (blocage, _) = await DataSeeder.SeedSkillsAsync(db);
        var cdp = new Inducement { RulesVersionId = rv.Id, Nom = "Pot-de-vin", Cout = 100_000, QuantiteMax = 3 };
        db.Inducements.Add(cdp);

        var source = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);
        source.Nom = "Ligue d'origine";
        var cible = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, cibleStatut);
        cible.Nom = "Open libre";
        cible.SaisieLibre = cibleLibre;
        await db.SaveChangesAsync();

        var equipe = await DataSeeder.SeedTeamAsync(db, source.Id, coach.Id, tt.Id, "Les Revenants");
        equipe.Tresorerie = 230_000;
        equipe.DiviniteChoisie = "Nurgle";
        equipe.PointsLigue = 12; equipe.NombreVictoires = 4; equipe.NombreMatchsJoues = 6;
        equipe.TouchdownsMarques = 9;
        var adversaire = await DataSeeder.SeedTeamAsync(db, source.Id, autre.Id, tt.Id, "Adversaires");
        var match = await DataSeeder.SeedMatchAsync(db, equipe.Id, adversaire.Id);

        var star = await DataSeeder.SeedPlayerAsync(db, equipe.Id, pos.Id, "Grishnak", 7);
        star.PointsStarPlayer = 11;
        star.ModAgilite = 1;
        star.ManqueSuivantMatch = true;
        star.Haines = "Orque";
        star.EstCapitaine = true;
        star.RecrueGratuiteMatchId = match.Id;
        db.TeamPlayerSkills.Add(new TeamPlayerSkill { TeamPlayerId = star.Id, SkillId = blocage.Id, EstCompetenceDepart = false });
        db.PlayerImprovements.Add(new PlayerImprovement
        {
            TeamPlayerId = star.Id, Palier = 1, Type = ImprovementType.SelectionPrimaire,
            SkillId = blocage.Id, PspDepensee = 6, ValeurHausse = 20_000
        });
        db.PlayerImprovements.Add(new PlayerImprovement
        {
            TeamPlayerId = star.Id, Palier = 2, Type = ImprovementType.AmeliorationCarac,
            StatAmelioree = AffectedStat.Agilite, PspDepensee = 12, ValeurHausse = 30_000
        });
        db.PlayerInjuries.Add(new PlayerInjury
        {
            TeamPlayerId = star.Id, MatchId = match.Id, Type = InjuryType.BlessurePersistante, Description = "BP"
        });

        var mort = await DataSeeder.SeedPlayerAsync(db, equipe.Id, pos.Id, "Feu Bob", 3);
        mort.EstMort = true;
        var retraite = await DataSeeder.SeedPlayerAsync(db, equipe.Id, pos.Id, "Papy", 4);
        retraite.EstRetraite = true;
        await DataSeeder.SeedPlayerAsync(db, equipe.Id, pos.Id, "Bleu", 2);

        var staffSource = await db.LeagueStaffTypes.Where(s => s.LeagueId == source.Id).ToListAsync();
        db.TeamStaffs.Add(new TeamStaff { TeamId = equipe.Id, LeagueStaffTypeId = staffSource.Single(s => s.Nom == StaffService.NomRelances).Id, Quantite = 3 });
        db.TeamStaffs.Add(new TeamStaff { TeamId = equipe.Id, LeagueStaffTypeId = staffSource.Single(s => s.Nom == StaffService.NomApothicaire).Id, Quantite = 1 });
        db.TeamInducements.Add(new TeamInducement { TeamId = equipe.Id, InducementId = cdp.Id, Quantite = 2 });
        await db.SaveChangesAsync();

        return new(coach.Id, autre.Id, rv.Id, game.Id, source.Id, cible.Id, equipe.Id, pos.Id, blocage.Id, cdp.Id, match.Id);
    }

    private async Task<int> ImporterAsync(Contexte c)
    {
        await using var db = _factory.CreateContext();
        return (await Libre(db).ImporterEquipeAsync(c.CibleLigueId, c.SourceTeamId, c.Coach)).TeamId;
    }

    // ── Ce qui est repris ───────────────────────────────────────────────────

    [Fact]
    public async Task Import_CopieLEquipeDansLaLigueCible_AvecTresorerieEtOrigine()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);

        await using var db = _factory.CreateContext();
        var t = await db.Teams.SingleAsync(x => x.Id == id);
        Assert.NotEqual(c.SourceTeamId, id);
        Assert.Equal(c.CibleLigueId, t.LeagueId);
        Assert.Equal(c.Coach, t.CoachId);
        Assert.Equal("Les Revenants", t.Nom);
        Assert.Equal(230_000, t.Tresorerie);
        Assert.Equal("Nurgle", t.DiviniteChoisie);
        Assert.Equal(c.SourceTeamId, t.ImporteeDeTeamId);
        Assert.Null(t.DivisionId);
    }

    [Fact]
    public async Task Import_ClassementEtStatistiques_RepartentAZero()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);

        await using var db = _factory.CreateContext();
        var t = await db.Teams.SingleAsync(x => x.Id == id);
        Assert.Equal(0, t.PointsLigue);
        Assert.Equal(0, t.NombreVictoires);
        Assert.Equal(0, t.NombreMatchsJoues);
        Assert.Equal(0, t.TouchdownsMarques);
    }

    [Fact]
    public async Task Import_JoueursVivants_AvecToutLeurAcquis()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);

        await using var db = _factory.CreateContext();
        var joueurs = await db.TeamPlayers
            .Include(j => j.Competences).Include(j => j.Improvements).Include(j => j.Blessures)
            .Where(j => j.TeamId == id).ToListAsync();
        Assert.Equal(["Bleu", "Grishnak"], joueurs.Select(j => j.Nom).Order().ToList());

        var g = joueurs.Single(j => j.Nom == "Grishnak");
        Assert.Equal(7, g.Numero);
        Assert.Equal(c.PositionId, g.PlayerPositionId);
        Assert.Equal(11, g.PointsStarPlayer);
        Assert.Equal(1, g.ModAgilite);
        Assert.True(g.ManqueSuivantMatch);
        Assert.Equal("Orque", g.Haines);
        Assert.True(g.EstCapitaine);
        Assert.Equal(c.SkillId, g.Competences.Single().SkillId);
        Assert.False(g.Competences.Single().EstCompetenceDepart);
        Assert.Equal([1, 2], g.Improvements.Select(i => i.Palier).Order().ToList());
        var amelio = g.Improvements.Single(i => i.Palier == 2);
        Assert.Equal(AffectedStat.Agilite, amelio.StatAmelioree);
        Assert.Equal(12, amelio.PspDepensee);
        Assert.Equal(30_000, amelio.ValeurHausse);
        Assert.Equal(InjuryType.BlessurePersistante, g.Blessures.Single().Type);
    }

    /// <summary>
    /// Corriger une feuille de l'ancienne ligue inverse ce qui pointe vers ses
    /// matchs : la copie ne doit RIEN pointer vers eux.
    /// </summary>
    [Fact]
    public async Task Import_LiensVersLesAnciensMatchs_RemisAVide()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);

        await using var db = _factory.CreateContext();
        var g = await db.TeamPlayers.Include(j => j.Blessures).Include(j => j.Improvements)
            .SingleAsync(j => j.TeamId == id && j.Nom == "Grishnak");
        Assert.Null(g.RecrueGratuiteMatchId);
        Assert.All(g.Blessures, b => Assert.Null(b.MatchId));
        Assert.All(g.Improvements, i => Assert.Null(i.MatchSheetId));
    }

    [Fact]
    public async Task Import_StaffEtCoupsDePouce_Repris()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);

        await using var db = _factory.CreateContext();
        var t = await db.Teams.Include(x => x.Staff).ThenInclude(s => s.LeagueStaffType)
            .Include(x => x.CoupsDePouce).SingleAsync(x => x.Id == id);
        Assert.All(t.Staff, s => Assert.Equal(c.CibleLigueId, s.LeagueStaffType.LeagueId));
        Assert.Equal(3, t.Staff.Single(s => s.LeagueStaffType.Nom == StaffService.NomRelances).Quantite);
        Assert.Equal(1, t.Staff.Single(s => s.LeagueStaffType.Nom == StaffService.NomApothicaire).Quantite);
        Assert.Equal(3, t.NombreRelances);
        Assert.True(t.Apothicaire);
        var cdp = t.CoupsDePouce.Single();
        Assert.Equal(c.InducementId, cdp.InducementId);
        Assert.Equal(2, cdp.Quantite);
    }

    /// <summary>Un staff que la ligue cible n'a pas : signalé, pas inventé.</summary>
    [Fact]
    public async Task Import_StaffAbsentDeLaLigueCible_SignaleEtNonRepris()
    {
        var c = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            await db.LeagueStaffTypes.Where(s => s.LeagueId == c.CibleLigueId && s.Nom == StaffService.NomApothicaire)
                .ExecuteDeleteAsync();
        }

        ImportEquipeResultat r;
        await using (var db = _factory.CreateContext())
            r = await Libre(db).ImporterEquipeAsync(c.CibleLigueId, c.SourceTeamId, c.Coach);

        Assert.Contains(r.NonRepris, n => n.Contains(StaffService.NomApothicaire));
        await using var verif = _factory.CreateContext();
        Assert.Single(await verif.TeamStaffs.Where(s => s.TeamId == r.TeamId).ToListAsync());
    }

    [Fact]
    public async Task Import_EstTraceDansLHistoriqueDeLaSaisieLibre()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);

        await using var db = _factory.CreateContext();
        var trace = await db.ModificationsLibres.SingleAsync(m => m.TeamId == id);
        Assert.Equal(c.Coach, trace.UserId);
        Assert.Contains("Ligue d'origine", trace.Avant);
    }

    /// <summary>Contre-épreuve d'indépendance : l'originale n'a pas bougé.</summary>
    [Fact]
    public async Task Import_LEquipeOriginale_ResteIntacte()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);

        await using var db = _factory.CreateContext();
        var o = await db.Teams.Include(t => t.Joueurs).Include(t => t.Staff).Include(t => t.CoupsDePouce)
            .SingleAsync(t => t.Id == c.SourceTeamId);
        Assert.Equal(c.SourceLigueId, o.LeagueId);
        Assert.Equal(12, o.PointsLigue);
        Assert.Equal(4, o.Joueurs.Count);
        Assert.Equal(2, o.Staff.Count);
        Assert.Single(o.CoupsDePouce);
        Assert.Null(o.ImporteeDeTeamId);

        // Les deux équipes évoluent séparément : modifier la copie ne touche pas l'originale.
        var copie = await db.TeamPlayers.SingleAsync(j => j.TeamId == id && j.Nom == "Grishnak");
        copie.PointsStarPlayer = 0;
        await db.SaveChangesAsync();
        Assert.Equal(11, (await db.TeamPlayers.AsNoTracking()
            .SingleAsync(j => j.TeamId == c.SourceTeamId && j.Nom == "Grishnak")).PointsStarPlayer);
    }

    // ── Refus ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Import_LigueCiblePasEnSaisieLibre_Refuse()
    {
        var c = await SetupAsync(cibleLibre: false);
        await using var db = _factory.CreateContext();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Libre(db).ImporterEquipeAsync(c.CibleLigueId, c.SourceTeamId, c.Coach));
        Assert.Contains("saisie libre", ex.Message);
    }

    [Fact]
    public async Task Import_InscriptionsFermees_Refuse()
    {
        var c = await SetupAsync(cibleStatut: LeagueStatus.EnCours);
        await using var db = _factory.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Libre(db).ImporterEquipeAsync(c.CibleLigueId, c.SourceTeamId, c.Coach));
    }

    [Fact]
    public async Task Import_VersionDeReglesDifferente_Refuse()
    {
        var c = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            var v2 = new RulesVersion { GameId = c.GameId, Nom = "Saison 4", Ordre = 2 };
            db.RulesVersions.Add(v2);
            await db.SaveChangesAsync();
            await db.Leagues.Where(l => l.Id == c.CibleLigueId)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.RulesVersionId, v2.Id));
        }

        await using var act = _factory.CreateContext();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Libre(act).ImporterEquipeAsync(c.CibleLigueId, c.SourceTeamId, c.Coach));
        Assert.Contains("version", ex.Message);
    }

    /// <summary>Uniquement SES équipes — même un commissaire n'importe pas celle d'un autre.</summary>
    [Fact]
    public async Task Import_EquipeDUnAutreCoach_Refuse()
    {
        var c = await SetupAsync();
        await using var db = _factory.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Libre(db, commissaire: true).ImporterEquipeAsync(c.CibleLigueId, c.SourceTeamId, c.Autre));
    }

    [Fact]
    public async Task Import_DeuxFoisLaMemeEquipeDansLaMemeLigue_Refuse()
    {
        var c = await SetupAsync();
        await ImporterAsync(c);
        await using var db = _factory.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Libre(db).ImporterEquipeAsync(c.CibleLigueId, c.SourceTeamId, c.Coach));
        Assert.Equal(1, await db.Teams.CountAsync(t => t.LeagueId == c.CibleLigueId));
    }

    [Fact]
    public async Task Import_DepuisLaLigueCibleElleMeme_Refuse()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);
        await using var db = _factory.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Libre(db).ImporterEquipeAsync(c.CibleLigueId, id, c.Coach));
    }

    /// <summary>
    /// La refonte complète supprime puis recrée le roster : sur une équipe
    /// importée elle effacerait tout l'acquis. Refusée côté service.
    /// </summary>
    [Fact]
    public async Task ModifierEquipe_RefonteDUneEquipeImportee_Refusee()
    {
        var c = await SetupAsync();
        var id = await ImporterAsync(c);

        await using (var db = _factory.CreateContext())
            await Assert.ThrowsAsync<InvalidOperationException>(() => Teams(db).ModifierEquipeAsync(
                id, c.Coach, "Refonte", 0, new Dictionary<int, int>(), [(c.PositionId, "Neuf", 1)]));

        await using var verif = _factory.CreateContext();
        Assert.Equal(11, (await verif.TeamPlayers.SingleAsync(j => j.TeamId == id && j.Nom == "Grishnak")).PointsStarPlayer);
    }

    // ── Liste proposée à l'écran ────────────────────────────────────────────

    [Fact]
    public async Task EquipesImportables_SeulementLesMiennes_MemeVersion_PasDejaImportees()
    {
        var c = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            // Une équipe du coach dans une ligue d'une AUTRE version : exclue.
            var v2 = new RulesVersion { GameId = c.GameId, Nom = "Saison 4", Ordre = 2 };
            db.RulesVersions.Add(v2);
            await db.SaveChangesAsync();
            var tt = await db.TeamTypes.FirstAsync();
            var autreVersion = await DataSeeder.SeedLeagueAsync(db, c.GameId, v2.Id, c.Autre, LeagueStatus.EnCours);
            await DataSeeder.SeedTeamAsync(db, autreVersion.Id, c.Coach, tt.Id, "Autre version");
        }

        await using (var db = _factory.CreateContext())
        {
            var liste = await Libre(db).GetEquipesImportablesAsync(c.CibleLigueId, c.Coach);
            Assert.Equal(["Les Revenants"], liste.Select(t => t.Nom).ToList());
            Assert.Equal("Ligue d'origine", liste.Single().League.Nom);
        }

        await ImporterAsync(c);
        await using (var db = _factory.CreateContext())
            Assert.Empty(await Libre(db).GetEquipesImportablesAsync(c.CibleLigueId, c.Coach));
    }

    [Fact]
    public async Task EquipesImportables_LigueCiblePasEnSaisieLibre_Vide()
    {
        var c = await SetupAsync(cibleLibre: false);
        await using var db = _factory.CreateContext();
        Assert.Empty(await Libre(db).GetEquipesImportablesAsync(c.CibleLigueId, c.Coach));
    }
}
