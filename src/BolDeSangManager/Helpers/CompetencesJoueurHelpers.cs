using BolDeSangManager.Data.Models;

namespace BolDeSangManager.Helpers;

/// <summary>
/// Compétences qu'un joueur POSSÈDE : celles de son poste (départ, lues via
/// <c>PlayerPosition.CompetencesDepart</c>) puis celles acquises
/// (<c>TeamPlayerSkill.EstCompetenceDepart = false</c>). Une seule lecture pour
/// la fiche d'équipe, la feuille et le rappel « Déjà : » de l'après-match, qui
/// n'affichait que les acquises.
/// </summary>
public static class CompetencesJoueurHelpers
{
    public static List<Skill> Possedees(TeamPlayer j)
    {
        var depart = (j.PlayerPosition?.CompetencesDepart.Select(c => c.Skill) ?? [])
            .Where(s => s is not null).Cast<Skill>().ToList();
        var dejaVues = depart.Select(s => s.Id).ToHashSet();
        var acquises = j.Competences
            .Where(c => !c.EstCompetenceDepart && c.Skill is not null && dejaVues.Add(c.Skill.Id))
            .Select(c => c.Skill);
        return [.. depart, .. acquises];
    }
}
