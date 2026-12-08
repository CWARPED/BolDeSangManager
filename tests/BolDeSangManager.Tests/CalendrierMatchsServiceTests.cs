using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BolDeSangManager.Tests;

/// <summary>
/// Requête du calendrier général de l'accueil (#27) : matchs de TOUTES les ligues
/// ayant une date (programmée OU jouée) dans la fenêtre demandée. Le masquage par
/// mode brouillard est testé à part (BrouillardHelpersTests) ; ici on verrouille
/// uniquement le fenêtrage par dates, côté service.
/// </summary>
public class CalendrierMatchsServiceTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static MatchService Matchs(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance,
            new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private record Ctx(int Dom, int Ext, int Div);

    private async Task<Ctx> SetupAsync()
    {
        await using var db = _factory.CreateContext();
        var comm = DataSeeder.CreateUser("comm");
        db.Users.Add(comm);
        await db.SaveChangesAsync();
        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (tt, _) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);
        var div = new Division { LeagueId = ligue.Id, Nom = "D", Ordre = 1 };
        db.Divisions.Add(div);
        await db.SaveChangesAsync();
        var dom = await DataSeeder.SeedTeamAsync(db, ligue.Id, comm.Id, tt.Id, "Rouges");
        var ext = await DataSeeder.SeedTeamAsync(db, ligue.Id, comm.Id, tt.Id, "Bleus");
        return new(dom.Id, ext.Id, div.Id);
    }

    private async Task<int> MatchAsync(Ctx c, MatchStatus statut, DateTime? programmee, DateTime? jouee)
    {
        await using var db = _factory.CreateContext();
        var m = await DataSeeder.SeedMatchAsync(db, c.Dom, c.Ext, c.Div);
        m.Statut = statut;
        m.DateProgrammee = programmee;
        m.DateJouee = jouee;
        await db.SaveChangesAsync();
        return m.Id;
    }

    private static DateTime J(int day) => new(2026, 11, day, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task RamèneProgrammesEtJoues_DansLaFenetre_ExclutLeReste()
    {
        var c = await SetupAsync();
        var programme = await MatchAsync(c, MatchStatus.Programme, J(10), null);
        var joue = await MatchAsync(c, MatchStatus.Termine, J(5), J(5));
        await MatchAsync(c, MatchStatus.Programme, J(25), null); // hors fenêtre

        await using var db = _factory.CreateContext();
        var r = await Matchs(db).GetMatchsCalendrierAsync(J(1), J(20));

        Assert.Equal(new[] { joue, programme }.OrderBy(x => x).ToArray(),
                     r.Select(m => m.Id).OrderBy(x => x).ToArray());
    }

    /// <summary>
    /// Un match joué en retard (programmé AVANT la fenêtre mais joué dedans) doit
    /// sortir sur sa date jouée : le filtre porte sur l'une OU l'autre des dates.
    /// </summary>
    [Fact]
    public async Task FiltreSurDateJoueeOuProgrammee()
    {
        var c = await SetupAsync();
        var joueEnRetard = await MatchAsync(c, MatchStatus.Termine, J(1), J(15));
        await MatchAsync(c, MatchStatus.Programme, J(28), null); // tout hors fenêtre

        await using var db = _factory.CreateContext();
        var r = await Matchs(db).GetMatchsCalendrierAsync(J(10), J(20));

        Assert.Equal(new[] { joueEnRetard }, r.Select(m => m.Id).ToArray());
    }
}
