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
/// « Derniers matchs joués » (accueil + /matchs/joues) : toutes ligues, dès que
/// le score est confirmé par les deux coachs, du plus récent au plus ancien,
/// avec un résumé des actions PAR JOUEUR construit côté service.
/// </summary>
public class MatchsJouesTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static MatchService Matchs(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance, new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private record Ctx(int LigueA, int LigueB, int DivA, int DivB, int Dom, int Ext, int AutreDom, int AutreExt,
        int J1, int J2, int E1, string Coach);

    private async Task<Ctx> SetupAsync()
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("comm");
        db.Users.Add(comm);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (tt, pos) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligueA = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);
        ligueA.Nom = "Ligue A";
        var ligueB = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);
        ligueB.Nom = "Coupe B";
        var divA = new Division { LeagueId = ligueA.Id, Nom = "D", Ordre = 1 };
        var divB = new Division { LeagueId = ligueB.Id, Nom = "D", Ordre = 1 };
        db.Divisions.AddRange(divA, divB);
        await db.SaveChangesAsync();
        var dom = await DataSeeder.SeedTeamAsync(db, ligueA.Id, comm.Id, tt.Id, "Les Rouges");
        var ext = await DataSeeder.SeedTeamAsync(db, ligueA.Id, comm.Id, tt.Id, "Les Bleus");
        var autreDom = await DataSeeder.SeedTeamAsync(db, ligueB.Id, comm.Id, tt.Id, "Les Verts");
        var autreExt = await DataSeeder.SeedTeamAsync(db, ligueB.Id, comm.Id, tt.Id, "Les Noirs");
        var j1 = await DataSeeder.SeedPlayerAsync(db, dom.Id, pos.Id, "Grishnak", 1);
        var j2 = await DataSeeder.SeedPlayerAsync(db, dom.Id, pos.Id, "Ugluk", 2);
        var e1 = await DataSeeder.SeedPlayerAsync(db, ext.Id, pos.Id, "Kalor", 1);
        return new(ligueA.Id, ligueB.Id, divA.Id, divB.Id, dom.Id, ext.Id, autreDom.Id, autreExt.Id, j1.Id, j2.Id, e1.Id, comm.Id);
    }

    private async Task<int> MatchAsync(Ctx c, MatchStatus statut, DateTime? date, bool ligueB = false,
        int tdDom = 1, int tdExt = 0, int ronde = 1)
    {
        await using var db = _factory.CreateContext();
        var m = await DataSeeder.SeedMatchAsync(db, ligueB ? c.AutreDom : c.Dom, ligueB ? c.AutreExt : c.Ext,
            ligueB ? c.DivB : c.DivA);
        m.Statut = statut;
        m.DateJouee = date;
        m.Ronde = ronde;
        db.MatchSheets.Add(new MatchSheet
        {
            MatchId = m.Id, SaisiParId = c.Coach, TouchdownsDomicile = tdDom, TouchdownsExterieur = tdExt
        });
        await db.SaveChangesAsync();
        return m.Id;
    }

    private static DateTime Jour(int j) => new(2026, 11, j, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task SeulsLesScoresConfirmes()
    {
        var c = await SetupAsync();
        await MatchAsync(c, MatchStatus.Programme, null);
        await MatchAsync(c, MatchStatus.FeuilleEnSaisie, Jour(5));
        var apresMatch = await MatchAsync(c, MatchStatus.ValidationCompetences, Jour(3));
        var termine = await MatchAsync(c, MatchStatus.Termine, Jour(2));

        await using var db = _factory.CreateContext();
        var r = await Matchs(db).GetMatchsJouesAsync(take: 10);
        Assert.Equal([apresMatch, termine], r.Select(x => x.MatchId).ToArray());
    }

    [Fact]
    public async Task DuPlusRecentAuPlusAncien_EtPagination()
    {
        var c = await SetupAsync();
        var ids = new List<int>();
        foreach (var j in new[] { 2, 9, 5, 7, 1 })
            ids.Add(await MatchAsync(c, MatchStatus.Termine, Jour(j)));

        await using var db = _factory.CreateContext();
        var page1 = await Matchs(db).GetMatchsJouesAsync(take: 3);
        var page2 = await Matchs(db).GetMatchsJouesAsync(skip: 3, take: 3);
        Assert.Equal([Jour(9), Jour(7), Jour(5)], page1.Select(x => x.Date!.Value).ToArray());
        Assert.Equal([Jour(2), Jour(1)], page2.Select(x => x.Date!.Value).ToArray());
    }

    [Fact]
    public async Task FiltreParLigue_EtListeDesLigues()
    {
        var c = await SetupAsync();
        await MatchAsync(c, MatchStatus.Termine, Jour(2));
        var coupe = await MatchAsync(c, MatchStatus.Termine, Jour(3), ligueB: true);

        await using var db = _factory.CreateContext();
        var r = await Matchs(db).GetMatchsJouesAsync(ligueId: c.LigueB, take: 10);
        Assert.Equal([coupe], r.Select(x => x.MatchId).ToArray());
        Assert.Equal("Coupe B", r[0].Ligue);

        var ligues = await Matchs(db).GetLiguesAvecMatchsJouesAsync();
        Assert.Equal(["Coupe B", "Ligue A"], ligues.Select(l => l.Nom).ToArray());
    }

    /// <summary>Une ligue sans match joué n'est pas proposée dans le filtre.</summary>
    [Fact]
    public async Task ListeDesLigues_SansMatchJoue_Absente()
    {
        var c = await SetupAsync();
        await MatchAsync(c, MatchStatus.FeuilleEnSaisie, Jour(2), ligueB: true);
        await MatchAsync(c, MatchStatus.Termine, Jour(2));
        await using var db = _factory.CreateContext();
        Assert.Equal(["Ligue A"], (await Matchs(db).GetLiguesAvecMatchsJouesAsync()).Select(l => l.Nom).ToArray());
    }

    [Fact]
    public async Task Resume_ParJoueurEtParEquipe_ZerosOmis()
    {
        var c = await SetupAsync();
        var id = await MatchAsync(c, MatchStatus.Termine, Jour(4), tdDom: 2, tdExt: 1, ronde: 3);
        await using (var db = _factory.CreateContext())
        {
            var f = await db.MatchSheets.SingleAsync(x => x.MatchId == id);
            db.MatchPlayerRecords.AddRange(
                new MatchPlayerRecord { MatchSheetId = f.Id, TeamPlayerId = c.J1, EstCoteDomicile = true, Touchdowns = 2, EliminationsInfligees = 1, EstMVP = true },
                new MatchPlayerRecord { MatchSheetId = f.Id, TeamPlayerId = c.J2, EstCoteDomicile = true, Passes = 1 },
                new MatchPlayerRecord { MatchSheetId = f.Id, TeamPlayerId = c.E1, EstCoteDomicile = false, Touchdowns = 1, EstMVP = true });
            db.PlayerInjuries.AddRange(
                new PlayerInjury { TeamPlayerId = c.J2, MatchId = id, Type = InjuryType.Sequelle, StatAffectee = AffectedStat.Armure },
                new PlayerInjury { TeamPlayerId = c.E1, MatchId = id, Type = InjuryType.ManqueSuivant });
            await db.SaveChangesAsync();
        }

        await using var verif = _factory.CreateContext();
        var r = (await Matchs(verif).GetMatchsJouesAsync()).Single();

        Assert.Equal(("Ligue A", 3), (r.Ligue, r.Ronde));
        Assert.Equal(("Les Rouges", 2), (r.Domicile.Equipe, r.Domicile.Score));
        Assert.Equal(("Les Bleus", 1), (r.Exterieur.Equipe, r.Exterieur.Score));

        Assert.Equal([new ActionJoueur("Grishnak", 2)], r.Domicile.Marqueurs);
        Assert.Equal([new ActionJoueur("Grishnak", 1)], r.Domicile.Eliminations);
        Assert.Equal(["Grishnak"], r.Domicile.Jpv);
        Assert.Equal([new BlessureJoueur("Ugluk", BlessureHelpers.Resume(InjuryType.Sequelle, AffectedStat.Armure))],
            r.Domicile.Blessures);

        Assert.Equal([new ActionJoueur("Kalor", 1)], r.Exterieur.Marqueurs);
        Assert.Empty(r.Exterieur.Eliminations);
        Assert.Equal(["Kalor"], r.Exterieur.Jpv);
        Assert.Equal([new BlessureJoueur("Kalor", BlessureHelpers.Resume(InjuryType.ManqueSuivant, null))],
            r.Exterieur.Blessures);
    }

    /// <summary>
    /// Une blessure d'un AUTRE match du même joueur n'apparaît pas : le
    /// rattachement se fait par le match, pas par le joueur.
    /// </summary>
    [Fact]
    public async Task Resume_BlessureDUnAutreMatch_Absente()
    {
        var c = await SetupAsync();
        var ancien = await MatchAsync(c, MatchStatus.Termine, Jour(1));
        var id = await MatchAsync(c, MatchStatus.Termine, Jour(4));
        await using (var db = _factory.CreateContext())
        {
            db.PlayerInjuries.Add(new PlayerInjury { TeamPlayerId = c.J1, MatchId = ancien, Type = InjuryType.Mort });
            await db.SaveChangesAsync();
        }
        await using var verif = _factory.CreateContext();
        var r = (await Matchs(verif).GetMatchsJouesAsync(take: 10)).Single(x => x.MatchId == id);
        Assert.Empty(r.Domicile.Blessures);
    }
}
