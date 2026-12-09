using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Services;
using BolDeSangManager.Tests.Helpers;

namespace BolDeSangManager.Tests;

/// <summary>Mémorisation du mode de saisie (cartes / tableau) d'une feuille de match.</summary>
public class PreferencesMembreTests : IDisposable
{
    private readonly TestDbFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private string CreerMembre()
    {
        using var db = _factory.CreateContext();
        var u = new ApplicationUser { UserName = "m@test.fr", Email = "m@test.fr", PseudoCoach = "M" };
        db.Users.Add(u);
        db.SaveChanges();
        return u.Id;
    }

    [Fact]
    public async Task Jamais_choisi_donne_les_cartes()
    {
        var id = CreerMembre();
        using var db = _factory.CreateContext();
        Assert.Equal(ModeSaisieFeuille.Cartes, await new PreferencesMembreService(db).GetModeSaisieFeuilleAsync(id));
    }

    [Fact]
    public async Task Le_dernier_mode_choisi_est_relu()
    {
        var id = CreerMembre();
        using (var db = _factory.CreateContext())
            await new PreferencesMembreService(db).SetModeSaisieFeuilleAsync(id, ModeSaisieFeuille.Tableau);

        using (var db = _factory.CreateContext())
            Assert.Equal(ModeSaisieFeuille.Tableau, await new PreferencesMembreService(db).GetModeSaisieFeuilleAsync(id));

        using (var db = _factory.CreateContext())
            await new PreferencesMembreService(db).SetModeSaisieFeuilleAsync(id, ModeSaisieFeuille.Cartes);

        using (var db = _factory.CreateContext())
            Assert.Equal(ModeSaisieFeuille.Cartes, await new PreferencesMembreService(db).GetModeSaisieFeuilleAsync(id));
    }

    [Fact]
    public async Task Membre_inconnu_ne_leve_pas()
    {
        using var db = _factory.CreateContext();
        var svc = new PreferencesMembreService(db);
        await svc.SetModeSaisieFeuilleAsync("inconnu", ModeSaisieFeuille.Tableau);
        Assert.Equal(ModeSaisieFeuille.Cartes, await svc.GetModeSaisieFeuilleAsync("inconnu"));
    }

    [Fact]
    public void Valeurs_persistees_figees() // enum stocké en int
    {
        Assert.Equal(0, (int)ModeSaisieFeuille.Cartes);
        Assert.Equal(1, (int)ModeSaisieFeuille.Tableau);
    }
}
