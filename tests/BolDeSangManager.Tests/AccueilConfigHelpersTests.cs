using BolDeSangManager.Helpers;
using Xunit;

namespace BolDeSangManager.Tests;

/// <summary>
/// Fusion config membre ↔ catalogue des blocs de l'accueil (#27 lot 2).
/// Pur et déterministe : garantit l'ordre, la visibilité, la tolérance aux
/// données anciennes/illisibles et l'apparition des blocs nouvellement livrés.
/// </summary>
public class AccueilConfigHelpersTests
{
    private static readonly string[] OrdreDefaut =
        ["calendrier", "mesMatchs", "derniersMatchs", "ligues", "mesEquipes"];

    private static AccueilConfigHelpers.Reglage R(string cle, bool visible) => new(cle, "", visible);

    [Fact]
    public void Fusionner_ConfigNulle_CatalogueCompletVisibleDansLOrdre()
    {
        var r = AccueilConfigHelpers.Fusionner(null);
        Assert.Equal(OrdreDefaut, r.Select(x => x.Cle).ToArray());
        Assert.All(r, x => Assert.True(x.Visible));
    }

    [Fact]
    public void Fusionner_JsonIllisible_RetombeSurLeDefaut()
    {
        var r = AccueilConfigHelpers.Fusionner("pas du json {{{");
        Assert.Equal(OrdreDefaut, r.Select(x => x.Cle).ToArray());
    }

    [Fact]
    public void Fusionner_RespecteOrdreEtVisibiliteEnregistres()
    {
        var cfg = AccueilConfigHelpers.Serialiser(
        [
            R("mesEquipes", true), R("calendrier", false), R("mesMatchs", true),
            R("derniersMatchs", true), R("ligues", true),
        ]);

        var r = AccueilConfigHelpers.Fusionner(cfg);

        Assert.Equal(["mesEquipes", "calendrier", "mesMatchs", "derniersMatchs", "ligues"],
                     r.Select(x => x.Cle).ToArray());
        Assert.False(r.Single(x => x.Cle == "calendrier").Visible);
        // Le libellé vient du catalogue (code), jamais du stockage.
        Assert.Equal("Calendrier", r.Single(x => x.Cle == "calendrier").Nom);
    }

    [Fact]
    public void Fusionner_BlocAbsentDeLaConfig_AjouteVisibleALaFin()
    {
        // Config partielle (comme une config ancienne à qui on a livré de
        // nouveaux blocs) : les manquants arrivent à la fin, visibles.
        var cfg = AccueilConfigHelpers.Serialiser([R("ligues", false), R("mesMatchs", true)]);

        var r = AccueilConfigHelpers.Fusionner(cfg);

        Assert.Equal(["ligues", "mesMatchs", "calendrier", "derniersMatchs", "mesEquipes"],
                     r.Select(x => x.Cle).ToArray());
        Assert.False(r[0].Visible);                          // visibilité conservée
        Assert.All(r.Skip(2), x => Assert.True(x.Visible));  // ajoutés = visibles
    }

    [Fact]
    public void Fusionner_CleInconnue_Ignoree()
    {
        var cfg = "[{\"Cle\":\"bloc_supprime\",\"Visible\":true},{\"Cle\":\"calendrier\",\"Visible\":false}]";

        var r = AccueilConfigHelpers.Fusionner(cfg);

        Assert.DoesNotContain("bloc_supprime", r.Select(x => x.Cle));
        Assert.Equal(OrdreDefaut.Length, r.Count);
        Assert.False(r.Single(x => x.Cle == "calendrier").Visible);
    }

    [Fact]
    public void SerialiserPuisFusionner_PreserveOrdreEtVisibilite()
    {
        var depart = AccueilConfigHelpers.Fusionner(null);
        depart.Reverse();
        depart[0] = depart[0] with { Visible = false };

        var r = AccueilConfigHelpers.Fusionner(AccueilConfigHelpers.Serialiser(depart));

        Assert.Equal(depart.Select(x => x.Cle).ToArray(), r.Select(x => x.Cle).ToArray());
        Assert.Equal(depart.Select(x => x.Visible).ToArray(), r.Select(x => x.Visible).ToArray());
    }
}
