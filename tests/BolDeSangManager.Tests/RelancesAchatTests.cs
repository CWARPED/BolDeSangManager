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
/// Relances achetées APRÈS la création (après-match, phase de repos). Elles
/// étaient débitées mais écrites seulement dans la colonne historique
/// <c>Team.NombreRelances</c>, que plus rien ne lit : absentes de la VEA, de
/// la fiche d'équipe et du PDF. Elles passent désormais par la ligne de staff
/// <see cref="TeamStaff"/> (source de vérité), colonne miroir tenue, et le
/// plafond est celui de la ligue (<c>LeagueStaffType.MaxLigue</c>), plus un 8
/// codé en dur.
/// </summary>
public class RelancesAchatTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static TeamService Teams(ApplicationDbContext db) => new(db, NullLogger<TeamService>.Instance);

    private static MatchService Matchs(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance, new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private record Ctx(int LigueId, int TeamId, int AdversaireId, int RelancesTypeId, int MatchId);

    /// <summary>
    /// Ligue classique (relances : plafond de ligue 8, prix de la race
    /// 50 000), équipe avec 2 relances en staff et 500 000 po, match en
    /// après-match.
    /// </summary>
    private async Task<Ctx> SetupAsync(bool saisieLibre = false, LeagueStatus statut = LeagueStatus.EnCours)
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("comm");
        var c1 = DataSeeder.CreateUser("c1");
        var c2 = DataSeeder.CreateUser("c2");
        db.Users.AddRange(comm, c1, c2);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (tt, _) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, statut);
        ligue.SaisieLibre = saisieLibre;
        var relances = await db.LeagueStaffTypes.SingleAsync(s => s.LeagueId == ligue.Id && s.Nom == StaffService.NomRelances);
        var equipe = await DataSeeder.SeedTeamAsync(db, ligue.Id, c1.Id, tt.Id, "Les Rouges");
        equipe.Tresorerie = 500_000;
        db.TeamStaffs.Add(new TeamStaff { TeamId = equipe.Id, LeagueStaffTypeId = relances.Id, Quantite = 2 });
        var adv = await DataSeeder.SeedTeamAsync(db, ligue.Id, c2.Id, tt.Id, "Les Bleus");
        var match = await DataSeeder.SeedMatchAsync(db, equipe.Id, adv.Id);
        match.Statut = MatchStatus.ValidationCompetences;
        db.MatchSheets.Add(new MatchSheet { MatchId = match.Id, SaisiParId = c2.Id });
        await db.SaveChangesAsync();
        return new(ligue.Id, equipe.Id, adv.Id, relances.Id, match.Id);
    }

    private async Task<(int staff, int miroir, int tresorerie, int vea)> EtatAsync(int teamId)
    {
        await using var db = _factory.CreateContext();
        var t = (await Teams(db).GetEquipeAsync(teamId))!;
        return (StaffService.QuantiteRelances(t), t.NombreRelances, t.Tresorerie, VeaCalculator.Calculer(t));
    }

    [Fact]
    public async Task ApresMatch_RelanceAchetee_DansLeStaffEtLaVea()
    {
        var c = await SetupAsync();
        var avant = await EtatAsync(c.TeamId);

        await using (var db = _factory.CreateContext())
            await Matchs(db).ValiderApresMatchCoachAsync(c.MatchId, c.TeamId, [], [], 1, Teams(db));

        var apres = await EtatAsync(c.TeamId);
        Assert.Equal(3, apres.staff);
        Assert.Equal(3, apres.miroir);
        Assert.Equal(500_000 - 100_000, apres.tresorerie);       // prix doublé après la création
        Assert.Equal(avant.vea + 50_000, apres.vea);              // valeur = prix de la race
    }

    [Fact]
    public async Task PhaseDeRepos_RelanceAchetee_DansLeStaffEtLaVea()
    {
        var c = await SetupAsync(statut: LeagueStatus.PhaseDeRepos);
        var avant = await EtatAsync(c.TeamId);

        await using (var db = _factory.CreateContext())
        {
            var ligues = new LeagueService(db, NullLogger<LeagueService>.Instance, new AutorisationFactice(),
                new StaffService(db, NullLogger<StaffService>.Instance));
            await ligues.ValiderApresMatchReposAsync(c.LigueId, c.TeamId, [], [], 2, Teams(db));
        }

        var apres = await EtatAsync(c.TeamId);
        Assert.Equal(4, apres.staff);
        Assert.Equal(4, apres.miroir);
        Assert.Equal(500_000 - 200_000, apres.tresorerie);
        Assert.Equal(avant.vea + 100_000, apres.vea);
    }

    /// <summary>Le plafond est celui réglé dans la ligue, pas un 8 codé en dur.</summary>
    [Fact]
    public async Task Plafond_DeLaLigue_Respecte()
    {
        var c = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            var type = await db.LeagueStaffTypes.FindAsync(c.RelancesTypeId);
            type!.MaxLigue = 3;
            await db.SaveChangesAsync();
        }

        await using (var db = _factory.CreateContext())
            await Assert.ThrowsAsync<InvalidOperationException>(() => Teams(db).AcheterRelancesAsync(c.TeamId, 2));

        await using (var db = _factory.CreateContext())
            await Teams(db).AcheterRelancesAsync(c.TeamId, 1);
        Assert.Equal(3, (await EtatAsync(c.TeamId)).staff);
    }

    [Fact]
    public async Task SansPlafondDeLigue_AuDelaDe8_Accepte()
    {
        var c = await SetupAsync();
        await using (var db = _factory.CreateContext())
        {
            var type = await db.LeagueStaffTypes.FindAsync(c.RelancesTypeId);
            type!.MaxLigue = null;
            var t = await db.Teams.FindAsync(c.TeamId);
            t!.Tresorerie = 2_000_000;
            await db.SaveChangesAsync();
        }

        await using (var db = _factory.CreateContext())
            await Teams(db).AcheterRelancesAsync(c.TeamId, 7);
        Assert.Equal(9, (await EtatAsync(c.TeamId)).staff);
    }

    [Fact]
    public async Task FondsInsuffisants_Refuse_RienNeBouge()
    {
        var c = await SetupAsync();
        await using (var db = _factory.CreateContext())
            await Assert.ThrowsAsync<InvalidOperationException>(() => Teams(db).AcheterRelancesAsync(c.TeamId, 6)); // 600 000 > 500 000

        var etat = await EtatAsync(c.TeamId);
        Assert.Equal(2, etat.staff);
        Assert.Equal(500_000, etat.tresorerie);
    }

    /// <summary>Saisie libre : ni fonds ni plafond (comportement inchangé), mais bien dans le staff.</summary>
    [Fact]
    public async Task SaisieLibre_NiFondsNiPlafond_MaisDansLeStaff()
    {
        var c = await SetupAsync(saisieLibre: true);
        await using (var db = _factory.CreateContext())
            await Teams(db).AcheterRelancesAsync(c.TeamId, 9);

        var etat = await EtatAsync(c.TeamId);
        Assert.Equal(11, etat.staff);
        Assert.Equal(500_000 - 900_000, etat.tresorerie);
    }

    // ── Migration RattraperRelancesAcheteesEnCours ──────────────────────────

    /// <summary>
    /// A : staff 2 / colonne 3 → 3. B : pas de ligne relances (mais des fans) /
    /// colonne 2 → ligne créée à 2. C : aucune ligne de staff (affichée par le
    /// repli historique) → intacte. D : staff 4 / colonne 2 → intact (sens
    /// inverse). E : égal → intact. Fans de B intacts. Rejouée : 0 ligne.
    /// </summary>
    [Fact]
    public async Task Migration_RattrapeSeulementLesRelancesPerdues()
    {
        var c = await SetupAsync();
        var ids = new Dictionary<string, int>();
        await using (var db = _factory.CreateContext())
        {
            var tt = (await db.Teams.FindAsync(c.TeamId))!.TeamTypeId;
            var coach = (await db.Teams.FindAsync(c.TeamId))!.CoachId;
            var fans = await db.LeagueStaffTypes.SingleAsync(s => s.LeagueId == c.LigueId && s.Nom == StaffService.NomFans);
            async Task<int> Equipe(string nom, int colonne, int? relances, int? nbFans)
            {
                var t = await DataSeeder.SeedTeamAsync(db, c.LigueId, coach, tt, nom);
                t.NombreRelances = colonne;
                if (relances is int r) db.TeamStaffs.Add(new TeamStaff { TeamId = t.Id, LeagueStaffTypeId = c.RelancesTypeId, Quantite = r });
                if (nbFans is int f) db.TeamStaffs.Add(new TeamStaff { TeamId = t.Id, LeagueStaffTypeId = fans.Id, Quantite = f });
                await db.SaveChangesAsync();
                return t.Id;
            }
            ids["A"] = await Equipe("A", 3, 2, null);
            ids["B"] = await Equipe("B", 2, null, 1);
            ids["C"] = await Equipe("C", 2, null, null);
            ids["D"] = await Equipe("D", 2, 4, null);
            ids["E"] = await Equipe("E", 2, 2, null);

            Assert.Equal(2, await db.Database.ExecuteSqlRawAsync(BolDeSangManager.Migrations.RattraperRelancesAcheteesEnCours.Sql));
            Assert.Equal(0, await db.Database.ExecuteSqlRawAsync(BolDeSangManager.Migrations.RattraperRelancesAcheteesEnCours.Sql));
        }

        await using var verif = _factory.CreateContext();
        async Task<int?> Relances(string k) => await verif.TeamStaffs
            .Where(s => s.TeamId == ids[k] && s.LeagueStaffTypeId == c.RelancesTypeId)
            .Select(s => (int?)s.Quantite).SingleOrDefaultAsync();
        Assert.Equal(3, await Relances("A"));
        Assert.Equal(2, await Relances("B"));
        Assert.Null(await Relances("C"));
        Assert.Equal(0, await verif.TeamStaffs.CountAsync(s => s.TeamId == ids["C"]));
        Assert.Equal(4, await Relances("D"));
        Assert.Equal(2, await Relances("E"));
        Assert.Equal(1, await verif.TeamStaffs.CountAsync(s => s.TeamId == ids["B"] && s.LeagueStaffTypeId != c.RelancesTypeId && s.Quantite == 1));
    }
}
