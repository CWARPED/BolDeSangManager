using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Plusieurs JPV sur un même match, y compris dans la même équipe (demande de
/// l'association) : chacun reçoit son bonus, en saisie comme en correction, et
/// le résumé du match les cite tous.
/// </summary>
public class JpvMultiplesTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static MatchService Match(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance,
            new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private async Task<(int matchId, int j1, int j2, int j3, string coachDom, string comm)> SetupAsync()
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("jcomm");
        var c1 = DataSeeder.CreateUser("jc1");
        var c2 = DataSeeder.CreateUser("jc2");
        db.Users.AddRange(comm, c1, c2);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (teamType, position) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);
        var div = new Division { LeagueId = ligue.Id, Nom = "D", Ordre = 1 };
        db.Divisions.Add(div);
        await db.SaveChangesAsync();
        var dom = await DataSeeder.SeedTeamAsync(db, ligue.Id, c1.Id, teamType.Id, "Dom");
        var ext = await DataSeeder.SeedTeamAsync(db, ligue.Id, c2.Id, teamType.Id, "Ext");
        var j1 = await DataSeeder.SeedPlayerAsync(db, dom.Id, position.Id, "A", 1);
        var j2 = await DataSeeder.SeedPlayerAsync(db, dom.Id, position.Id, "B", 2);
        var j3 = await DataSeeder.SeedPlayerAsync(db, ext.Id, position.Id, "C", 1);
        var m = await DataSeeder.SeedMatchAsync(db, dom.Id, ext.Id, div.Id);
        return (m.Id, j1.Id, j2.Id, j3.Id, c1.Id, comm.Id);
    }

    private static List<MatchPlayerRecord> DeuxJpvDomicile(int j1, int j2, int j3) =>
    [
        new() { TeamPlayerId = j1, EstCoteDomicile = true, EstMVP = true },
        new() { TeamPlayerId = j2, EstCoteDomicile = true, EstMVP = true },
        new() { TeamPlayerId = j3, EstCoteDomicile = false, EstMVP = true },
    ];

    [Fact]
    public async Task DeuxJpvDansLaMemeEquipe_ChacunRecoitSonBonus()
    {
        var (matchId, j1, j2, j3, coachDom, _) = await SetupAsync();
        await using (var db = _factory.CreateContext())
            await Match(db).SaisirFeuilleMatchAsync(matchId, new MatchSheet(), DeuxJpvDomicile(j1, j2, j3), coachDom);

        await using var verif = _factory.CreateContext();
        var bonus = BaremePsp.ParDefaut(GameType.BloodBowl).BonusMvp;
        Assert.True(bonus > 0);
        Assert.Equal(bonus, (await verif.TeamPlayers.FindAsync(j1))!.PointsStarPlayer);
        Assert.Equal(bonus, (await verif.TeamPlayers.FindAsync(j2))!.PointsStarPlayer);
        Assert.Equal(bonus, (await verif.TeamPlayers.FindAsync(j3))!.PointsStarPlayer);
        Assert.Equal(3, await verif.MatchPlayerRecords.CountAsync(r => r.EstMVP));
    }

    [Fact]
    public async Task Correction_GardeLesDeuxJpv_SansDoublerLeBonus()
    {
        var (matchId, j1, j2, j3, coachDom, comm) = await SetupAsync();
        await using (var db = _factory.CreateContext())
            await Match(db).SaisirFeuilleMatchAsync(matchId, new MatchSheet(), DeuxJpvDomicile(j1, j2, j3), coachDom);
        await using (var db = _factory.CreateContext())
            await Match(db).ModifierFeuilleAsync(matchId, new MatchSheet(), DeuxJpvDomicile(j1, j2, j3), comm);

        await using var verif = _factory.CreateContext();
        var bonus = BaremePsp.ParDefaut(GameType.BloodBowl).BonusMvp;
        Assert.Equal(bonus, (await verif.TeamPlayers.FindAsync(j1))!.PointsStarPlayer);
        Assert.Equal(bonus, (await verif.TeamPlayers.FindAsync(j2))!.PointsStarPlayer);
        Assert.Equal(3, await verif.MatchPlayerRecords.CountAsync(r => r.EstMVP));
    }
}
