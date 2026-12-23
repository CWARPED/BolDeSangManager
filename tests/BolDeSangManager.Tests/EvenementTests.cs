using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BolDeSangManager.Tests;

/// <summary>Évènements de l'association au calendrier général (#27).</summary>
public class EvenementTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static EvenementService Svc(ApplicationDbContext db, bool gestionnaire = true) =>
        new(db, new AutorisationFactice(editerDonnees: gestionnaire), NullLogger<EvenementService>.Instance);

    private static EvenementAsso Evt(string titre, DateTime date, bool chaqueAnnee = false,
        TypeEvenement type = TypeEvenement.Tournoi, TimeSpan? heure = null) =>
        new() { Titre = titre, Date = date, ChaqueAnnee = chaqueAnnee, Type = type, Heure = heure };

    /// <summary>Persisté en int : l'ordre ne doit jamais bouger.</summary>
    [Fact]
    public void TypeEvenement_GardeSesEntiers()
    {
        Assert.Equal(0, (int)TypeEvenement.Tournoi);
        Assert.Equal(1, (int)TypeEvenement.Rencontre);
        Assert.Equal(2, (int)TypeEvenement.Anniversaire);
        Assert.Equal(3, (int)TypeEvenement.Autre);
    }

    [Fact]
    public void Occurrences_EvenementSimple_SeulementDansLaFenetre()
    {
        var e = Evt("Tournoi", new DateTime(2027, 3, 14));
        Assert.Single(EvenementService.Occurrences([e], new DateTime(2027, 3, 1), new DateTime(2027, 3, 31)));
        Assert.Single(EvenementService.Occurrences([e], new DateTime(2027, 3, 14), new DateTime(2027, 3, 14))); // bornes incluses
        Assert.Empty(EvenementService.Occurrences([e], new DateTime(2027, 4, 1), new DateTime(2027, 4, 30)));
        Assert.Empty(EvenementService.Occurrences([e], new DateTime(2028, 3, 1), new DateTime(2028, 3, 31)));   // pas annuel
    }

    [Fact]
    public void Occurrences_Annuel_RevientChaqueAnnee_MaisPasAvantSaDateDOrigine()
    {
        var e = Evt("Anniversaire de Dav", new DateTime(2027, 6, 2), chaqueAnnee: true);

        var en2029 = EvenementService.Occurrences([e], new DateTime(2029, 6, 1), new DateTime(2029, 6, 30));
        Assert.Equal(new DateTime(2029, 6, 2), Assert.Single(en2029).Jour);

        Assert.Empty(EvenementService.Occurrences([e], new DateTime(2026, 6, 1), new DateTime(2026, 6, 30)));
    }

    /// <summary>La grille de janvier déborde sur décembre : la fenêtre couvre deux années.</summary>
    [Fact]
    public void Occurrences_Annuel_FenetreACheValSurDeuxAnnees()
    {
        var e = Evt("Réveillon", new DateTime(2026, 12, 31), chaqueAnnee: true);
        var o = EvenementService.Occurrences([e], new DateTime(2027, 12, 27), new DateTime(2028, 2, 6));
        Assert.Equal(new DateTime(2027, 12, 31), Assert.Single(o).Jour);
    }

    [Fact]
    public void Occurrences_29Fevrier_TombeLe28_LesAnneesNonBissextiles()
    {
        var e = Evt("Né un 29 février", new DateTime(2028, 2, 29), chaqueAnnee: true);
        var o = EvenementService.Occurrences([e], new DateTime(2029, 2, 1), new DateTime(2029, 2, 28));
        Assert.Equal(new DateTime(2029, 2, 28), Assert.Single(o).Jour);
    }

    [Fact]
    public void Occurrences_TrieesParJourPuisHeure()
    {
        var soir = Evt("Soir", new DateTime(2027, 5, 1), heure: TimeSpan.FromHours(20));
        var matin = Evt("Matin", new DateTime(2027, 5, 1), heure: TimeSpan.FromHours(9));
        var veille = Evt("Veille", new DateTime(2027, 4, 30));

        var o = EvenementService.Occurrences([soir, matin, veille], new DateTime(2027, 4, 1), new DateTime(2027, 5, 31));
        Assert.Equal(["Veille", "Matin", "Soir"], o.Select(x => x.Evenement.Titre));
    }

    [Fact]
    public async Task Enregistrer_Cree_PuisModifie_EtLaLectureLeRetrouve()
    {
        int id;
        using (var db = _factory.CreateContext())
            id = (await Svc(db).EnregistrerAsync("gc", Evt("  Tournoi de Noël  ", new DateTime(2027, 12, 18, 15, 30, 0)))).Id;

        using (var db = _factory.CreateContext())
        {
            var e = await db.EvenementsAsso.SingleAsync();
            Assert.Equal("Tournoi de Noël", e.Titre);
            Assert.Equal(new DateTime(2027, 12, 18), e.Date);          // jour seul
            Assert.Equal("gc", e.CreeParId);

            e.Titre = "Tournoi d'hiver"; e.Lieu = "  Wargame Spirit ";
            await Svc(db).EnregistrerAsync("gc", new EvenementAsso
                { Id = id, Titre = e.Titre, Date = e.Date, Lieu = e.Lieu, Type = TypeEvenement.Tournoi });
        }

        using (var db = _factory.CreateContext())
        {
            var o = Assert.Single(await Svc(db).GetEntreAsync(new DateTime(2027, 12, 1), new DateTime(2027, 12, 31)));
            Assert.Equal("Tournoi d'hiver", o.Evenement.Titre);
            Assert.Equal("Wargame Spirit", o.Evenement.Lieu);
            Assert.Equal(1, await db.EvenementsAsso.CountAsync());
        }
    }

    [Fact]
    public async Task Enregistrer_ParUnSimpleCoach_EstRefuse()
    {
        using var db = _factory.CreateContext();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(db, gestionnaire: false).EnregistrerAsync("coach", Evt("Pirate", new DateTime(2027, 1, 1))));
        Assert.Equal(EvenementService.MessageRefus, ex.Message);
        Assert.Empty(await db.EvenementsAsso.ToListAsync());
    }

    [Fact]
    public async Task Supprimer_ParUnSimpleCoach_EstRefuse_ParUnGestionnaire_Passe()
    {
        int id;
        using (var db = _factory.CreateContext())
            id = (await Svc(db).EnregistrerAsync("gc", Evt("Tournoi", new DateTime(2027, 1, 1)))).Id;

        using (var db = _factory.CreateContext())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(db, gestionnaire: false).SupprimerAsync("coach", id));
            Assert.Equal(1, await db.EvenementsAsso.CountAsync());
            await Svc(db).SupprimerAsync("gc", id);
            Assert.Equal(0, await db.EvenementsAsso.CountAsync());
        }
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("")]
    public async Task Enregistrer_SansTitre_EstRefuse(string titre)
    {
        using var db = _factory.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(db).EnregistrerAsync("gc", Evt(titre, new DateTime(2027, 1, 1))));
    }
}
