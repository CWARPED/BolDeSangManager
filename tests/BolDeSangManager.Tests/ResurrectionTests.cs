using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Mode résurrection : l'équipe reste la même du premier au dernier match. Une
/// feuille compte pour le classement mais n'écrit RIEN sur l'équipe. Chaque test
/// compare une « empreinte » complète de l'équipe avant/après, et le même
/// scénario en ligue normale sert de contre-épreuve (sinon une empreinte
/// toujours identique passerait pour un succès).
/// </summary>
public class ResurrectionTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private sealed record Ctx(int LigueId, int MatchId, int DomId, int ExtId,
        int JMarqueur, int JHaineux, int JRpm, int JExt);

    private string _coachDom = "", _coachExt = "", _commissaire = "";

    private async Task<Ctx> SetupAsync(bool resurrection, int fansDom = 0)
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("rcomm");
        var c1 = DataSeeder.CreateUser("rc1");
        var c2 = DataSeeder.CreateUser("rc2");
        db.Users.AddRange(comm, c1, c2);
        await db.SaveChangesAsync();
        (_coachDom, _coachExt, _commissaire) = (c1.Id, c2.Id, comm.Id);

        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (teamType, position) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);
        ligue.ModeResurrection = resurrection;
        var div = new Division { LeagueId = ligue.Id, Nom = "Division Unique", Ordre = 1 };
        db.Divisions.Add(div);
        await db.SaveChangesAsync();

        var dom = await DataSeeder.SeedTeamAsync(db, ligue.Id, c1.Id, teamType.Id, "Dom");
        var ext = await DataSeeder.SeedTeamAsync(db, ligue.Id, c2.Id, teamType.Id, "Ext");
        dom.DivisionId = div.Id;
        ext.DivisionId = div.Id;
        // Piège du plancher : une équipe à 0 fan sans ligne de staff. Appliquer
        // (ou annuler) une variation de 0 la ferait passer à 1.
        dom.FansDevoues = fansDom;
        await db.SaveChangesAsync();

        var marqueur = await DataSeeder.SeedPlayerAsync(db, dom.Id, position.Id, "Marqueur", 1);
        var haineux  = await DataSeeder.SeedPlayerAsync(db, dom.Id, position.Id, "Haineux", 2);
        var rpm      = await DataSeeder.SeedPlayerAsync(db, dom.Id, position.Id, "Rpm", 3);
        var jExt     = await DataSeeder.SeedPlayerAsync(db, ext.Id, position.Id, "Adverse", 1);
        haineux.Haines = "Orque";          // Haine possédée AVANT la ligue
        rpm.ManqueSuivantMatch = true;     // ex. équipe importée avec un RPM
        await db.SaveChangesAsync();

        var match = await DataSeeder.SeedMatchAsync(db, dom.Id, ext.Id, div.Id);
        return new Ctx(ligue.Id, match.Id, dom.Id, ext.Id, marqueur.Id, haineux.Id, rpm.Id, jExt.Id);
    }

    private static MatchService Match(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance,
            new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private static LeagueService Ligue(ApplicationDbContext db) =>
        new(db, NullLogger<LeagueService>.Instance, new AutorisationFactice(admin: true),
            new StaffService(db, NullLogger<StaffService>.Instance));

    private static MatchSheet Feuille() => new()
    {
        TouchdownsDomicile = 2, TouchdownsExterieur = 1,
        EliminationsDomicile = 1, EliminationsExterieur = 0,
        GainsDomicile = 60_000, GainsExterieur = 40_000,
        VariationFansDomicile = 1, VariationFansExterieur = -1
    };

    /// <summary>
    /// Feuille « qui ferait tout bouger » en ligue normale : TD + JPV (PSP),
    /// séquelle + Haine nouvelle (Nain) ET Haine déjà possédée (Orque), mort
    /// côté adverse.
    /// </summary>
    private static List<MatchPlayerRecord> Lignes(Ctx c, string haine = "Nain") =>
    [
        new() { TeamPlayerId = c.JMarqueur, EstCoteDomicile = true, Touchdowns = 2, EstMVP = true,
                EliminationsInfligees = 1 },
        new() { TeamPlayerId = c.JHaineux, EstCoteDomicile = true, Blessure = InjuryType.Sequelle,
                StatAffectee = AffectedStat.Force, HaineCible = haine },
        new() { TeamPlayerId = c.JExt, EstCoteDomicile = false, Touchdowns = 1, Blessure = InjuryType.Mort },
    ];

    /// <summary>
    /// Tout ce qui constitue une équipe et que l'après-match ou la feuille
    /// pourrait toucher, sérialisé en une chaîne comparable.
    /// </summary>
    private async Task<string> EmpreinteAsync(int teamId)
    {
        await using var db = _factory.CreateContext();
        var t = await db.Teams.AsNoTracking().FirstAsync(x => x.Id == teamId);
        var staff = await db.TeamStaffs.AsNoTracking().Where(s => s.TeamId == teamId)
            .OrderBy(s => s.LeagueStaffTypeId).Select(s => s.LeagueStaffTypeId + ":" + s.Quantite).ToListAsync();
        var joueurs = (await db.TeamPlayers.AsNoTracking().Where(j => j.TeamId == teamId).OrderBy(j => j.Id)
            .Select(j => new { j.Id, j.Nom, j.PointsStarPlayer, j.ManqueSuivantMatch, j.Haines,
                j.EstMort, j.EstRetraite, j.ModMouvement, j.ModForce, j.ModAgilite, j.ModCapacitePasse,
                j.ModArmure, B = j.Blessures.Count, I = j.Improvements.Count, C = j.Competences.Count })
            .ToListAsync()).Select(j => j.ToString()!).ToList();
        return string.Join(" / ", [$"treso={t.Tresorerie}", $"fans={t.FansDevoues}", $"rr={t.NombreRelances}",
            .. staff, .. joueurs]);
    }

    private async Task SaisirEtConfirmerAsync(Ctx c, string haine = "Nain")
    {
        await using (var db = _factory.CreateContext())
            await Match(db).SaisirFeuilleMatchAsync(c.MatchId, Feuille(), Lignes(c, haine), _coachDom);
        await using (var db = _factory.CreateContext())
            await Match(db).ConfirmerFeuilleCoachAsync(c.MatchId, _coachExt);
    }

    // ─── Saisie + confirmation ────────────────────────────────────────────────

    [Fact]
    public async Task Resurrection_LaFeuilleNeModifieAucuneEquipe()
    {
        var c = await SetupAsync(resurrection: true);
        var avantDom = await EmpreinteAsync(c.DomId);
        var avantExt = await EmpreinteAsync(c.ExtId);

        await SaisirEtConfirmerAsync(c);

        Assert.Equal(avantDom, await EmpreinteAsync(c.DomId));
        Assert.Equal(avantExt, await EmpreinteAsync(c.ExtId));
    }

    /// <summary>Contre-épreuve : le même scénario en ligue normale fait bien bouger les équipes.</summary>
    [Fact]
    public async Task LigueNormale_LaMemeFeuilleModifieLesEquipes()
    {
        var c = await SetupAsync(resurrection: false);
        var avantDom = await EmpreinteAsync(c.DomId);
        var avantExt = await EmpreinteAsync(c.ExtId);

        await SaisirEtConfirmerAsync(c);

        Assert.NotEqual(avantDom, await EmpreinteAsync(c.DomId));
        Assert.NotEqual(avantExt, await EmpreinteAsync(c.ExtId));

        await using var db = _factory.CreateContext();
        Assert.Equal(MatchStatus.ValidationCompetences, (await db.Matches.FindAsync(c.MatchId))!.Statut);
        Assert.True((await db.TeamPlayers.FindAsync(c.JMarqueur))!.PointsStarPlayer > 0);
        Assert.True((await db.TeamPlayers.FindAsync(c.JExt))!.EstMort);
        Assert.Contains("Nain", (await db.TeamPlayers.FindAsync(c.JHaineux))!.Haines);
    }

    [Fact]
    public async Task Resurrection_LeClassementEstMisAJour_EtLaFeuilleGardeActionsJpvEtBlessures()
    {
        var c = await SetupAsync(resurrection: true);
        await SaisirEtConfirmerAsync(c);

        await using var db = _factory.CreateContext();
        var dom = await db.Teams.FindAsync(c.DomId);
        var ext = await db.Teams.FindAsync(c.ExtId);
        Assert.Equal(1, dom!.NombreVictoires);
        Assert.Equal(1, ext!.NombreDefaites);
        Assert.Equal(3, dom.PointsLigue);
        Assert.Equal(2, dom.TouchdownsMarques);
        Assert.Equal(1, dom.EliminationsInfligees);

        var feuille = await db.MatchSheets.Include(f => f.RecordsJoueurs).FirstAsync(f => f.MatchId == c.MatchId);
        Assert.Equal(0, feuille.GainsDomicile);
        Assert.Equal(0, feuille.GainsExterieur);
        Assert.Equal(0, feuille.VariationFansDomicile);
        Assert.All(feuille.RecordsJoueurs, r => Assert.Equal(0, r.PspGagnes));
        Assert.All(feuille.RecordsJoueurs, r => Assert.Null(r.HaineCible));
        var marqueur = feuille.RecordsJoueurs.Single(r => r.TeamPlayerId == c.JMarqueur);
        Assert.Equal(2, marqueur.Touchdowns);
        Assert.True(marqueur.EstMVP);
        Assert.Equal(InjuryType.Mort, feuille.RecordsJoueurs.Single(r => r.TeamPlayerId == c.JExt).Blessure);
        Assert.Equal(0, await db.PlayerInjuries.CountAsync());
    }

    [Fact]
    public async Task Resurrection_LaConfirmationTermineLeMatch_SansApresMatch()
    {
        var c = await SetupAsync(resurrection: true);
        await SaisirEtConfirmerAsync(c);

        await using var db = _factory.CreateContext();
        Assert.Equal(MatchStatus.Termine, (await db.Matches.FindAsync(c.MatchId))!.Statut);
    }

    [Fact]
    public async Task Resurrection_ConfirmationParCommissaire_TermineAussi()
    {
        var c = await SetupAsync(resurrection: true);
        await using (var db = _factory.CreateContext())
            await Match(db).SaisirFeuilleMatchAsync(c.MatchId, Feuille(), Lignes(c), _coachDom);
        await using (var db = _factory.CreateContext())
            await Match(db).ConfirmerFeuilleCoachAsync(c.MatchId, _commissaire, estCommissaire: true);

        await using var verif = _factory.CreateContext();
        Assert.Equal(MatchStatus.Termine, (await verif.Matches.FindAsync(c.MatchId))!.Statut);
    }

    // ─── Correction commissaire ───────────────────────────────────────────────

    /// <summary>
    /// La Haine que le joueur possédait AVANT (Orque) est notée sur la feuille,
    /// puis la feuille est corrigée : la correction ne doit pas la lui retirer.
    /// </summary>
    [Fact]
    public async Task Resurrection_Correction_NeTouchePasLEquipe_NiUneHaineDejaPossedee()
    {
        var c = await SetupAsync(resurrection: true);
        var avantDom = await EmpreinteAsync(c.DomId);
        var avantExt = await EmpreinteAsync(c.ExtId);
        await SaisirEtConfirmerAsync(c, haine: "Orque");

        var corrigee = new MatchSheet
        {
            TouchdownsDomicile = 1, TouchdownsExterieur = 1, GainsDomicile = 90_000,
            VariationFansDomicile = 2, NotesCommissaire = "correction"
        };
        await using (var db = _factory.CreateContext())
            await Match(db).ModifierFeuilleAsync(c.MatchId, corrigee, Lignes(c, "Orque"), _commissaire);

        Assert.Equal(avantDom, await EmpreinteAsync(c.DomId));
        Assert.Equal(avantExt, await EmpreinteAsync(c.ExtId));

        await using var verif = _factory.CreateContext();
        Assert.Equal("Orque", (await verif.TeamPlayers.FindAsync(c.JHaineux))!.Haines);
        Assert.Equal(MatchStatus.Termine, (await verif.Matches.FindAsync(c.MatchId))!.Statut);
        var dom = await verif.Teams.FindAsync(c.DomId);
        Assert.Equal(1, dom!.NombreNuls);
        Assert.Equal(0, dom.NombreVictoires);
        Assert.Equal(1, dom.PointsLigue);
    }

    // ─── Phase de repos et réglage de ligue ───────────────────────────────────

    [Fact]
    public async Task Resurrection_PhaseDeReposRefusee()
    {
        var c = await SetupAsync(resurrection: true);
        await using var db = _factory.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ligue(db).LancerPhaseDeReposAsync(c.LigueId));
        Assert.Equal(LeagueStatus.EnCours, (await db.Leagues.FindAsync(c.LigueId))!.Statut);
    }

    [Fact]
    public async Task LigueNormale_PhaseDeReposToujoursPossible()
    {
        var c = await SetupAsync(resurrection: false);
        await using (var db = _factory.CreateContext())
            await Ligue(db).LancerPhaseDeReposAsync(c.LigueId);
        await using var verif = _factory.CreateContext();
        Assert.Equal(LeagueStatus.PhaseDeRepos, (await verif.Leagues.FindAsync(c.LigueId))!.Statut);
    }

    [Fact]
    public async Task ModeResurrection_ReglableAvantLancement_FigeEnsuite()
    {
        var c = await SetupAsync(resurrection: false);
        await using (var db = _factory.CreateContext())
        {
            var l = await db.Leagues.FindAsync(c.LigueId);
            l!.Statut = LeagueStatus.Inscription;
            await db.SaveChangesAsync();
        }

        League Copie(ApplicationDbContext db, bool mode)
        {
            var l = db.Leagues.AsNoTracking().First(x => x.Id == c.LigueId);
            l.ModeResurrection = mode;
            return l;
        }

        await using (var db = _factory.CreateContext())
            await Ligue(db).ModifierLigueAsync(c.LigueId, Copie(db, true), _commissaire);
        await using (var db = _factory.CreateContext())
            Assert.True((await db.Leagues.FindAsync(c.LigueId))!.ModeResurrection);

        await using (var db = _factory.CreateContext())
        {
            (await db.Leagues.FindAsync(c.LigueId))!.Statut = LeagueStatus.EnCours;
            await db.SaveChangesAsync();
        }
        await using (var db = _factory.CreateContext())
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => Ligue(db).ModifierLigueAsync(c.LigueId, Copie(db, false), _commissaire));
        await using (var db = _factory.CreateContext())
            Assert.True((await db.Leagues.FindAsync(c.LigueId))!.ModeResurrection);
    }
    // ─── Passage d'une ligue LANCÉE en résurrection (et retour) ───────────────

    private async Task BasculerAsync(Ctx c, bool actif)
    {
        await using var db = _factory.CreateContext();
        await Ligue(db).DefinirModeResurrectionAsync(c.LigueId, actif, _commissaire);
    }

    private async Task<int> NouveauMatchAsync(Ctx c)
    {
        await using var db = _factory.CreateContext();
        var div = await db.Divisions.FirstAsync(d => d.LeagueId == c.LigueId);
        return (await DataSeeder.SeedMatchAsync(db, c.DomId, c.ExtId, div.Id)).Id;
    }

    private async Task CorrigerAsync(int matchId, Ctx c, string haine = "Nain")
    {
        await using var db = _factory.CreateContext();
        await Match(db).ModifierFeuilleAsync(matchId, Feuille(), Lignes(c, haine), _commissaire);
    }

    /// <summary>
    /// Match joué en mode normal, ligue passée ensuite en résurrection, puis
    /// correction de ce match : il se corrige comme un match normal. Sans la
    /// règle mémorisée sur la feuille, la correction retirerait PSP, blessures
    /// et Haine sans les remettre.
    /// </summary>
    [Fact]
    public async Task Passage_CorrigerUnMatchJoueAvant_LeCorrigeCommeUnMatchNormal()
    {
        // 1 fan et non 0 : en ligue normale, corriger un match d'une équipe à 0
        // fan lui en ajoute un (plancher à 1 de l'annulation, défaut antérieur
        // et indépendant du mode résurrection).
        var c = await SetupAsync(resurrection: false, fansDom: 1);
        await SaisirEtConfirmerAsync(c);
        var apresMatchNormal = await EmpreinteAsync(c.DomId);
        var apresMatchNormalExt = await EmpreinteAsync(c.ExtId);

        await BasculerAsync(c, true);
        await CorrigerAsync(c.MatchId, c);   // même feuille : rien ne doit bouger

        Assert.Equal(apresMatchNormal, await EmpreinteAsync(c.DomId));
        Assert.Equal(apresMatchNormalExt, await EmpreinteAsync(c.ExtId));
        await using var db = _factory.CreateContext();
        Assert.Equal(MatchStatus.ValidationCompetences, (await db.Matches.FindAsync(c.MatchId))!.Statut);
        Assert.False((await db.MatchSheets.FirstAsync(f => f.MatchId == c.MatchId)).SansEffetEquipe);
        Assert.True((await db.TeamPlayers.FindAsync(c.JMarqueur))!.PointsStarPlayer > 0);
    }

    /// <summary>Décision 1a : un match saisi avant le passage garde son après-match.</summary>
    [Fact]
    public async Task Passage_MatchSaisiAvant_ConfirmeApres_GardeSonApresMatch()
    {
        var c = await SetupAsync(resurrection: false);
        await using (var db = _factory.CreateContext())
            await Match(db).SaisirFeuilleMatchAsync(c.MatchId, Feuille(), Lignes(c), _coachDom);

        await BasculerAsync(c, true);
        await using (var db = _factory.CreateContext())
            await Match(db).ConfirmerFeuilleCoachAsync(c.MatchId, _coachExt);

        await using var verif = _factory.CreateContext();
        Assert.Equal(MatchStatus.ValidationCompetences, (await verif.Matches.FindAsync(c.MatchId))!.Statut);
    }

    [Fact]
    public async Task Passage_LesMatchsSaisisEnsuite_NeModifientPlusLesEquipes()
    {
        var c = await SetupAsync(resurrection: false);
        await SaisirEtConfirmerAsync(c);           // match normal : l'équipe évolue
        await BasculerAsync(c, true);
        var avantDom = await EmpreinteAsync(c.DomId);
        var avantExt = await EmpreinteAsync(c.ExtId);

        var m2 = await NouveauMatchAsync(c);
        await using (var db = _factory.CreateContext())
            await Match(db).SaisirFeuilleMatchAsync(m2, Feuille(), Lignes(c), _coachDom);
        await using (var db = _factory.CreateContext())
            await Match(db).ConfirmerFeuilleCoachAsync(m2, _coachExt);

        Assert.Equal(avantDom, await EmpreinteAsync(c.DomId));
        Assert.Equal(avantExt, await EmpreinteAsync(c.ExtId));
        await using var verif = _factory.CreateContext();
        Assert.Equal(MatchStatus.Termine, (await verif.Matches.FindAsync(m2))!.Statut);
        Assert.True((await verif.MatchSheets.FirstAsync(f => f.MatchId == m2)).SansEffetEquipe);
    }

    /// <summary>Sens inverse (2a) : un match joué en résurrection reste sans effet, même corrigé après la sortie du mode.</summary>
    [Fact]
    public async Task Sortie_CorrigerUnMatchJoueEnResurrection_ResteSansEffet()
    {
        var c = await SetupAsync(resurrection: true);
        var avantDom = await EmpreinteAsync(c.DomId);
        var avantExt = await EmpreinteAsync(c.ExtId);
        await SaisirEtConfirmerAsync(c, haine: "Orque");

        await BasculerAsync(c, false);
        await CorrigerAsync(c.MatchId, c, "Orque");

        Assert.Equal(avantDom, await EmpreinteAsync(c.DomId));
        Assert.Equal(avantExt, await EmpreinteAsync(c.ExtId));
        await using var db = _factory.CreateContext();
        Assert.Equal(MatchStatus.Termine, (await db.Matches.FindAsync(c.MatchId))!.Statut);
    }

    [Fact]
    public async Task Sortie_LesMatchsSaisisEnsuite_FontDeNouveauEvoluerLesEquipes()
    {
        var c = await SetupAsync(resurrection: true);
        await BasculerAsync(c, false);
        var avant = await EmpreinteAsync(c.DomId);
        await SaisirEtConfirmerAsync(c);
        Assert.NotEqual(avant, await EmpreinteAsync(c.DomId));
        await using var db = _factory.CreateContext();
        Assert.Equal(MatchStatus.ValidationCompetences, (await db.Matches.FindAsync(c.MatchId))!.Statut);
    }

    [Fact]
    public async Task Bascule_RefuseeAUnNonCommissaire_EtSurLigueTerminee()
    {
        var c = await SetupAsync(resurrection: false);
        await using (var db = _factory.CreateContext())
        {
            var svc = new LeagueService(db, NullLogger<LeagueService>.Instance, new AutorisationFactice(),
                new StaffService(db, NullLogger<StaffService>.Instance));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => svc.DefinirModeResurrectionAsync(c.LigueId, true, _coachDom));
        }
        await using (var db = _factory.CreateContext())
        {
            (await db.Leagues.FindAsync(c.LigueId))!.Statut = LeagueStatus.Termine;
            await db.SaveChangesAsync();
        }
        await using (var db = _factory.CreateContext())
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => Ligue(db).DefinirModeResurrectionAsync(c.LigueId, true, _commissaire));
        await using (var db = _factory.CreateContext())
            Assert.False((await db.Leagues.FindAsync(c.LigueId))!.ModeResurrection);
    }
}
