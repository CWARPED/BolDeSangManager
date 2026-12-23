using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Séquence d'après-match (LRB p.57-58) : un joueur peut acheter PLUSIEURS
/// améliorations — compétences et caractéristiques — tant que ses PSP le
/// permettent, dans les limites LRB (6 au plus, +2 par carac, plafonds).
/// Tout joueur actif ayant des PSP y a droit, même absent de la feuille.
/// </summary>
public class AmeliorationsMultiplesTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static TeamService Teams(ApplicationDbContext db) => new(db, NullLogger<TeamService>.Instance);

    private static MatchService Matchs(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance, new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private static LeagueService Ligues(ApplicationDbContext db) =>
        new(db, NullLogger<LeagueService>.Instance, new AutorisationFactice(),
            new StaffService(db, NullLogger<StaffService>.Instance));

    private record Ctx(int LigueId, int TeamId, int MatchId, int SurFeuille, int HorsFeuille,
        int Adverse, int Skill1, int Skill2, int PositionId);

    /// <summary>
    /// Deux joueurs à 60 PSP : le 1er a une ligne sur la feuille, le 2nd non.
    /// Poste : M6 F3 AG3+ CP4+ AR9+ (sauf réglage).
    /// </summary>
    private async Task<Ctx> SetupAsync(Action<PlayerPosition>? poste = null, LeagueStatus statut = LeagueStatus.EnCours)
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("comm");
        var c1 = DataSeeder.CreateUser("c1");
        var c2 = DataSeeder.CreateUser("c2");
        db.Users.AddRange(comm, c1, c2);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (tt, pos) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        pos.Mouvement = 6; pos.Force = 3; pos.Agilite = "3+"; pos.CapacitePasse = "4+"; pos.Armure = "9+";
        poste?.Invoke(pos);
        var (s1, s2) = await DataSeeder.SeedSkillsAsync(db);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, statut);
        var equipe = await DataSeeder.SeedTeamAsync(db, ligue.Id, c1.Id, tt.Id, "Les Rouges");
        var adv = await DataSeeder.SeedTeamAsync(db, ligue.Id, c2.Id, tt.Id, "Les Bleus");
        var j1 = await DataSeeder.SeedPlayerAsync(db, equipe.Id, pos.Id, "Sur la feuille", 1);
        var j2 = await DataSeeder.SeedPlayerAsync(db, equipe.Id, pos.Id, "Hors feuille", 2);
        var ja = await DataSeeder.SeedPlayerAsync(db, adv.Id, pos.Id, "Adverse", 1);
        j1.PointsStarPlayer = 60; j2.PointsStarPlayer = 60; ja.PointsStarPlayer = 60;
        var match = await DataSeeder.SeedMatchAsync(db, equipe.Id, adv.Id);
        match.Statut = MatchStatus.ValidationCompetences;
        var feuille = new MatchSheet { MatchId = match.Id, SaisiParId = c2.Id };
        db.MatchSheets.Add(feuille);
        await db.SaveChangesAsync();
        db.MatchPlayerRecords.Add(new MatchPlayerRecord { MatchSheetId = feuille.Id, TeamPlayerId = j1.Id, EstCoteDomicile = true, Touchdowns = 1 });
        await db.SaveChangesAsync();
        return new(ligue.Id, equipe.Id, match.Id, j1.Id, j2.Id, ja.Id, s1.Id, s2.Id, pos.Id);
    }

    private async Task ValiderAsync(Ctx c, List<AmeliorationChoisie> ameliorations)
    {
        await using var db = _factory.CreateContext();
        await Matchs(db).ValiderApresMatchCoachAsync(c.MatchId, c.TeamId, ameliorations, [], 0, Teams(db));
    }

    private async Task<TeamPlayer> JoueurAsync(int id)
    {
        await using var db = _factory.CreateContext();
        return await db.TeamPlayers.AsNoTracking()
            .Include(j => j.Improvements).Include(j => j.Competences)
            .SingleAsync(j => j.Id == id);
    }

    [Fact]
    public async Task ApresMatch_DeuxCompetencesEtUneCarac_MemeJoueur_RangsSuccessifs()
    {
        var c = await SetupAsync();

        await ValiderAsync(c,
        [
            AmeliorationChoisie.Competence(c.SurFeuille, c.Skill1, estPrincipale: true, psp: 6),
            AmeliorationChoisie.Competence(c.SurFeuille, c.Skill2, estPrincipale: false, psp: 12),
            AmeliorationChoisie.Caracteristique(c.SurFeuille, AffectedStat.Force, psp: 20),
        ]);

        var j = await JoueurAsync(c.SurFeuille);
        Assert.Equal(60 - 6 - 12 - 20, j.PointsStarPlayer);
        Assert.Equal([1, 2, 3], j.Improvements.OrderBy(i => i.Palier).Select(i => i.Palier));
        Assert.Equal(2, j.Competences.Count(x => !x.EstCompetenceDepart));
        Assert.Equal(1, j.ModForce);
        Assert.Equal(ImprovementType.AmeliorationForceArmure,
            j.Improvements.Single(i => i.StatAmelioree == AffectedStat.Force).Type);
    }

    /// <summary>LRB : tout joueur ayant des PSP progresse, pas seulement ceux de la feuille.</summary>
    [Fact]
    public async Task ApresMatch_JoueurAbsentDeLaFeuille_PeutProgresser()
    {
        var c = await SetupAsync();

        await ValiderAsync(c, [AmeliorationChoisie.Caracteristique(c.HorsFeuille, AffectedStat.Mouvement, psp: 14)]);

        var j = await JoueurAsync(c.HorsFeuille);
        Assert.Equal(1, j.ModMouvement);
        Assert.Equal(46, j.PointsStarPlayer);
    }

    /// <summary>L'id posté n'est pas une preuve d'appartenance : joueur adverse refusé, rien d'écrit.</summary>
    [Fact]
    public async Task ApresMatch_JoueurDeLAdversaire_Refuse_RienNestEcrit()
    {
        var c = await SetupAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c,
        [
            AmeliorationChoisie.Competence(c.SurFeuille, c.Skill1, true, 6),
            AmeliorationChoisie.Competence(c.Adverse, c.Skill1, true, 6),
        ]));

        Assert.Empty((await JoueurAsync(c.SurFeuille)).Improvements);
        Assert.Empty((await JoueurAsync(c.Adverse)).Improvements);
    }

    /// <summary>Somme des lignes au-delà de la cagnotte : la 2e ligne échoue, la 1re est annulée.</summary>
    [Fact]
    public async Task ApresMatch_PspInsuffisantsALaDeuxiemeLigne_ToutOuRien()
    {
        var c = await SetupAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => ValiderAsync(c,
        [
            AmeliorationChoisie.Caracteristique(c.SurFeuille, AffectedStat.Armure, 40),
            AmeliorationChoisie.Caracteristique(c.SurFeuille, AffectedStat.Mouvement, 30),
        ]));

        var j = await JoueurAsync(c.SurFeuille);
        Assert.Equal(60, j.PointsStarPlayer);
        Assert.Equal(0, j.ModArmure);
        await using var db = _factory.CreateContext();
        Assert.False((await db.MatchSheets.SingleAsync()).ApresMatchDomicileValide);
    }

    [Fact]
    public async Task Limite_SixAmeliorationsAuPlus()
    {
        var c = await SetupAsync();
        await using var db = _factory.CreateContext();
        var svc = Teams(db);
        (db.TeamPlayers.Find(c.SurFeuille)!).PointsStarPlayer = 100;
        await db.SaveChangesAsync();

        foreach (var s in new[] { AffectedStat.Mouvement, AffectedStat.Mouvement, AffectedStat.Agilite,
                                  AffectedStat.Agilite, AffectedStat.Armure, AffectedStat.Armure })
            await svc.AppliquerAmeliorationAsync(c.SurFeuille, LimitesAmelioration.TypePour(s), statAmelioree: s, pspDepensee: 1);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.SelectionPrimaire, skillId: c.Skill1, pspDepensee: 1));
        Assert.Contains("6", ex.Message);
    }

    [Fact]
    public async Task Limite_PasPlusDeDeuxHaussesSurUneMemeCarac()
    {
        var c = await SetupAsync();
        await using var db = _factory.CreateContext();
        var svc = Teams(db);

        await svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationForceArmure, statAmelioree: AffectedStat.Force, pspDepensee: 1);
        await svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationForceArmure, statAmelioree: AffectedStat.Force, pspDepensee: 1);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationForceArmure, statAmelioree: AffectedStat.Force, pspDepensee: 1));
        Assert.Contains("2 fois", ex.Message);
        // Une AUTRE carac reste permise.
        await svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationForceArmure, statAmelioree: AffectedStat.Armure, pspDepensee: 1);
    }

    /// <summary>M 8 : une hausse mène à 9 (max), la seconde est refusée par le PLAFOND, pas par le compte.</summary>
    [Fact]
    public async Task Limite_PlafondDeLaCarac()
    {
        var c = await SetupAsync(p => { p.Mouvement = 8; p.Agilite = "2+"; });
        await using var db = _factory.CreateContext();
        var svc = Teams(db);

        await svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationCarac, statAmelioree: AffectedStat.Mouvement, pspDepensee: 1);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationCarac, statAmelioree: AffectedStat.Mouvement, pspDepensee: 1));
        Assert.Contains("maximum", ex.Message);

        // AG 2+ → 1+ permis, puis plus rien.
        await svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationCarac, statAmelioree: AffectedStat.Agilite, pspDepensee: 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationCarac, statAmelioree: AffectedStat.Agilite, pspDepensee: 1));
    }

    [Fact]
    public async Task Limite_PasDeCp_PasDAmeliorationDeCp()
    {
        var c = await SetupAsync(p => p.CapacitePasse = "-");
        await using var db = _factory.CreateContext();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Teams(db).AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.AmeliorationCarac,
                statAmelioree: AffectedStat.CapacitePasse, pspDepensee: 14));
        Assert.Contains("CP", ex.Message);
    }

    [Fact]
    public async Task Competence_DejaPossedee_Refusee()
    {
        var c = await SetupAsync();
        await using var db = _factory.CreateContext();
        var svc = Teams(db);

        await svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.SelectionPrimaire, skillId: c.Skill1, pspDepensee: 6);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.AppliquerAmeliorationAsync(c.SurFeuille, ImprovementType.SelectionPrimaire, skillId: c.Skill1, pspDepensee: 6));
        Assert.Contains("déjà", ex.Message);
    }

    /// <summary>Phase de repos : même règle, et tout ou rien (elle n'avait pas de transaction).</summary>
    [Fact]
    public async Task Repos_PlusieursAmeliorations_EtToutOuRien()
    {
        var c = await SetupAsync(statut: LeagueStatus.PhaseDeRepos);

        await using (var db = _factory.CreateContext())
            await Assert.ThrowsAsync<InvalidOperationException>(() => Ligues(db).ValiderApresMatchReposAsync(
                c.LigueId, c.TeamId,
                [
                    AmeliorationChoisie.Competence(c.HorsFeuille, c.Skill1, true, 6),
                    AmeliorationChoisie.Competence(c.HorsFeuille, c.Skill1, true, 6),   // doublon → refus
                ], [], 0, Teams(db)));
        Assert.Empty((await JoueurAsync(c.HorsFeuille)).Improvements);

        await using (var db = _factory.CreateContext())
            await Ligues(db).ValiderApresMatchReposAsync(c.LigueId, c.TeamId,
            [
                AmeliorationChoisie.Competence(c.HorsFeuille, c.Skill1, true, 6),
                AmeliorationChoisie.Caracteristique(c.HorsFeuille, AffectedStat.Agilite, 16),
            ], [], 0, Teams(db));

        var j = await JoueurAsync(c.HorsFeuille);
        Assert.Equal(2, j.Improvements.Count);
        Assert.Equal(1, j.ModAgilite);
        Assert.Equal(38, j.PointsStarPlayer);
    }

    /// <summary>Correction de feuille : TOUTES les améliorations de l'après-match sont annulées, carac comprises.</summary>
    [Fact]
    public async Task Correction_AnnuleToutesLesAmeliorationsDuMatch()
    {
        var c = await SetupAsync();
        await ValiderAsync(c,
        [
            AmeliorationChoisie.Competence(c.HorsFeuille, c.Skill1, true, 6),
            AmeliorationChoisie.Caracteristique(c.HorsFeuille, AffectedStat.Force, 16),
        ]);

        await using (var db = _factory.CreateContext())
        {
            var feuille = await db.MatchSheets.Include(f => f.RecordsJoueurs).SingleAsync();
            var records = feuille.RecordsJoueurs.Select(r => new MatchPlayerRecord
            {
                TeamPlayerId = r.TeamPlayerId, EstCoteDomicile = r.EstCoteDomicile, Touchdowns = r.Touchdowns,
                PspGagnes = r.PspGagnes
            }).ToList();
            // Les gains changent : une correction sans effet sur les équipes ne défait rien.
            var modif = new MatchSheet { TouchdownsDomicile = feuille.TouchdownsDomicile, TouchdownsExterieur = feuille.TouchdownsExterieur,
                                         GainsDomicile = feuille.GainsDomicile + 10000 };
            await Matchs(db).ModifierFeuilleAsync(c.MatchId, modif, records);
        }

        var j = await JoueurAsync(c.HorsFeuille);
        Assert.Empty(j.Improvements);
        Assert.Equal(0, j.ModForce);
        Assert.Equal(60, j.PointsStarPlayer);
    }

    // ── Fonctions pures partagées avec l'écran ────────────────────────────────

    [Fact]
    public void RefusCarac_CompteLesLignesEnAttenteDeLEcran()
    {
        var j = new TeamPlayer
        {
            Nom = "X",
            PlayerPosition = new PlayerPosition { Mouvement = 6, Force = 3, Agilite = "3+", CapacitePasse = "4+", Armure = "9+" }
        };
        Assert.Null(LimitesAmelioration.RefusCarac(j, AffectedStat.Force, enAttente: 1));
        Assert.NotNull(LimitesAmelioration.RefusCarac(j, AffectedStat.Force, enAttente: 2));
        Assert.Null(LimitesAmelioration.RefusNombre(j, enAttente: 5));
        Assert.NotNull(LimitesAmelioration.RefusNombre(j, enAttente: 6));
    }
}
