using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>
/// Barème de points de classement paramétrable et recalcul rétroactif.
///
/// Les deux propriétés qui rendent l'édition en cours de saison sûre :
///  1. le barème par défaut (3/1/0, aucun bonus) reproduit EXACTEMENT le calcul
///     en dur d'avant — un recalcul sur une ligue existante ne change rien ;
///  2. la saisie au fil de l'eau et le recalcul complet convergent, parce qu'ils
///     appellent la même fonction pure.
/// </summary>
public class BaremePointsLigueTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private const string CommissaireId = "commissaire-test";

    private static LeagueService CreateLeagueService(ApplicationDbContext db) =>
        new(db, NullLogger<LeagueService>.Instance, new StubAuth(),
            new StaffService(db, NullLogger<StaffService>.Instance));

    private static MatchService CreateMatchService(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        return new(db, NullLogger<MatchService>.Instance,
            new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance), settings);
    }

    /// <summary>Ligue lancée, deux équipes, un match prêt à recevoir sa feuille.</summary>
    private async Task<(int ligueId, int matchId, int domId, int extId, int jDomId, int jExtId)>
        SetupAsync()
    {
        await using var db = _factory.CreateContext();

        var comm = DataSeeder.CreateUser("bpcomm");
        comm.Id = CommissaireId;
        var c1 = DataSeeder.CreateUser("bpc1");
        var c2 = DataSeeder.CreateUser("bpc2");
        db.Users.AddRange(comm, c1, c2);
        await db.SaveChangesAsync();

        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (tt, pos) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, comm.Id, LeagueStatus.EnCours);

        var div = new Division { LeagueId = ligue.Id, Nom = "D1", Ordre = 1 };
        db.Divisions.Add(div);
        await db.SaveChangesAsync();

        var dom = await DataSeeder.SeedTeamAsync(db, ligue.Id, c1.Id, tt.Id, "Dom");
        var ext = await DataSeeder.SeedTeamAsync(db, ligue.Id, c2.Id, tt.Id, "Ext");
        dom.DivisionId = div.Id;
        ext.DivisionId = div.Id;
        await db.SaveChangesAsync();

        var jDom = await DataSeeder.SeedPlayerAsync(db, dom.Id, pos.Id, "JD", 1);
        var jExt = await DataSeeder.SeedPlayerAsync(db, ext.Id, pos.Id, "JE", 1);
        var match = await DataSeeder.SeedMatchAsync(db, dom.Id, ext.Id, div.Id);

        return (ligue.Id, match.Id, dom.Id, ext.Id, jDom.Id, jExt.Id);
    }

    /// <summary>Saisit une feuille : domicile gagne 3-1 en <paramref name="tours"/> tours.</summary>
    private async Task SaisirFeuilleAsync(int matchId, int jDomId, int jExtId, int? tours)
    {
        await using var db = _factory.CreateContext();
        var svc = CreateMatchService(db);

        var feuille = new MatchSheet
        {
            MatchId = matchId,
            SaisiParId = CommissaireId,
            TouchdownsDomicile = 3,
            TouchdownsExterieur = 1,
            EliminationsDomicile = 2,
            EliminationsExterieur = 1,
            NombreDeTours = tours
        };

        var records = new List<MatchPlayerRecord>
        {
            new()
            {
                TeamPlayerId = jDomId, EstCoteDomicile = true,
                Touchdowns = 3, Passes = 4, Interceptions = 1,
                EliminationsInfligees = 2, Deviations = 2, Agressions = 5
            },
            new()
            {
                TeamPlayerId = jExtId, EstCoteDomicile = false,
                Touchdowns = 1, Passes = 2, Interceptions = 0,
                EliminationsInfligees = 1, Deviations = 1, Agressions = 4
            }
        };

        await svc.SaisirFeuilleMatchAsync(matchId, feuille, records, CommissaireId);
    }

    /// <summary>
    /// Barème de l'association : la BASE est le cas normal (match décidé tôt),
    /// le palier décrit la dégradation à partir du 13e tour.
    /// </summary>
    private static BaremePoints BaremeReference() => new()
    {
        Victoire = 3000, Nul = 1500, Defaite = 0,
        ParTouchdown = 5, ParElimination = 2, ParInterception = 1,
        ParPasse = 1, ParDeviation = 1, ParAgression = 1
    };

    private static List<PalierPointsLigue> PalierReference() =>
    [
        new() { APartirDuTour = 13, PointsVictoire = 2000, PointsNul = 1500, PointsDefaite = 1000 }
    ];

    // ── 1. Non-régression : le défaut reproduit l'ancien calcul en dur ────────

    [Fact]
    public async Task BaremeParDefaut_SaisieDonneLesMemesPointsQuAvant_3_et_0()
    {
        var (_, matchId, domId, extId, jDom, jExt) = await SetupAsync();
        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: null);

        await using var db = _factory.CreateContext();
        Assert.Equal(3, (await db.Teams.FindAsync(domId))!.PointsLigue);
        Assert.Equal(0, (await db.Teams.FindAsync(extId))!.PointsLigue);
    }

    [Fact]
    public async Task Recalcul_AvecBaremeParDefaut_NeChangeRien()
    {
        // La garantie demandée avant déploiement : passer le recalcul sur une
        // ligue existante ne doit toucher à aucun total.
        var (ligueId, matchId, domId, extId, jDom, jExt) = await SetupAsync();
        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: null);

        int avantDom, avantExt;
        await using (var db = _factory.CreateContext())
        {
            avantDom = (await db.Teams.FindAsync(domId))!.PointsLigue;
            avantExt = (await db.Teams.FindAsync(extId))!.PointsLigue;
        }

        await using (var db = _factory.CreateContext())
        {
            var rejoues = await CreateLeagueService(db).RecalculerClassementAsync(ligueId);
            Assert.Equal(1, rejoues);
        }

        await using (var db = _factory.CreateContext())
        {
            Assert.Equal(avantDom, (await db.Teams.FindAsync(domId))!.PointsLigue);
            Assert.Equal(avantExt, (await db.Teams.FindAsync(extId))!.PointsLigue);
        }
    }

    // ── 2. Convergence saisie / recalcul ──────────────────────────────────────

    [Fact]
    public async Task SaisieAuFilDeLEau_EtRecalculComplet_DonnentLeMemeTotal()
    {
        // Sans cette propriété, éditer un barème en cours de saison produirait
        // des totaux faux : c'est LA justification de la fonction pure partagée.
        var (ligueId, matchId, domId, extId, jDom, jExt) = await SetupAsync();

        await using (var db = _factory.CreateContext())
        {
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);
        }

        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: 11);

        int filDom, filExt;
        await using (var db = _factory.CreateContext())
        {
            filDom = (await db.Teams.FindAsync(domId))!.PointsLigue;
            filExt = (await db.Teams.FindAsync(extId))!.PointsLigue;
        }

        // Victoire avant le 13e tour = 3000 (points de base), + 3 TD×5 + 2 élim×2
        // + 1 int + 4 passes + 2 déviations + 5 agressions = 3000 + 31 = 3031
        Assert.Equal(3031, filDom);
        // Défaite avant le 13e tour = 0, + 5 + 2 + 0 + 2 + 1 + 4 = 14
        Assert.Equal(14, filExt);

        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db).RecalculerClassementAsync(ligueId);

        await using (var db = _factory.CreateContext())
        {
            Assert.Equal(filDom, (await db.Teams.FindAsync(domId))!.PointsLigue);
            Assert.Equal(filExt, (await db.Teams.FindAsync(extId))!.PointsLigue);
        }
    }

    // ── 3. Édition rétroactive du barème ──────────────────────────────────────

    [Fact]
    public async Task ModifierBareme_RecalculeLesMatchsDejaJoues()
    {
        var (ligueId, matchId, domId, extId, jDom, jExt) = await SetupAsync();
        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: 11);

        await using (var db = _factory.CreateContext())
        {
            Assert.Equal(3, (await db.Teams.FindAsync(domId))!.PointsLigue);
        }

        int rejoues;
        await using (var db = _factory.CreateContext())
        {
            rejoues = await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);
        }

        Assert.Equal(1, rejoues);

        await using (var db = _factory.CreateContext())
        {
            Assert.Equal(3031, (await db.Teams.FindAsync(domId))!.PointsLigue);
            Assert.Equal(14, (await db.Teams.FindAsync(extId))!.PointsLigue);
        }
    }

    [Fact]
    public async Task MatchSansNombreDeTours_UtiliseLesPointsDeBase()
    {
        // Le cas du déploiement : les matchs déjà joués n'ont pas de nombre de
        // tours. Ils tombent sur la ligne de base, pas sur le palier.
        var (ligueId, matchId, domId, extId, jDom, jExt) = await SetupAsync();
        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: null);

        await using (var db = _factory.CreateContext())
        {
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);
        }

        await using (var db = _factory.CreateContext())
        {
            // Points de BASE (3000) + 31 de bonus : sans nombre de tours, le
            // palier « à partir du 13e » ne peut pas s'appliquer.
            Assert.Equal(3031, (await db.Teams.FindAsync(domId))!.PointsLigue);
            // Défaite de base = 0, + 14 de bonus
            Assert.Equal(14, (await db.Teams.FindAsync(extId))!.PointsLigue);
        }
    }

    [Fact]
    public async Task MatchsSansNombreDeTours_SontComptesPourAlerterLeCommissaire()
    {
        var (ligueId, matchId, _, _, jDom, jExt) = await SetupAsync();
        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: null);

        // Sans palier, l'information n'a aucun sens : on ne dérange personne.
        await using (var db = _factory.CreateContext())
            Assert.Equal(0, await CreateLeagueService(db).CompterMatchsSansNombreDeToursAsync(ligueId));

        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);

        await using (var db = _factory.CreateContext())
            Assert.Equal(1, await CreateLeagueService(db).CompterMatchsSansNombreDeToursAsync(ligueId));
    }

    // ── 3 bis. Nombre de tours obligatoire quand le barème a des paliers ─────

    [Fact]
    public async Task LigueAvecPaliers_SaisieSansNombreDeTours_EstRefusee_RienNEstEcrit()
    {
        var (ligueId, matchId, domId, _, jDom, jExt) = await SetupAsync();
        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SaisirFeuilleAsync(matchId, jDom, jExt, tours: null));
        Assert.Equal(MatchService.MessageToursObligatoires, ex.Message);

        await using (var db = _factory.CreateContext())
        {
            Assert.Empty(await db.MatchSheets.ToListAsync());
            Assert.Equal(0, (await db.Teams.FindAsync(domId))!.PointsLigue);
        }
    }

    [Fact]
    public async Task LigueAvecPaliers_SaisieAvecNombreDeTours_AppliqueLePalier()
    {
        var (ligueId, matchId, domId, _, jDom, jExt) = await SetupAsync();
        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);

        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: 13);

        await using (var db = _factory.CreateContext())
            Assert.Equal(2031, (await db.Teams.FindAsync(domId))!.PointsLigue); // palier 2000 + 31 de bonus
    }

    /// <summary>Sans palier, le nombre de tours ne sert à rien : on ne l'exige pas.</summary>
    [Fact]
    public async Task LigueSansPalier_SaisieSansNombreDeTours_Passe()
    {
        var (_, matchId, _, _, jDom, jExt) = await SetupAsync();
        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: null);

        await using var db = _factory.CreateContext();
        Assert.Single(await db.MatchSheets.ToListAsync());
    }

    /// <summary>
    /// Correction d'une feuille ancienne (sans tours) dans une ligue devenue à
    /// paliers : refusée tant que les tours manquent, et le refus n'a RIEN défait.
    /// </summary>
    [Fact]
    public async Task LigueAvecPaliers_CorrectionSansNombreDeTours_EstRefusee_SansRienDefaire()
    {
        var (ligueId, matchId, domId, _, jDom, jExt) = await SetupAsync();
        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: null);          // feuille « d'avant »
        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);

        List<MatchPlayerRecord> records =
        [
            new() { TeamPlayerId = jDom, EstCoteDomicile = true, Touchdowns = 3 },
            new() { TeamPlayerId = jExt, EstCoteDomicile = false, Touchdowns = 1 }
        ];
        MatchSheet Correction(int? tours) => new()
            { TouchdownsDomicile = 3, TouchdownsExterieur = 1, NombreDeTours = tours };

        await using (var db = _factory.CreateContext())
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => CreateMatchService(db).ModifierFeuilleAsync(matchId, Correction(null), records, CommissaireId));
            Assert.Equal(MatchService.MessageToursObligatoires, ex.Message);
        }
        await using (var db = _factory.CreateContext())
            Assert.Equal(3031, (await db.Teams.FindAsync(domId))!.PointsLigue);   // intact

        await using (var db = _factory.CreateContext())
            await CreateMatchService(db).ModifierFeuilleAsync(matchId, Correction(14), records, CommissaireId);
        await using (var db = _factory.CreateContext())
            Assert.Equal(14, (await db.MatchSheets.SingleAsync()).NombreDeTours);
    }

    // ── 3 ter. Une correction sans effet sur les équipes ne défait rien ──────
    // Cas vécu (23/12/2026) : le commissaire ajoute le nombre de tours sur une
    // feuille ; les deux après-matchs étaient annulés, compétences tirées aux
    // dés comprises.

    /// <summary>Ligue à palier, feuille saisie à 13 tours, puis une amélioration d'après-match côté domicile.</summary>
    private async Task<(int matchId, int domId, int jDom)> FeuilleAvecApresMatchAsync()
    {
        var (ligueId, matchId, domId, _, jDom, jExt) = await SetupAsync();
        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);
        await SaisirFeuilleAsync(matchId, jDom, jExt, tours: 13);

        await using (var db = _factory.CreateContext())
        {
            var feuille = await db.MatchSheets.SingleAsync();
            var joueur = (await db.TeamPlayers.FindAsync(jDom))!;
            db.PlayerImprovements.Add(new PlayerImprovement
            {
                TeamPlayerId = jDom, MatchSheetId = feuille.Id, Palier = 1, PspDepensee = 6,
                Type = ImprovementType.AmeliorationForceArmure, StatAmelioree = AffectedStat.Force
            });
            joueur.ModForce++;
            joueur.PointsStarPlayer -= 6;
            feuille.ApresMatchDomicileValide = true;
            await db.SaveChangesAsync();
        }
        return (matchId, domId, jDom);
    }

    /// <summary>Ce que l'écran de correction renvoie quand on ne touche à rien : les lignes en place.</summary>
    private async Task<(MatchSheet feuille, List<MatchPlayerRecord> lignes)> RelireFeuilleAsync()
    {
        await using var db = _factory.CreateContext();
        var f = await db.MatchSheets.AsNoTracking().Include(x => x.RecordsJoueurs).SingleAsync();
        var lignes = f.RecordsJoueurs.ToList();
        foreach (var l in lignes) { l.Id = 0; l.MatchSheetId = 0; l.MatchSheet = null!; }
        var copie = new MatchSheet
        {
            TouchdownsDomicile = f.TouchdownsDomicile, TouchdownsExterieur = f.TouchdownsExterieur,
            EliminationsDomicile = f.EliminationsDomicile, EliminationsExterieur = f.EliminationsExterieur,
            GainsDomicile = f.GainsDomicile, GainsExterieur = f.GainsExterieur,
            VariationFansDomicile = f.VariationFansDomicile, VariationFansExterieur = f.VariationFansExterieur,
            NombreDeTours = f.NombreDeTours, NotesCommissaire = f.NotesCommissaire
        };
        return (copie, lignes);
    }

    [Fact]
    public async Task Correction_DuSeulNombreDeTours_ConserveLesApresMatchs_EtRecalculeLesPoints()
    {
        var (matchId, domId, jDom) = await FeuilleAvecApresMatchAsync();
        int pspAvant, tresorerieAvant;
        await using (var db = _factory.CreateContext())
        {
            Assert.Equal(2031, (await db.Teams.FindAsync(domId))!.PointsLigue);
            pspAvant = (await db.TeamPlayers.FindAsync(jDom))!.PointsStarPlayer;
            tresorerieAvant = (await db.Teams.FindAsync(domId))!.Tresorerie;
        }

        var (feuille, lignes) = await RelireFeuilleAsync();
        feuille.NombreDeTours = 12;                       // sous le palier
        feuille.NotesCommissaire = "12 tours, pas 13";
        bool conserves;
        await using (var db = _factory.CreateContext())
            conserves = await CreateMatchService(db).ModifierFeuilleAsync(matchId, feuille, lignes, CommissaireId);

        Assert.True(conserves);
        await using (var db = _factory.CreateContext())
        {
            var f = await db.MatchSheets.SingleAsync();
            Assert.Equal(12, f.NombreDeTours);
            Assert.Equal("12 tours, pas 13", f.NotesCommissaire);
            Assert.True(f.ApresMatchDomicileValide);       // pas remis à zéro
            Assert.Null(f.CorrigeeLe);                     // pas de bandeau « choix annulés »
            Assert.Null(f.ChoixAnnulesDomicile);
            Assert.Single(await db.PlayerImprovements.ToListAsync());
            var joueur = (await db.TeamPlayers.FindAsync(jDom))!;
            Assert.Equal(pspAvant, joueur.PointsStarPlayer);
            Assert.Equal(1, joueur.ModForce);
            var dom = (await db.Teams.FindAsync(domId))!;
            Assert.Equal(3031, dom.PointsLigue);           // points de base : le palier ne s'applique plus
            Assert.Equal(tresorerieAvant, dom.Tresorerie);
            Assert.Equal(1, dom.NombreMatchsJoues);
        }
    }

    [Fact]
    public async Task Correction_QuiChangeLesGains_AnnuleLApresMatch_EtGardeLaListeDesChoix()
    {
        var (matchId, _, jDom) = await FeuilleAvecApresMatchAsync();

        var (feuille, lignes) = await RelireFeuilleAsync();
        feuille.GainsDomicile += 10000;
        bool conserves;
        await using (var db = _factory.CreateContext())
            conserves = await CreateMatchService(db).ModifierFeuilleAsync(matchId, feuille, lignes, CommissaireId);

        Assert.False(conserves);
        await using (var db = _factory.CreateContext())
        {
            var f = await db.MatchSheets.SingleAsync();
            Assert.False(f.ApresMatchDomicileValide);
            Assert.NotNull(f.CorrigeeLe);
            Assert.Empty(await db.PlayerImprovements.ToListAsync());
            Assert.Equal(0, (await db.TeamPlayers.FindAsync(jDom))!.ModForce);
            Assert.NotNull(f.ChoixAnnulesDomicile);
            Assert.Contains("+1 F", f.ChoixAnnulesDomicile);
            Assert.Contains("6 PSP", f.ChoixAnnulesDomicile);
            Assert.Null(f.ChoixAnnulesExterieur);          // l'adversaire n'avait rien choisi
        }

        // Seconde correction avant que le coach ait refait ses choix : la liste reste.
        (feuille, lignes) = await RelireFeuilleAsync();
        feuille.GainsDomicile += 10000;
        await using (var db = _factory.CreateContext())
            await CreateMatchService(db).ModifierFeuilleAsync(matchId, feuille, lignes, CommissaireId);
        await using (var db = _factory.CreateContext())
            Assert.Contains("+1 F", (await db.MatchSheets.SingleAsync()).ChoixAnnulesDomicile);
    }

    [Fact]
    public void MemesEffets_IgnoreLOrdreDesLignes_LesToursEtLaNote_MaisPasUneLigneModifiee()
    {
        MatchSheet F(int tdDom = 1, int gains = 0, int? tours = null) =>
            new() { TouchdownsDomicile = tdDom, GainsDomicile = gains, NombreDeTours = tours, NotesCommissaire = "x" + tours };
        List<MatchPlayerRecord> L(int td = 1, string? haine = null, int psp = 3) =>
        [
            new() { Id = 5, MatchSheetId = 9, TeamPlayerId = 1, EstCoteDomicile = true, Touchdowns = td, PspGagnes = psp, HaineCible = haine },
            new() { Id = 6, MatchSheetId = 9, TeamPlayerId = 2, EstCoteDomicile = false, EstMVP = true, PspGagnes = 4 }
        ];
        var inverse = L(); inverse.Reverse(); inverse.ForEach(l => { l.Id = 0; l.MatchSheetId = 0; });

        Assert.True(MatchService.MemesEffetsSurLesEquipes(F(), F(tours: 12), L(), inverse));
        Assert.True(MatchService.MemesEffetsSurLesEquipes(F(), F(), L(haine: null), L(haine: "")));
        Assert.False(MatchService.MemesEffetsSurLesEquipes(F(), F(tdDom: 2), L(), L()));
        Assert.False(MatchService.MemesEffetsSurLesEquipes(F(), F(gains: 10000), L(), L()));
        Assert.False(MatchService.MemesEffetsSurLesEquipes(F(), F(), L(), L(td: 2)));
        Assert.False(MatchService.MemesEffetsSurLesEquipes(F(), F(), L(), L(psp: 5)));
        Assert.False(MatchService.MemesEffetsSurLesEquipes(F(), F(), L(), L().Take(1)));
    }

    // ── 4. Garde-fous ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ModifierBareme_RefuseSiOnNeGerePasLaLigue()
    {
        var (ligueId, _, _, _, _, _) = await SetupAsync();

        await using var db = _factory.CreateContext();
        var svc = new LeagueService(db, NullLogger<LeagueService>.Instance, new StubAuth(autorise: false),
            new StaffService(db, NullLogger<StaffService>.Instance));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), "intrus"));
    }

    [Fact]
    public async Task ModifierBareme_RefuseDeuxPaliersSurLeMemeTour()
    {
        var (ligueId, _, _, _, _, _) = await SetupAsync();

        await using var db = _factory.CreateContext();
        List<PalierPointsLigue> doublon =
        [
            new() { APartirDuTour = 12, PointsVictoire = 3000, PointsNul = 1500, PointsDefaite = 0 },
            new() { APartirDuTour = 12, PointsVictoire = 100, PointsNul = 50, PointsDefaite = 0 }
        ];

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateLeagueService(db).ModifierBaremePointsAsync(
                ligueId, BaremeReference(), doublon, CommissaireId));
    }

    [Fact]
    public async Task ModifierBareme_NeTouchePasAuxAutresParametresDeLaLigue()
    {
        // Même verrouillage que pour Reglement / ModeBrouillard : la commande
        // dédiée ne doit modifier QUE le barème.
        var (ligueId, _, _, _, _, _) = await SetupAsync();

        string nomAvant;
        int budgetAvant, xpTdAvant;
        LeagueStatus statutAvant;
        await using (var db = _factory.CreateContext())
        {
            var l = await db.Leagues.FindAsync(ligueId);
            (nomAvant, budgetAvant, xpTdAvant, statutAvant) =
                (l!.Nom, l.BudgetDepart, l.PspParTouchdown, l.Statut);
        }

        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);

        await using (var db = _factory.CreateContext())
        {
            var l = await db.Leagues.FindAsync(ligueId);
            Assert.Equal(nomAvant, l!.Nom);
            Assert.Equal(budgetAvant, l.BudgetDepart);
            Assert.Equal(xpTdAvant, l.PspParTouchdown);
            Assert.Equal(statutAvant, l.Statut);
            Assert.Equal(3000, l.PointsVictoire);
        }
    }

    [Fact]
    public async Task ModifierBareme_RemplaceLesPaliersSansLesEmpiler()
    {
        var (ligueId, _, _, _, _, _) = await SetupAsync();

        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db)
                .ModifierBaremePointsAsync(ligueId, BaremeReference(), PalierReference(), CommissaireId);

        await using (var db = _factory.CreateContext())
            await CreateLeagueService(db).ModifierBaremePointsAsync(
                ligueId, BaremeReference(),
                [new PalierPointsLigue { APartirDuTour = 8, PointsVictoire = 500, PointsNul = 200, PointsDefaite = 0 }],
                CommissaireId);

        await using (var db = _factory.CreateContext())
        {
            var paliers = await db.PaliersPointsLigue.Where(p => p.LeagueId == ligueId).ToListAsync();
            Assert.Single(paliers);
            Assert.Equal(8, paliers[0].APartirDuTour);
        }
    }

    private class StubAuth(bool autorise = true) : IAuthorizationService
    {
        public Task<bool> EstAdminAsync(string userId) => Task.FromResult(autorise);
        public Task<bool> EstGrandCommissaireAsync(string userId) => Task.FromResult(autorise);
        public Task<bool> EstCommissaireDeLigueAsync(string userId, int ligueId) => Task.FromResult(autorise);
        public Task<bool> PeutGererLigueAsync(string userId, int ligueId) => Task.FromResult(autorise);
        public Task<bool> PeutEditerDonneesAsync(string userId) => Task.FromResult(autorise);
        public Task<bool> PeutGererSettingsAsync(string userId) => Task.FromResult(autorise);
    }
}
