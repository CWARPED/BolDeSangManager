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
/// Compétence gagnée PENDANT un match (Solitaire, Navigateur du Warp lors d'un
/// match spécial…) : notée sur la feuille, prise dans tout le catalogue de la
/// version. 0 PSP, mais la valeur du joueur monte comme pour une compétence
/// secondaire ; hors des 6 améliorations et hors rang. Même invariant que la
/// Haine : la feuille ne garde que ce qu'elle a RÉELLEMENT ajouté.
/// </summary>
public class CompetenceGagneeEnMatchTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private sealed record Ctx(int JoueurDom, int MatchId, int Solitaire, int Warp, int Blocage,
        int SkillAutreVersion, int LigueId, int CoutPoste);

    private string _coachDom = "";

    private async Task<Ctx> SetupAsync(bool resurrection = false)
    {
        await using var db = _factory.CreateContext();
        var commissaire = DataSeeder.CreateUser("ccomm");
        var coach1 = DataSeeder.CreateUser("ccoach1");
        var coach2 = DataSeeder.CreateUser("ccoach2");
        db.Users.AddRange(commissaire, coach1, coach2);
        await db.SaveChangesAsync();
        _coachDom = coach1.Id;

        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (teamType, position) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, commissaire.Id);
        ligue.ModeResurrection = resurrection;
        var div = new Division { LeagueId = ligue.Id, Nom = "Division Unique", Ordre = 1 };
        db.Divisions.Add(div);
        await db.SaveChangesAsync();

        var cat = await DataSeeder.GetOrCreateCategorieAsync(db, rv.Id);
        Skill S(string nom, int version, int categorie) => new()
            { RulesVersionId = version, Nom = nom, Categorie = SkillCategory.Generale, SkillCategoryDefId = categorie };
        var solitaire = S("Solitaire (4+)", rv.Id, cat);
        var warp = S("Navigateur du Warp", rv.Id, cat);
        var blocage = S("Blocage", rv.Id, cat);
        var autreVersion = new RulesVersion { GameId = game.Id, Nom = "Autre", Ordre = 99 };
        db.AddRange(solitaire, warp, blocage, autreVersion);
        await db.SaveChangesAsync();
        var catAutre = await DataSeeder.GetOrCreateCategorieAsync(db, autreVersion.Id);
        var etrangere = S("Étrangère", autreVersion.Id, catAutre);
        db.Add(etrangere);
        // Blocage est une compétence de DÉPART du poste.
        db.PlayerPositionSkills.Add(new PlayerPositionSkill { PlayerPositionId = position.Id, SkillId = blocage.Id });
        await db.SaveChangesAsync();

        var dom = await DataSeeder.SeedTeamAsync(db, ligue.Id, coach1.Id, teamType.Id, "Dom");
        var ext = await DataSeeder.SeedTeamAsync(db, ligue.Id, coach2.Id, teamType.Id, "Ext");
        dom.DivisionId = div.Id;
        ext.DivisionId = div.Id;
        await db.SaveChangesAsync();

        var joueurDom = await DataSeeder.SeedPlayerAsync(db, dom.Id, position.Id, "JD", 1);
        var match = await DataSeeder.SeedMatchAsync(db, dom.Id, ext.Id, div.Id);
        return new Ctx(joueurDom.Id, match.Id, solitaire.Id, warp.Id, blocage.Id, etrangere.Id, ligue.Id, position.Cout);
    }

    private static MatchService Match(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance,
            new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    private static MatchSheet FeuilleNulle() => new() { TouchdownsDomicile = 0, TouchdownsExterieur = 0 };

    private static MatchPlayerRecord Ligne(int joueurId, int? skillId) => new()
        { TeamPlayerId = joueurId, EstCoteDomicile = true, CompetenceGagneeSkillId = skillId };

    private Task Saisir(Ctx c, int? skillId) => Executer(db =>
        Match(db).SaisirFeuilleMatchAsync(c.MatchId, FeuilleNulle(), [Ligne(c.JoueurDom, skillId)], _coachDom));

    private Task Corriger(Ctx c, int? skillId) => Executer(db =>
        Match(db).ModifierFeuilleAsync(c.MatchId, FeuilleNulle(), [Ligne(c.JoueurDom, skillId)]));

    private async Task Executer(Func<ApplicationDbContext, Task> action)
    {
        await using var db = _factory.CreateContext();
        await action(db);
    }

    private async Task<TeamPlayer> JoueurAsync(int id)
    {
        await using var db = _factory.CreateContext();
        return await db.TeamPlayers
            .Include(j => j.PlayerPosition)
            .Include(j => j.Competences)
            .Include(j => j.Improvements).ThenInclude(i => i.Skill)
            .AsNoTracking()
            .FirstAsync(j => j.Id == id);
    }

    private async Task<int?> CompetenceNoteeSurLaFeuilleAsync(int joueurId)
    {
        await using var db = _factory.CreateContext();
        return await db.MatchPlayerRecords.Where(r => r.TeamPlayerId == joueurId)
            .Select(r => r.CompetenceGagneeSkillId).SingleAsync();
    }

    [Fact]
    public void Enum_ValeurPersistee_AjouteeALaFin() =>
        Assert.Equal(6, (int)ImprovementType.CompetenceGagneeEnMatch);

    [Fact]
    public async Task Feuille_AjouteLaCompetence_SansPsp_ValeurCommeUneSecondaire()
    {
        var c = await SetupAsync();
        await Saisir(c, c.Solitaire);

        var j = await JoueurAsync(c.JoueurDom);
        Assert.Contains(j.Competences, s => s.SkillId == c.Solitaire && !s.EstCompetenceDepart);
        var imp = Assert.Single(j.Improvements);
        Assert.Equal(ImprovementType.CompetenceGagneeEnMatch, imp.Type);
        Assert.Equal(0, imp.PspDepensee);
        Assert.Equal(0, j.PointsStarPlayer);
        Assert.Equal(c.CoutPoste + BaremeAmelioration.ParDefaut().HausseSecondaire,
            ValeurJoueurCalculator.Calculer(j, BaremeAmelioration.ParDefaut()));
        Assert.Equal(c.Solitaire, await CompetenceNoteeSurLaFeuilleAsync(c.JoueurDom));
    }

    [Fact]
    public async Task HorsDesSixAmeliorations_EtHorsRang()
    {
        var c = await SetupAsync();
        await Saisir(c, c.Warp);

        var j = await JoueurAsync(c.JoueurDom);
        Assert.Equal(0, LimitesAmelioration.NombreProgressions(j));
        // 5 lignes en attente + celle-ci ne doivent pas atteindre le maximum.
        Assert.Null(LimitesAmelioration.RefusNombre(j, enAttente: 5));
    }

    [Fact]
    public async Task CompetenceDejaPossedee_RienNestAjoute_NiRetireALaCorrection()
    {
        var c = await SetupAsync();
        await Saisir(c, c.Blocage);   // compétence de départ du poste

        var j = await JoueurAsync(c.JoueurDom);
        Assert.Empty(j.Improvements);
        Assert.Null(await CompetenceNoteeSurLaFeuilleAsync(c.JoueurDom));

        await Corriger(c, null);
        Assert.Empty((await JoueurAsync(c.JoueurDom)).Improvements);
    }

    [Fact]
    public async Task Correction_RetireOuRemplace_SansDoublon()
    {
        var c = await SetupAsync();
        await Saisir(c, c.Solitaire);

        await Corriger(c, c.Solitaire);
        var j = await JoueurAsync(c.JoueurDom);
        Assert.Single(j.Improvements);
        Assert.Single(j.Competences, s => s.SkillId == c.Solitaire);

        await Corriger(c, c.Warp);
        j = await JoueurAsync(c.JoueurDom);
        Assert.Equal([c.Warp], j.Competences.Where(s => !s.EstCompetenceDepart).Select(s => s.SkillId));
        Assert.Equal(c.Warp, Assert.Single(j.Improvements).SkillId);

        await Corriger(c, null);
        j = await JoueurAsync(c.JoueurDom);
        Assert.Empty(j.Improvements);
        Assert.DoesNotContain(j.Competences, s => !s.EstCompetenceDepart);
    }

    [Fact]
    public async Task CompetenceDUneAutreVersion_RefuseeSansRienEcrire()
    {
        var c = await SetupAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Saisir(c, c.SkillAutreVersion));

        await using var db = _factory.CreateContext();
        Assert.False(await db.MatchSheets.AnyAsync());
        Assert.False(await db.PlayerImprovements.AnyAsync());
    }

    [Fact]
    public async Task Resurrection_RienNestApplique()
    {
        var c = await SetupAsync(resurrection: true);
        await Saisir(c, c.Solitaire);

        var j = await JoueurAsync(c.JoueurDom);
        Assert.Empty(j.Improvements);
        Assert.DoesNotContain(j.Competences, s => !s.EstCompetenceDepart);
        Assert.Null(await CompetenceNoteeSurLaFeuilleAsync(c.JoueurDom));
    }
}
