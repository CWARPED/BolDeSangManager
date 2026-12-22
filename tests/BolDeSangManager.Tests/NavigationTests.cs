using System.Reflection;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Helpers;
using BolDeSangManager.Services;
using Microsoft.AspNetCore.Components;

namespace BolDeSangManager.Tests;

/// <summary>
/// Garde-fous du tour d'ergonomie : ce que « Mes matchs » met en avant, et les
/// adresses que le menu et les anciens favoris doivent continuer à servir.
/// </summary>
public class NavigationTests
{
    [Theory]
    [InlineData(MatchStatus.Programme, true)]
    [InlineData(MatchStatus.AJouer, true)]
    [InlineData(MatchStatus.FeuilleEnSaisie, true)]
    [InlineData(MatchStatus.ValidationCompetences, true)] // après-match : le coach a encore à faire
    [InlineData(MatchStatus.Termine, false)]
    [InlineData(MatchStatus.Concede, false)]
    public void MatchResteAFaire_TantQuIlNestNiTermineNiConcede(MatchStatus statut, bool attendu) =>
        Assert.Equal(attendu, DisplayHelpers.MatchResteAFaire(statut));

    [Theory]
    [InlineData("/equipes")]            // entrée « Mes équipes » du menu
    [InlineData("/equipes/ma-feuille")] // ancienne page : favoris et vieux liens
    [InlineData("/matchs/joues")]       // entrée « Résultats » du menu
    public void RouteDuMenuOuDUnAncienLien_EstToujoursServie(string route)
    {
        var routes = typeof(TeamService).Assembly.GetTypes()
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>())
            .Select(r => r.Template);

        Assert.Contains(route, routes);
    }
}
