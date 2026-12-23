using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

public class MatchServiceTests : IDisposable
{
    private readonly TestDbFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static MatchService CreateService(ApplicationDbContext db)
    {
        var settings = new SettingsService(db);
        var emailSender = new GmailEmailSender(settings, NullLogger<GmailEmailSender>.Instance);
        return new(db, NullLogger<MatchService>.Instance, emailSender, settings);
    }

    // ─── Contexte complet pour les tests de feuille ───────────────────────────

    private async Task<(Team domicile, Team exterieur, TeamPlayer joueurDom,
        TeamPlayer joueurExt, Match match, ApplicationUser saisiPar)>
        SetupMatchContextAsync()
    {
        await using var db = _factory.CreateContext();

        var commissaire = DataSeeder.CreateUser("mcomm");
        var coach1 = DataSeeder.CreateUser("mcoach1");
        var coach2 = DataSeeder.CreateUser("mcoach2");
        db.Users.AddRange(commissaire, coach1, coach2);
        await db.SaveChangesAsync();

        var (game, rv) = await DataSeeder.SeedGameAsync(db);
        var (teamType, position) = await DataSeeder.SeedTeamTypeAsync(db, game.Id);
        var ligue = await DataSeeder.SeedLeagueAsync(db, game.Id, rv.Id, commissaire.Id);

        var div = new Division { LeagueId = ligue.Id, Nom = "Division Unique", Ordre = 1 };
        db.Divisions.Add(div);
        await db.SaveChangesAsync();

        var domicile = await DataSeeder.SeedTeamAsync(db, ligue.Id, coach1.Id, teamType.Id, "Dom");
        var exterieur = await DataSeeder.SeedTeamAsync(db, ligue.Id, coach2.Id, teamType.Id, "Ext");
        domicile.DivisionId = div.Id;
        exterieur.DivisionId = div.Id;
        await db.SaveChangesAsync();

        var joueurDom = await DataSeeder.SeedPlayerAsync(db, domicile.Id, position.Id, "JD", 1);
        var joueurExt = await DataSeeder.SeedPlayerAsync(db, exterieur.Id, position.Id, "JE", 1);

        var match = await DataSeeder.SeedMatchAsync(db, domicile.Id, exterieur.Id, div.Id);

        return (domicile, exterieur, joueurDom, joueurExt, match, commissaire);
    }

    // ─── CalculerGains (méthode statique publique) ────────────────────────────

    [Fact]
    public void CalculerGains_SansFans_RetourneGainsBasesSeulementSurTDs()
    {
        // 0 fans : affluence=0, base=0
        var (dom, ext) = MatchService.CalculerGains(2, 1, fansDomicile: 0, fansExterieur: 0);
        Assert.Equal(20_000, dom);  // 0 + 2 TDs × 10k
        Assert.Equal(10_000, ext);  // 0 + 1 TD  × 10k
    }

    [Fact]
    public void CalculerGains_AvecFans_PrendEnCompteAffluence()
    {
        // fans=2+2=4, affluence=20, base=20*10000*0.5=100000 par équipe
        var (dom, ext) = MatchService.CalculerGains(1, 0, fansDomicile: 2, fansExterieur: 2);
        Assert.Equal(100_000 + 10_000, dom);
        Assert.Equal(100_000 + 0, ext);
    }

    [Fact]
    public void CalculerGains_TDsEgaux_ReceoiventMemeBasePlus()
    {
        var (dom, ext) = MatchService.CalculerGains(2, 2, fansDomicile: 0, fansExterieur: 0);
        Assert.Equal(dom, ext);
    }

    // ─── SaisirFeuilleMatchAsync ──────────────────────────────────────────────

    [Fact]
    public async Task SaisirFeuille_VictoireDomicile_Donne3Points()
    {
        var (dom, ext, _, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var feuille = new MatchSheet
        {
            TouchdownsDomicile = 2, TouchdownsExterieur = 0,
            EliminationsDomicile = 0, EliminationsExterieur = 0,
            GainsDomicile = 0, GainsExterieur = 0
        };
        await svc.SaisirFeuilleMatchAsync(match.Id, feuille, [], saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var d = await db2.Teams.FindAsync(dom.Id);
        var e = await db2.Teams.FindAsync(ext.Id);
        Assert.Equal(3, d!.PointsLigue);
        Assert.Equal(0, e!.PointsLigue);
        Assert.Equal(1, d.NombreVictoires);
        Assert.Equal(1, e.NombreDefaites);
    }

    [Fact]
    public async Task SaisirFeuille_Nul_Donne1PointChacun()
    {
        var (dom, ext, _, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var feuille = new MatchSheet
        {
            TouchdownsDomicile = 1, TouchdownsExterieur = 1,
            EliminationsDomicile = 0, EliminationsExterieur = 0,
            GainsDomicile = 0, GainsExterieur = 0
        };
        await svc.SaisirFeuilleMatchAsync(match.Id, feuille, [], saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var d = await db2.Teams.FindAsync(dom.Id);
        var e = await db2.Teams.FindAsync(ext.Id);
        Assert.Equal(1, d!.PointsLigue);
        Assert.Equal(1, e!.PointsLigue);
        Assert.Equal(1, d.NombreNuls);
        Assert.Equal(1, e.NombreNuls);
    }

    [Fact]
    public async Task SaisirFeuille_StatsTouchdownsMisesAJour()
    {
        var (dom, ext, _, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var feuille = new MatchSheet
        {
            TouchdownsDomicile = 3, TouchdownsExterieur = 1,
            EliminationsDomicile = 2, EliminationsExterieur = 0,
            GainsDomicile = 0, GainsExterieur = 0
        };
        await svc.SaisirFeuilleMatchAsync(match.Id, feuille, [], saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var d = await db2.Teams.FindAsync(dom.Id);
        var e = await db2.Teams.FindAsync(ext.Id);
        Assert.Equal(3, d!.TouchdownsMarques);
        Assert.Equal(1, d.TouchdownsConcedes);
        Assert.Equal(1, e!.TouchdownsMarques);
        Assert.Equal(3, e.TouchdownsConcedes);
        Assert.Equal(2, d.EliminationsInfligees);
    }

    [Fact]
    public async Task SaisirFeuille_CalculePSP_TD3_Passe1_Inter2_Elim2_MVP4()
    {
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var feuille = new MatchSheet
        {
            TouchdownsDomicile = 1, TouchdownsExterieur = 0,
            EliminationsDomicile = 0, EliminationsExterieur = 0,
            GainsDomicile = 0, GainsExterieur = 0
        };
        var records = new List<MatchPlayerRecord>
        {
            new()
            {
                TeamPlayerId = joueurDom.Id,
                EstCoteDomicile = true,
                Touchdowns = 1,          // +3 PSP
                Passes = 2,              // +2 PSP
                Interceptions = 1,       // +2 PSP
                EliminationsInfligees = 1, // +2 PSP
                EstMVP = true            // +4 PSP
            }
        };
        // Total attendu : 3+2+2+2+4 = 13 PSP
        await svc.SaisirFeuilleMatchAsync(match.Id, feuille, records, saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var joueur = await db2.TeamPlayers.FindAsync(joueurDom.Id);
        Assert.Equal(13, joueur!.PointsStarPlayer);
    }

    [Fact]
    public async Task SaisirFeuille_PspAdditionnesAuxJoueurs()
    {
        var (_, _, joueurDom, joueurExt, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var feuille = new MatchSheet
        {
            TouchdownsDomicile = 1, TouchdownsExterieur = 0,
            GainsDomicile = 0, GainsExterieur = 0
        };
        var records = new List<MatchPlayerRecord>
        {
            new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true, Touchdowns = 1 },  // 3 PSP
            new() { TeamPlayerId = joueurExt.Id, EstCoteDomicile = false, EstMVP = true }    // 4 PSP
        };
        await svc.SaisirFeuilleMatchAsync(match.Id, feuille, records, saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        Assert.Equal(3, (await db2.TeamPlayers.FindAsync(joueurDom.Id))!.PointsStarPlayer);
        Assert.Equal(4, (await db2.TeamPlayers.FindAsync(joueurExt.Id))!.PointsStarPlayer);
    }

    [Fact]
    public async Task SaisirFeuille_BlessureManqueSuivant_MarqueLeJoueur()
    {
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var feuille = new MatchSheet
        {
            TouchdownsDomicile = 1, TouchdownsExterieur = 0,
            GainsDomicile = 0, GainsExterieur = 0
        };
        var records = new List<MatchPlayerRecord>
        {
            new()
            {
                TeamPlayerId = joueurDom.Id,
                EstCoteDomicile = true,
                Blessure = InjuryType.ManqueSuivant
            }
        };
        await svc.SaisirFeuilleMatchAsync(match.Id, feuille, records, saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var joueur = await db2.TeamPlayers.FindAsync(joueurDom.Id);
        Assert.True(joueur!.ManqueSuivantMatch);
        Assert.True(await db2.PlayerInjuries.AnyAsync(b =>
            b.TeamPlayerId == joueurDom.Id && b.Type == InjuryType.ManqueSuivant));
    }

    [Fact]
    public async Task SaisirFeuille_PurgeLeManqueSuivantMatchDesJoueursDejaSanctionnes()
    {
        // Bug préexistant : ManqueSuivantMatch n'était levé que par la phase de
        // repos (entre saison régulière et play-offs). Sans phase de repos —
        // format Open, ou ligue qui n'en lance jamais — le joueur restait
        // indisponible pour toujours.
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();

        await using (var dbSetup = _factory.CreateContext())
        {
            var j = await dbSetup.TeamPlayers.FindAsync(joueurDom.Id);
            j!.ManqueSuivantMatch = true;          // sanctionné lors d'un match précédent
            await dbSetup.SaveChangesAsync();
        }

        await using var db = _factory.CreateContext();
        var svc = CreateService(db);
        await svc.SaisirFeuilleMatchAsync(
            match.Id,
            new MatchSheet { TouchdownsDomicile = 1, TouchdownsExterieur = 0 },
            [],
            saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        Assert.False((await db2.TeamPlayers.FindAsync(joueurDom.Id))!.ManqueSuivantMatch);
    }

    [Fact]
    public async Task SaisirFeuille_NePurgePasLaSanctionInfligeeParCeMatchLa()
    {
        // La purge doit passer AVANT le traitement des blessures : sinon elle
        // effacerait aussitôt la sanction issue de la rencontre en cours.
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();

        await using (var dbSetup = _factory.CreateContext())
        {
            var j = await dbSetup.TeamPlayers.FindAsync(joueurDom.Id);
            j!.ManqueSuivantMatch = true;
            await dbSetup.SaveChangesAsync();
        }

        await using var db = _factory.CreateContext();
        var svc = CreateService(db);
        await svc.SaisirFeuilleMatchAsync(
            match.Id,
            new MatchSheet { TouchdownsDomicile = 1, TouchdownsExterieur = 0 },
            [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true, Blessure = InjuryType.ManqueSuivant }],
            saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        Assert.True((await db2.TeamPlayers.FindAsync(joueurDom.Id))!.ManqueSuivantMatch);
    }

    [Fact]
    public async Task ModifierFeuille_AvecPlafondDeFans_NeFaitPasDisparaitreDesFans()
    {
        // Bug d'asymétrie : la validation écrête au plafond, l'annulation
        // soustrayait la variation THÉORIQUE.
        //   plafond 12, équipe à 11, gain +3 → écrêtée à 12
        //   annulation : 12 − 3 = 9 … alors qu'elle avait 11. Deux fans perdus.
        // On doit soustraire la variation RÉELLEMENT appliquée (+1).
        var (dom, ext, _, _, match, saisiPar) = await SetupMatchContextAsync();

        await using (var dbSetup = _factory.CreateContext())
        {
            var ligueId = (await dbSetup.Teams.FindAsync(dom.Id))!.LeagueId;

            // Le seed fournit déjà « Fans dévoués » : on lui pose un plafond de 12.
            var type = await dbSetup.LeagueStaffTypes
                .FirstAsync(l => l.LeagueId == ligueId && l.Nom == StaffService.NomFans);
            type.MaxLigue = 12;
            await dbSetup.SaveChangesAsync();

            dbSetup.TeamStaffs.Add(new TeamStaff { TeamId = dom.Id, LeagueStaffTypeId = type.Id, Quantite = 11 });
            dbSetup.TeamStaffs.Add(new TeamStaff { TeamId = ext.Id, LeagueStaffTypeId = type.Id, Quantite = 5 });
            var d = await dbSetup.Teams.FindAsync(dom.Id); d!.FansDevoues = 11;
            var e = await dbSetup.Teams.FindAsync(ext.Id); e!.FansDevoues = 5;
            await dbSetup.SaveChangesAsync();
        }

        await using (var db = _factory.CreateContext())
        {
            var svc = CreateService(db);
            await svc.SaisirFeuilleMatchAsync(
                match.Id,
                new MatchSheet
                {
                    TouchdownsDomicile = 1, TouchdownsExterieur = 0,
                    VariationFansDomicile = 3,      // 11 + 3 = 14 → écrêté à 12
                    VariationFansExterieur = 2      // 5 + 2 = 7, pas d'écrêtage
                },
                [], saisiPar.Id);
        }

        await using (var db2 = _factory.CreateContext())
        {
            var feuille = await db2.MatchSheets.FirstAsync(f => f.MatchId == match.Id);
            Assert.Equal(1, feuille.VariationFansDomicileAppliquee);   // +1 seulement
            Assert.Equal(2, feuille.VariationFansExterieurAppliquee);
            Assert.Equal(12, (await db2.Teams.FindAsync(dom.Id))!.FansDevoues);
        }

        // Annulation via une modification de feuille (remet les compteurs à plat)
        await using (var db3 = _factory.CreateContext())
        {
            var svc = CreateService(db3);
            await svc.ModifierFeuilleAsync(
                match.Id,
                new MatchSheet
                {
                    TouchdownsDomicile = 0, TouchdownsExterieur = 0,
                    VariationFansDomicile = 0, VariationFansExterieur = 0
                },
                []);
        }

        await using (var db4 = _factory.CreateContext())
        {
            // 11 au départ : l'annulation doit restituer 11, pas 9.
            Assert.Equal(11, (await db4.Teams.FindAsync(dom.Id))!.FansDevoues);
            Assert.Equal(5, (await db4.Teams.FindAsync(ext.Id))!.FansDevoues);
        }
    }

    [Fact]
    public async Task SaisirFeuille_Mort_MarqueJoueurMort()
    {
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var feuille = new MatchSheet
        {
            TouchdownsDomicile = 0, TouchdownsExterieur = 0,
            GainsDomicile = 0, GainsExterieur = 0
        };
        var records = new List<MatchPlayerRecord>
        {
            new()
            {
                TeamPlayerId = joueurDom.Id,
                EstCoteDomicile = true,
                Blessure = InjuryType.Mort
            }
        };
        await svc.SaisirFeuilleMatchAsync(match.Id, feuille, records, saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var joueur = await db2.TeamPlayers.FindAsync(joueurDom.Id);
        Assert.True(joueur!.EstMort);
    }

    // ─── Blessures (ticket #26 : BP ≠ Séquelle, toutes deux avec RPM) ─────────
    // Tableau d'Élimination du LRB p.42 :
    //   Amoché            → RPM
    //   Blessure Sérieuse → BP + RPM  (aucun effet immédiat sur le profil)
    //   Séquelle          → −1 carac + RPM

    private static MatchSheet FeuilleNulle() => new()
    {
        TouchdownsDomicile = 0, TouchdownsExterieur = 0,
        GainsDomicile = 0, GainsExterieur = 0
    };

    private static void AssertProfilIntact(TeamPlayer j)
    {
        Assert.Equal(0, j.ModMouvement);
        Assert.Equal(0, j.ModForce);
        Assert.Equal(0, j.ModAgilite);
        Assert.Equal(0, j.ModCapacitePasse);
        Assert.Equal(0, j.ModArmure);
    }

    [Fact]
    public async Task SaisirFeuille_Sequelle_ReduitCaracteristiqueEtPoseRpm()
    {
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        await svc.SaisirFeuilleMatchAsync(match.Id, FeuilleNulle(),
            [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true,
                     Blessure = InjuryType.Sequelle, StatAffectee = AffectedStat.Mouvement }],
            saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var joueur = await db2.TeamPlayers.FindAsync(joueurDom.Id);
        Assert.Equal(-1, joueur!.ModMouvement);
        Assert.True(joueur.ManqueSuivantMatch);
        var b = await db2.PlayerInjuries.SingleAsync(x => x.TeamPlayerId == joueurDom.Id);
        Assert.Equal(InjuryType.Sequelle, b.Type);
        Assert.Equal(AffectedStat.Mouvement, b.StatAffectee);
    }

    [Fact]
    public async Task SaisirFeuille_BlessurePersistante_PoseRpmSansToucherAuProfil()
    {
        // Une BP ne retire RIEN sur le moment : elle donnera +1 aux futurs jets
        // d'élimination. Une caractéristique envoyée par erreur est ignorée.
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        await svc.SaisirFeuilleMatchAsync(match.Id, FeuilleNulle(),
            [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true,
                     Blessure = InjuryType.BlessurePersistante, StatAffectee = AffectedStat.Force }],
            saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var joueur = await db2.TeamPlayers.FindAsync(joueurDom.Id);
        AssertProfilIntact(joueur!);
        Assert.True(joueur!.ManqueSuivantMatch);
        var b = await db2.PlayerInjuries.SingleAsync(x => x.TeamPlayerId == joueurDom.Id);
        Assert.Equal(InjuryType.BlessurePersistante, b.Type);
        Assert.Null(b.StatAffectee);
    }

    [Fact]
    public async Task SaisirFeuille_SequelleSansCaracteristique_EstRefuseeSansRienEcrire()
    {
        // Avant #26, une « blessure persistante » sans caractéristique était
        // enregistrée sans aucun effet ni message : saisie perdue en silence.
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.SaisirFeuilleMatchAsync(match.Id, FeuilleNulle(),
                [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true,
                         Blessure = InjuryType.Sequelle }],
                saisiPar.Id));
        Assert.Contains("caractéristique", ex.Message);

        await using var db2 = _factory.CreateContext();
        Assert.False(await db2.MatchSheets.AnyAsync(f => f.MatchId == match.Id));
        Assert.False(await db2.PlayerInjuries.AnyAsync());
    }

    [Fact]
    public async Task ModifierFeuille_AnnuleSequelleEtBlessurePersistanteAvecLeurRpm()
    {
        var (_, _, joueurDom, joueurExt, match, saisiPar) = await SetupMatchContextAsync();
        await using (var db = _factory.CreateContext())
        {
            await CreateService(db).SaisirFeuilleMatchAsync(match.Id, FeuilleNulle(),
                [
                    new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true,
                            Blessure = InjuryType.Sequelle, StatAffectee = AffectedStat.Armure },
                    new() { TeamPlayerId = joueurExt.Id, EstCoteDomicile = false,
                            Blessure = InjuryType.BlessurePersistante }
                ],
                saisiPar.Id);
        }

        // Le commissaire corrige : plus aucune blessure sur la feuille.
        await using (var db = _factory.CreateContext())
            await CreateService(db).ModifierFeuilleAsync(match.Id, FeuilleNulle(), []);

        await using var db2 = _factory.CreateContext();
        var dom = await db2.TeamPlayers.FindAsync(joueurDom.Id);
        var ext = await db2.TeamPlayers.FindAsync(joueurExt.Id);
        AssertProfilIntact(dom!);
        Assert.False(dom!.ManqueSuivantMatch);
        Assert.False(ext!.ManqueSuivantMatch);
        Assert.False(await db2.PlayerInjuries.AnyAsync());
    }

    // ─── Ticket #25 : PSP doublés après une correction de feuille ───────────────
    // Cas réel (base de prod, match 90) : le JPV gagne 6 PSP, les DÉPENSE tous
    // à l'après-match (stock 0), puis le commissaire corrige la feuille.
    // L'inversion soustrayait les gains AVANT de rendre la dépense, avec un
    // plancher à 0 : 0 − 6 → 0 (6 PSP perdus dans le plancher), +6 rendus,
    // +6 regagnés = 12 au lieu de 6.

    private async Task<int> SaisirJpvPuisDepenserToutAsync(int joueurId, int matchId, string saisiParId)
    {
        await using (var db = _factory.CreateContext())
            await CreateService(db).SaisirFeuilleMatchAsync(matchId, FeuilleNulle(),
                [new() { TeamPlayerId = joueurId, EstCoteDomicile = true, EstMVP = true }], saisiParId);

        await using var db2 = _factory.CreateContext();
        var j = await db2.TeamPlayers.FindAsync(joueurId);
        var feuille = await db2.MatchSheets.SingleAsync(f => f.MatchId == matchId);
        var gagnes = j!.PointsStarPlayer;
        Assert.True(gagnes > 0);
        // Après-match : tout le stock part dans une amélioration.
        db2.PlayerImprovements.Add(new PlayerImprovement
        {
            TeamPlayerId = joueurId, MatchSheetId = feuille.Id, Palier = 1, PspDepensee = gagnes
        });
        j.PointsStarPlayer = 0;
        await db2.SaveChangesAsync();
        return gagnes;
    }

    [Fact]
    public async Task ModifierFeuille_JoueurAyantToutDepense_NeDoublePasSesPsp()
    {
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        var gagnes = await SaisirJpvPuisDepenserToutAsync(joueurDom.Id, match.Id, saisiPar.Id);

        // Correction qui ne touche pas la ligne du joueur mais change les gains :
        // elle a un effet sur l'équipe, donc l'après-match est bien annulé.
        var corrigee = FeuilleNulle();
        corrigee.GainsDomicile = 10000;
        await using (var db = _factory.CreateContext())
            await CreateService(db).ModifierFeuilleAsync(match.Id, corrigee,
                [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true, EstMVP = true }]);

        await using var db2 = _factory.CreateContext();
        // L'amélioration est annulée (dépense rendue) et les gains comptés UNE fois.
        Assert.Equal(gagnes, (await db2.TeamPlayers.FindAsync(joueurDom.Id))!.PointsStarPlayer);
        Assert.False(await db2.PlayerImprovements.AnyAsync(i => i.TeamPlayerId == joueurDom.Id));
    }

    [Fact]
    public async Task ModifierFeuille_RetirerLeJoueurAyantToutDepense_RemetSesPspAZero()
    {
        // Le symptôme exact du ticket : « même en les retirant de la saisie,
        // leurs PSP ne retombent pas à 0 ».
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await SaisirJpvPuisDepenserToutAsync(joueurDom.Id, match.Id, saisiPar.Id);

        await using (var db = _factory.CreateContext())
            await CreateService(db).ModifierFeuilleAsync(match.Id, FeuilleNulle(), []);

        await using var db2 = _factory.CreateContext();
        Assert.Equal(0, (await db2.TeamPlayers.FindAsync(joueurDom.Id))!.PointsStarPlayer);
    }

    // Variante restée ouverte après #25 : les PSP du match corrigé ont été
    // dépensés à l'après-match d'un AUTRE match (le suivant). Cette dépense
    // n'est pas rendue par la correction — et ne doit pas l'être — donc le
    // stock est inférieur aux gains de la feuille corrigée au moment de
    // l'inversion : le plancher à 0 avalait la différence.
    [Fact]
    public async Task ModifierFeuille_GainsDepensesAuMatchSuivant_NeRecreditePasLesPsp()
    {
        var (dom, ext, joueurDom, _, match1, saisiPar) = await SetupMatchContextAsync();
        int divId;
        await using (var db = _factory.CreateContext())
            divId = (await db.Matches.FindAsync(match1.Id))!.DivisionId!.Value;

        // Match 1 : JPV, 4 PSP, rien dépensé.
        await using (var db = _factory.CreateContext())
            await CreateService(db).SaisirFeuilleMatchAsync(match1.Id, FeuilleNulle(),
                [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true, EstMVP = true }], saisiPar.Id);

        // Match 2 : JPV encore (4) → stock 8, entièrement dépensé à l'après-match du match 2.
        int match2Id;
        await using (var db = _factory.CreateContext())
            match2Id = (await DataSeeder.SeedMatchAsync(db, dom.Id, ext.Id, divId)).Id;
        await using (var db = _factory.CreateContext())
            await CreateService(db).SaisirFeuilleMatchAsync(match2Id, FeuilleNulle(),
                [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true, EstMVP = true }], saisiPar.Id);
        await using (var db = _factory.CreateContext())
        {
            var j = await db.TeamPlayers.FindAsync(joueurDom.Id);
            Assert.Equal(8, j!.PointsStarPlayer);
            var feuille2 = await db.MatchSheets.SingleAsync(f => f.MatchId == match2Id);
            db.PlayerImprovements.Add(new PlayerImprovement
            {
                TeamPlayerId = joueurDom.Id, MatchSheetId = feuille2.Id, Palier = 1, PspDepensee = 8
            });
            j.PointsStarPlayer = 0;
            await db.SaveChangesAsync();
        }

        // Le commissaire corrige le match 1 sans toucher au JPV.
        await using (var db = _factory.CreateContext())
            await CreateService(db).ModifierFeuilleAsync(match1.Id, FeuilleNulle(),
                [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true, EstMVP = true }]);

        await using var db2 = _factory.CreateContext();
        // Rien n'a changé pour ce joueur : il a toujours tout dépensé.
        Assert.Equal(0, (await db2.TeamPlayers.FindAsync(joueurDom.Id))!.PointsStarPlayer);
        // L'amélioration du match 2 n'est pas touchée par la correction du match 1.
        Assert.True(await db2.PlayerImprovements.AnyAsync(i => i.TeamPlayerId == joueurDom.Id));
    }

    [Fact]
    public async Task ModifierFeuille_RetirerUnJpvDontLesGainsSontDejaDepenses_NeDescendPasSousZero()
    {
        // Gains du match 1 dépensés ailleurs, puis la correction RETIRE le JPV :
        // 0 − 4 donnerait −4. Le plancher n'agit qu'à la fin de la correction.
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await using (var db = _factory.CreateContext())
            await CreateService(db).SaisirFeuilleMatchAsync(match.Id, FeuilleNulle(),
                [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true, EstMVP = true }], saisiPar.Id);
        await using (var db = _factory.CreateContext())
        {
            var j = await db.TeamPlayers.FindAsync(joueurDom.Id);
            j!.PointsStarPlayer = 0;   // dépensés à l'après-match d'un autre match
            await db.SaveChangesAsync();
        }

        await using (var db = _factory.CreateContext())
            await CreateService(db).ModifierFeuilleAsync(match.Id, FeuilleNulle(),
                [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true, EstMVP = false }]);

        await using var db2 = _factory.CreateContext();
        Assert.Equal(0, (await db2.TeamPlayers.FindAsync(joueurDom.Id))!.PointsStarPlayer);
    }

    [Fact]
    public async Task ModifierFeuille_SequelleSansCaracteristique_EstRefuseeAvantToutRetourArriere()
    {
        // La correction défait d'abord l'ancienne feuille : la validation doit
        // passer AVANT, sinon un refus laisse la feuille à moitié inversée.
        var (_, _, joueurDom, _, match, saisiPar) = await SetupMatchContextAsync();
        await using (var db = _factory.CreateContext())
        {
            await CreateService(db).SaisirFeuilleMatchAsync(match.Id, FeuilleNulle(),
                [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true,
                         Blessure = InjuryType.Sequelle, StatAffectee = AffectedStat.Force }],
                saisiPar.Id);
        }

        await using (var db = _factory.CreateContext())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateService(db).ModifierFeuilleAsync(match.Id, FeuilleNulle(),
                    [new() { TeamPlayerId = joueurDom.Id, EstCoteDomicile = true,
                             Blessure = InjuryType.Sequelle }]));
        }

        await using var db2 = _factory.CreateContext();
        var j = await db2.TeamPlayers.FindAsync(joueurDom.Id);
        Assert.Equal(-1, j!.ModForce);          // la séquelle d'origine est toujours là
        Assert.True(j.ManqueSuivantMatch);
        Assert.Equal(1, await db2.PlayerInjuries.CountAsync());
    }

    [Fact]
    public async Task SaisirFeuille_PasseStatutEnFeuilleEnSaisie()
    {
        var (_, _, _, _, match, saisiPar) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var feuille = new MatchSheet
        {
            TouchdownsDomicile = 0, TouchdownsExterieur = 0,
            GainsDomicile = 0, GainsExterieur = 0
        };
        await svc.SaisirFeuilleMatchAsync(match.Id, feuille, [], saisiPar.Id);

        await using var db2 = _factory.CreateContext();
        var m = await db2.Matches.FindAsync(match.Id);
        Assert.Equal(MatchStatus.FeuilleEnSaisie, m!.Statut);
    }

    // ─── Clôture SANS commissaire ─────────────────────────────────────────────
    //
    // La validation d'un match par un commissaire a été retirée
    // (ValiderFeuilleAsync, GetMatchsEnAttenteValidationAsync et la page
    // /matchs/{id}/validation). Ce test remplace les trois tests supprimés et
    // prouve que le cycle complet aboutit tout seul :
    //   saisie coach A → confirmation coach B → après-match des deux → Termine
    // Ne pas confondre ConfirmerFeuilleCoachAsync (l'adversaire confirme la
    // saisie — CONSERVÉ) avec l'ancienne validation commissaire (SUPPRIMÉE).

    [Fact]
    public async Task CycleComplet_SeCloutureSansAucuneInterventionCommissaire()
    {
        var (dom, ext, _, _, match, _) = await SetupMatchContextAsync();
        await using var db = _factory.CreateContext();
        var svc = CreateService(db);

        var coachDom = (await db.Teams.FindAsync(dom.Id))!.CoachId!;
        var coachExt = (await db.Teams.FindAsync(ext.Id))!.CoachId!;

        // 1. le coach domicile saisit
        await svc.SaisirFeuilleMatchAsync(match.Id, new MatchSheet
        {
            TouchdownsDomicile = 2, TouchdownsExterieur = 1,
            GainsDomicile = 0, GainsExterieur = 0
        }, [], coachDom);

        await using (var v1 = _factory.CreateContext())
            Assert.Equal(MatchStatus.FeuilleEnSaisie, (await v1.Matches.FindAsync(match.Id))!.Statut);

        // 2. l'adversaire confirme (circuit du mail « Feuille à confirmer »)
        await svc.ConfirmerFeuilleCoachAsync(match.Id, coachExt);

        await using (var v2 = _factory.CreateContext())
            Assert.Equal(MatchStatus.ValidationCompetences, (await v2.Matches.FindAsync(match.Id))!.Statut);

        // 3. les deux coaches valident leur après-match → clôture automatique
        var teamSvc = new TeamService(db, NullLogger<TeamService>.Instance);
        await svc.ValiderApresMatchCoachAsync(match.Id, dom.Id, [], [], 0, teamSvc);

        await using (var v3 = _factory.CreateContext())
            Assert.Equal(MatchStatus.ValidationCompetences, (await v3.Matches.FindAsync(match.Id))!.Statut);

        await svc.ValiderApresMatchCoachAsync(match.Id, ext.Id, [], [], 0, teamSvc);

        await using var final = _factory.CreateContext();
        var m = await final.Matches.FindAsync(match.Id);
        Assert.Equal(MatchStatus.Termine, m!.Statut);

        // et personne n'a « validé » quoi que ce soit en tant que commissaire
        var f = await final.MatchSheets.FirstAsync(s => s.MatchId == match.Id);
        Assert.False(f.ValideParCommissaire);
    }

    // ─── CalculerPSP (méthode statique publique, gameType-aware) ─────────────

    [Fact]
    public void CalculerPSP_BloodBowl_TouchdownDonne3Points()
    {
        var record = new MatchPlayerRecord { Touchdowns = 2 };
        var psp = MatchService.CalculerPSPPublic(record, GameType.BloodBowl);
        Assert.Equal(6, psp);
    }

    [Fact]
    public void CalculerPSP_DungeonBowl_TouchdownDonne5Points()
    {
        var record = new MatchPlayerRecord { Touchdowns = 2 };
        var psp = MatchService.CalculerPSPPublic(record, GameType.DungeonBowl);
        Assert.Equal(10, psp);
    }

    [Fact]
    public void CalculerPSP_TousLesEvenementsCombines_BloodBowl()
    {
        var record = new MatchPlayerRecord
        {
            Touchdowns = 1,          // 3 PSP
            Passes = 2,              // 2 PSP
            Interceptions = 1,       // 2 PSP
            EliminationsInfligees = 2, // 4 PSP
            EstMVP = true            // 4 PSP
        };
        var psp = MatchService.CalculerPSPPublic(record, GameType.BloodBowl);
        Assert.Equal(15, psp);
    }
}
