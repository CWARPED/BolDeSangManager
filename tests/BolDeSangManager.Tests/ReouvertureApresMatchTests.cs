using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Un commissaire fait refaire son après-match à UN coach sans corriger la
/// feuille (<see cref="MatchService.RouvrirApresMatchAsync"/>) : améliorations,
/// embauches et renvois de ce coach pour ce match sont défaits, rien d'autre.
/// La correction de feuille défait les mêmes choix, par la même fonction.
/// </summary>
public class ReouvertureApresMatchTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private const string CommissaireId = "commissaire-test";
    private static readonly AutorisationFactice Commissaire = new(commissaireDeLigue: true);
    private static readonly AutorisationFactice SimpleCoach = new();

    private static TeamService Teams(ApplicationDbContext db) => new(db, NullLogger<TeamService>.Instance);

    private static MatchService Matchs(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance,
            new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private record Ctx(int DomId, int ExtId, int PositionId, int MatchId, List<int> JoueursDom, int JoueurExt);

    /// <summary>
    /// Match en après-match, 13 joueurs à domicile (le n°1 a 20 PSP et une ligne
    /// de feuille), 500 000 po de trésorerie de chaque côté.
    /// </summary>
    private async Task<Ctx> SetupAsync()
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("comm");
        comm.Id = CommissaireId;
        var c1 = DataSeeder.CreateUser("c1");
        var c2 = DataSeeder.CreateUser("c2");
        db.Users.AddRange(comm, c1, c2);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (tt, pos) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);
        var div = new Division { LeagueId = ligue.Id, Nom = "D1", Ordre = 1 };
        db.Divisions.Add(div);
        await db.SaveChangesAsync();

        var dom = await DataSeeder.SeedTeamAsync(db, ligue.Id, c1.Id, tt.Id, "Les Rouges");
        var ext = await DataSeeder.SeedTeamAsync(db, ligue.Id, c2.Id, tt.Id, "Les Bleus");
        dom.Tresorerie = 500_000;
        ext.Tresorerie = 500_000;
        var joueurs = new List<int>();
        for (var i = 1; i <= 13; i++)
            joueurs.Add((await DataSeeder.SeedPlayerAsync(db, dom.Id, pos.Id, $"J{i}", i)).Id);
        (await db.TeamPlayers.FindAsync(joueurs[0]))!.PointsStarPlayer = 20;
        var jExt = await DataSeeder.SeedPlayerAsync(db, ext.Id, pos.Id, "Adverse", 1);
        jExt.PointsStarPlayer = 20;

        var match = await DataSeeder.SeedMatchAsync(db, dom.Id, ext.Id, div.Id);
        match.Statut = MatchStatus.ValidationCompetences;
        var feuille = new MatchSheet { MatchId = match.Id, SaisiParId = c2.Id, TouchdownsDomicile = 2, TouchdownsExterieur = 1 };
        db.MatchSheets.Add(feuille);
        await db.SaveChangesAsync();
        db.MatchPlayerRecords.Add(new MatchPlayerRecord
            { MatchSheetId = feuille.Id, TeamPlayerId = joueurs[0], EstCoteDomicile = true, Touchdowns = 2, PspGagnes = 6 });
        await db.SaveChangesAsync();
        return new(dom.Id, ext.Id, pos.Id, match.Id, joueurs, jExt.Id);
    }

    /// <summary>Après-match domicile : +1 F au n°1 (6 PSP), une recrue à 50 000 po, renvoi du n°13.</summary>
    private async Task ValiderDomicileAsync(Ctx c)
    {
        await using var db = _factory.CreateContext();
        await Matchs(db).ValiderApresMatchCoachAsync(c.MatchId, c.DomId,
            [AmeliorationChoisie.Caracteristique(c.JoueursDom[0], AffectedStat.Force, 6)],
            [(c.PositionId, "Recrue", 50)], 0, Teams(db), [c.JoueursDom[12]]);
    }

    /// <summary>Après-match extérieur : +1 F à son joueur (6 PSP).</summary>
    private async Task ValiderExterieurAsync(Ctx c)
    {
        await using var db = _factory.CreateContext();
        await Matchs(db).ValiderApresMatchCoachAsync(c.MatchId, c.ExtId,
            [AmeliorationChoisie.Caracteristique(c.JoueurExt, AffectedStat.Force, 6)], [], 0, Teams(db));
    }

    private async Task<MatchService.ApresMatchDefait> RouvrirAsync(Ctx c, int teamId)
    {
        await using var db = _factory.CreateContext();
        return await Matchs(db).RouvrirApresMatchAsync(c.MatchId, teamId, CommissaireId, Commissaire);
    }

    [Fact]
    public async Task Rouvrir_DefaitAmeliorationRecrueEtRenvoi_DuSeulCoachVise()
    {
        var c = await SetupAsync();
        await ValiderDomicileAsync(c);
        await ValiderExterieurAsync(c);
        await using (var db = _factory.CreateContext())
        {
            // État de départ : tout est bien appliqué, match terminé.
            Assert.Equal(MatchStatus.Termine, (await db.Matches.SingleAsync()).Statut);
            Assert.Equal(450_000, (await db.Teams.FindAsync(c.DomId))!.Tresorerie);
            Assert.True((await db.TeamPlayers.FindAsync(c.JoueursDom[12]))!.EstRetraite);
            Assert.Equal(14, await db.TeamPlayers.CountAsync(j => j.TeamId == c.DomId));
        }

        var defait = await RouvrirAsync(c, c.DomId);

        Assert.Empty(defait.Conserves);
        Assert.Equal(3, defait.Choix.Count);
        await using (var db = _factory.CreateContext())
        {
            // Le match repasse en après-match, pour le seul coach visé.
            var match = await db.Matches.Include(m => m.Feuille).SingleAsync();
            Assert.Equal(MatchStatus.ValidationCompetences, match.Statut);
            var f = match.Feuille!;
            Assert.False(f.ApresMatchDomicileValide);
            Assert.True(f.ApresMatchExterieurValide);
            Assert.NotNull(f.ApresMatchRouvertDomicileLe);
            Assert.Null(f.ApresMatchRouvertExterieurLe);
            Assert.Null(f.CorrigeeLe);                      // ce n'est pas une correction de feuille

            // Amélioration : défaite, PSP rendus.
            var j1 = (await db.TeamPlayers.FindAsync(c.JoueursDom[0]))!;
            Assert.Equal(0, j1.ModForce);
            Assert.Equal(20, j1.PointsStarPlayer);
            // Recrue : supprimée, or rendu.
            Assert.Equal(13, await db.TeamPlayers.CountAsync(j => j.TeamId == c.DomId));
            Assert.False(await db.TeamPlayers.AnyAsync(j => j.Nom == "Recrue"));
            Assert.Equal(500_000, (await db.Teams.FindAsync(c.DomId))!.Tresorerie);
            // Renvoi : annulé.
            var j13 = (await db.TeamPlayers.FindAsync(c.JoueursDom[12]))!;
            Assert.False(j13.EstRetraite);
            Assert.Null(j13.RenvoyeLe);
            Assert.Null(j13.RenvoyeApresMatchId);

            // Rappel au coach : les trois choix.
            Assert.Contains("+1 F", f.ChoixAnnulesDomicile);
            Assert.Contains("Recrue : #50 Recrue (Lineman)", f.ChoixAnnulesDomicile);
            Assert.Contains("rendus", f.ChoixAnnulesDomicile);
            Assert.Contains("Renvoi : #13 J13 (Lineman)", f.ChoixAnnulesDomicile);

            // L'adversaire et la feuille : intacts.
            var jExt = (await db.TeamPlayers.FindAsync(c.JoueurExt))!;
            Assert.Equal(1, jExt.ModForce);
            Assert.Equal(14, jExt.PointsStarPlayer);
            Assert.Null(f.ChoixAnnulesExterieur);
            Assert.Equal(1, await db.PlayerImprovements.CountAsync());
            Assert.Equal(1, await db.MatchPlayerRecords.CountAsync());
        }
    }

    [Fact]
    public async Task Rouvrir_PuisRevalider_RefermeLeMatch_EtEffaceLeRappel()
    {
        var c = await SetupAsync();
        await ValiderDomicileAsync(c);
        await ValiderExterieurAsync(c);
        await RouvrirAsync(c, c.DomId);

        await ValiderDomicileAsync(c);                       // le coach refait les mêmes choix

        await using var db = _factory.CreateContext();
        var match = await db.Matches.Include(m => m.Feuille).SingleAsync();
        Assert.Equal(MatchStatus.Termine, match.Statut);
        Assert.Null(match.Feuille!.ApresMatchRouvertDomicileLe);
        Assert.Null(match.Feuille.ChoixAnnulesDomicile);
        Assert.Equal(450_000, (await db.Teams.FindAsync(c.DomId))!.Tresorerie);     // payé une seule fois
        Assert.Equal(14, (await db.TeamPlayers.FindAsync(c.JoueursDom[0]))!.PointsStarPlayer);
        Assert.Equal(1, (await db.TeamPlayers.FindAsync(c.JoueursDom[0]))!.ModForce);
        Assert.Equal(14, await db.TeamPlayers.CountAsync(j => j.TeamId == c.DomId));
    }

    /// <summary>Une recrue déjà alignée sur un match suivant fait partie de l'historique : elle reste, sans remboursement.</summary>
    [Fact]
    public async Task Rouvrir_RecrueDejaAlignee_EstConservee_SansRemboursement()
    {
        var c = await SetupAsync();
        await ValiderDomicileAsync(c);
        await using (var db = _factory.CreateContext())
        {
            var recrue = await db.TeamPlayers.SingleAsync(j => j.Nom == "Recrue");
            var suivant = await DataSeeder.SeedMatchAsync(db, c.DomId, c.ExtId);
            var feuille2 = new MatchSheet { MatchId = suivant.Id, SaisiParId = CommissaireId };
            db.MatchSheets.Add(feuille2);
            await db.SaveChangesAsync();
            db.MatchPlayerRecords.Add(new MatchPlayerRecord { MatchSheetId = feuille2.Id, TeamPlayerId = recrue.Id, EstCoteDomicile = true });
            await db.SaveChangesAsync();
        }

        var defait = await RouvrirAsync(c, c.DomId);

        Assert.Single(defait.Conserves);
        Assert.Contains("Recrue", defait.Conserves[0]);
        Assert.DoesNotContain(defait.Choix, l => l.StartsWith("Recrue"));
        await using var verif = _factory.CreateContext();
        Assert.True(await verif.TeamPlayers.AnyAsync(j => j.Nom == "Recrue"));
        Assert.Equal(450_000, (await verif.Teams.FindAsync(c.DomId))!.Tresorerie);
    }

    /// <summary>Renvoyé alors qu'il était en retraite temporaire : la réouverture le rend à sa retraite, pas au terrain.</summary>
    [Fact]
    public async Task Rouvrir_RenvoiDUnRetraiteTemporaire_LeLaisseEnRetraite()
    {
        var c = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            (await db.TeamPlayers.FindAsync(c.JoueursDom[12]))!.EstRetraite = true;
            db.PlayerInjuries.Add(new PlayerInjury
                { TeamPlayerId = c.JoueursDom[12], MatchId = c.MatchId, Type = InjuryType.RetraiteTemporaire });
            await db.SaveChangesAsync();
        }
        await ValiderDomicileAsync(c);

        await RouvrirAsync(c, c.DomId);

        await using var verif = _factory.CreateContext();
        var j = (await verif.TeamPlayers.FindAsync(c.JoueursDom[12]))!;
        Assert.Null(j.RenvoyeLe);
        Assert.True(j.EstRetraite);
    }

    [Fact]
    public async Task Rouvrir_ParUnNonCommissaire_EstRefuse_RienNeChange()
    {
        var c = await SetupAsync();
        await ValiderDomicileAsync(c);

        await using (var db = _factory.CreateContext())
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Matchs(db).RouvrirApresMatchAsync(c.MatchId, c.DomId, "c1", SimpleCoach));

        await using var verif = _factory.CreateContext();
        Assert.True((await verif.MatchSheets.SingleAsync()).ApresMatchDomicileValide);
        Assert.Equal(450_000, (await verif.Teams.FindAsync(c.DomId))!.Tresorerie);
    }

    [Fact]
    public async Task Rouvrir_UnApresMatchNonValide_EstRefuse()
    {
        var c = await SetupAsync();
        await ValiderDomicileAsync(c);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RouvrirAsync(c, c.ExtId));
        Assert.Contains("pas encore validé", ex.Message);
    }

    [Fact]
    public async Task Rouvrir_EnModeResurrection_EstRefuse()
    {
        var c = await SetupAsync();
        await ValiderDomicileAsync(c);
        await using (var db = _factory.CreateContext())
        {
            (await db.MatchSheets.SingleAsync()).SansEffetEquipe = true;
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => RouvrirAsync(c, c.DomId));
    }

    /// <summary>
    /// La correction de feuille défait AUSSI recrues et renvois des deux coachs
    /// (avant, seules les améliorations l'étaient : la recrue restait payée et
    /// le coach pouvait la reprendre une seconde fois).
    /// </summary>
    [Fact]
    public async Task CorrectionDeFeuille_DefaitAussiRecruesEtRenvois()
    {
        var c = await SetupAsync();
        await ValiderDomicileAsync(c);
        await ValiderExterieurAsync(c);

        await using (var db = _factory.CreateContext())
        {
            var f = await db.MatchSheets.AsNoTracking().Include(x => x.RecordsJoueurs).SingleAsync();
            var lignes = f.RecordsJoueurs.ToList();
            foreach (var l in lignes) { l.Id = 0; l.MatchSheetId = 0; l.MatchSheet = null!; }
            var corrigee = new MatchSheet
            {
                TouchdownsDomicile = 3, TouchdownsExterieur = f.TouchdownsExterieur,   // le score change
                GainsDomicile = f.GainsDomicile, GainsExterieur = f.GainsExterieur
            };
            Assert.False(await Matchs(db).ModifierFeuilleAsync(c.MatchId, corrigee, lignes, CommissaireId));
        }

        await using var verif = _factory.CreateContext();
        var feuille = await verif.MatchSheets.SingleAsync();
        Assert.False(feuille.ApresMatchDomicileValide);
        Assert.False(feuille.ApresMatchExterieurValide);
        Assert.False(await verif.TeamPlayers.AnyAsync(j => j.Nom == "Recrue"));
        Assert.Equal(500_000, (await verif.Teams.FindAsync(c.DomId))!.Tresorerie);
        var j13 = (await verif.TeamPlayers.FindAsync(c.JoueursDom[12]))!;
        Assert.False(j13.EstRetraite);
        Assert.Null(j13.RenvoyeLe);
        Assert.Contains("Recrue : #50 Recrue (Lineman)", feuille.ChoixAnnulesDomicile);
        Assert.Contains("Renvoi : #13 J13 (Lineman)", feuille.ChoixAnnulesDomicile);
        Assert.Contains("+1 F", feuille.ChoixAnnulesExterieur);
        Assert.Empty(await verif.PlayerImprovements.ToListAsync());
    }

    private async Task<(int staff, int miroir, int tresorerie)> RelancesAsync(int teamId)
    {
        await using var db = _factory.CreateContext();
        var t = (await Teams(db).GetEquipeAsync(teamId))!;
        return (StaffService.QuantiteRelances(t), t.NombreRelances, t.Tresorerie);
    }

    /// <summary>Deux relances achetées à l'après-match (100 000 po pièce en cours de saison).</summary>
    private async Task ValiderDomicileAvecRelancesAsync(Ctx c)
    {
        await using var db = _factory.CreateContext();
        await Matchs(db).ValiderApresMatchCoachAsync(c.MatchId, c.DomId, [], [], 2, Teams(db));
    }

    [Fact]
    public async Task Rouvrir_RendLesRelancesAchetees_EtLeurOr()
    {
        var c = await SetupAsync();
        var (staffAvant, _, _) = await RelancesAsync(c.DomId);
        await ValiderDomicileAvecRelancesAsync(c);
        Assert.Equal((staffAvant + 2, staffAvant + 2, 300_000), await RelancesAsync(c.DomId));

        var defait = await RouvrirAsync(c, c.DomId);

        Assert.Equal((staffAvant, staffAvant, 500_000), await RelancesAsync(c.DomId));
        Assert.Contains(defait.Choix, l => l.StartsWith("Relances : 2") && l.Contains("rendus"));
        await using (var db = _factory.CreateContext())
        {
            var f = await db.MatchSheets.SingleAsync();
            Assert.Equal(0, f.RelancesAcheteesDomicile);
            Assert.Equal(0, f.CoutRelancesDomicile);
        }

        // Rouvrir une seconde fois après revalidation SANS achat ne rend rien de plus.
        await using (var db = _factory.CreateContext())
            await Matchs(db).ValiderApresMatchCoachAsync(c.MatchId, c.DomId, [], [], 0, Teams(db));
        await RouvrirAsync(c, c.DomId);
        Assert.Equal((staffAvant, staffAvant, 500_000), await RelancesAsync(c.DomId));
    }

    /// <summary>Le staff a été réduit entre-temps : on ne retire et ne rembourse que ce qui reste.</summary>
    [Fact]
    public async Task Rouvrir_RelancesDejaRetireesParAilleurs_RendLaPartRestante()
    {
        var c = await SetupAsync();
        await ValiderDomicileAvecRelancesAsync(c);
        await using (var db = _factory.CreateContext())
        {
            var ligne = await db.TeamStaffs.SingleAsync(s => s.TeamId == c.DomId && s.LeagueStaffType.Nom == StaffService.NomRelances);
            ligne.Quantite = 1;
            await db.SaveChangesAsync();
        }

        await RouvrirAsync(c, c.DomId);

        var (staff, _, tresorerie) = await RelancesAsync(c.DomId);
        Assert.Equal(0, staff);
        Assert.Equal(400_000, tresorerie);                  // 300 000 + une seule relance rendue
    }

    [Fact]
    public async Task CorrectionDeFeuille_RendAussiLesRelances()
    {
        var c = await SetupAsync();
        var (staffAvant, _, _) = await RelancesAsync(c.DomId);
        await ValiderDomicileAvecRelancesAsync(c);

        await using (var db = _factory.CreateContext())
        {
            var f = await db.MatchSheets.AsNoTracking().Include(x => x.RecordsJoueurs).SingleAsync();
            var lignes = f.RecordsJoueurs.ToList();
            foreach (var l in lignes) { l.Id = 0; l.MatchSheetId = 0; l.MatchSheet = null!; }
            var corrigee = new MatchSheet { TouchdownsDomicile = 3, TouchdownsExterieur = f.TouchdownsExterieur };
            await Matchs(db).ModifierFeuilleAsync(c.MatchId, corrigee, lignes, CommissaireId);
        }

        Assert.Equal((staffAvant, staffAvant, 500_000), await RelancesAsync(c.DomId));
        await using var verif = _factory.CreateContext();
        Assert.Contains("Relances : 2", (await verif.MatchSheets.SingleAsync()).ChoixAnnulesDomicile);
    }

    /// <summary>Recrue offerte (règle spéciale) d'avant la colonne RecruteApresMatchId : retirée aussi, sans or à rendre.</summary>
    [Fact]
    public async Task Rouvrir_RecrueOfferteHistorique_EstRetiree()
    {
        var c = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            var offerte = await DataSeeder.SeedPlayerAsync(db, c.DomId, c.PositionId, "Zombie", 60);
            offerte.RecrueGratuiteMatchId = c.MatchId;
            await db.SaveChangesAsync();
        }
        await ValiderDomicileAsync(c);

        var defait = await RouvrirAsync(c, c.DomId);

        Assert.Contains(defait.Choix, l => l.StartsWith("Recrue offerte : #60 Zombie"));
        await using var verif = _factory.CreateContext();
        Assert.False(await verif.TeamPlayers.AnyAsync(j => j.Nom == "Zombie"));
        Assert.Equal(500_000, (await verif.Teams.FindAsync(c.DomId))!.Tresorerie);
    }
}
