using BolDeSangManager.Data.Models;
using BolDeSangManager.Helpers;
using Xunit;

namespace BolDeSangManager.Tests;

/// <summary>
/// Les compétences qu'un joueur POSSÈDE = celles de son poste (départ) + celles
/// acquises. Le rappel « Déjà : » de l'après-match n'affichait que les acquises :
/// un Blitzer sans progression s'y affichait « aucune compétence ».
/// </summary>
public class CompetencesJoueurHelpersTests
{
    static readonly Skill Blocage = new() { Id = 1, Nom = "Blocage" };
    static readonly Skill Esquive = new() { Id = 2, Nom = "Esquive" };
    static readonly Skill Frenesie = new() { Id = 3, Nom = "Frénésie" };

    static TeamPlayer Joueur(Skill[] depart, params (Skill s, bool depart)[] lignes) => new()
    {
        PlayerPosition = new PlayerPosition
        {
            Nom = "Blitzer",
            CompetencesDepart = depart.Select(s => new PlayerPositionSkill { SkillId = s.Id, Skill = s }).ToList(),
        },
        Competences = lignes.Select(l => new TeamPlayerSkill
            { SkillId = l.s.Id, Skill = l.s, EstCompetenceDepart = l.depart }).ToList(),
    };

    [Fact]
    public void SansProgression_RendLesCompetencesDuPoste()
    {
        var noms = CompetencesJoueurHelpers.Possedees(Joueur([Blocage])).Select(s => s.Nom);
        Assert.Equal(["Blocage"], noms);
    }

    [Fact]
    public void DepartPuisAcquises_DansCetOrdre()
    {
        var j = Joueur([Blocage, Esquive], (Frenesie, false));
        var noms = CompetencesJoueurHelpers.Possedees(j).Select(s => s.Nom);
        Assert.Equal(["Blocage", "Esquive", "Frénésie"], noms);
    }

    [Fact]
    public void LigneDeDepartCopieeSurLeJoueur_NestPasDoublee()
    {
        // Selon le chargeur, les lignes EstCompetenceDepart du joueur peuvent être
        // chargées en plus du poste : la compétence ne doit apparaître qu'une fois.
        var j = Joueur([Blocage], (Blocage, true), (Frenesie, false));
        var noms = CompetencesJoueurHelpers.Possedees(j).Select(s => s.Nom);
        Assert.Equal(["Blocage", "Frénésie"], noms);
    }
}
