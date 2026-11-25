using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

namespace BolDeSangManager.Tests;

/// <summary>
/// Toute page de l'application exige une connexion, sauf une liste EXPLICITE
/// de pages publiques. Une page oubliée (sans <c>[Authorize]</c>) était
/// consultable sans compte : /ligues, la fiche de ligue, son calendrier et
/// les fiches d'équipe l'ont été. Ce test fait échouer toute nouvelle page
/// qui naîtrait ouverte au public sans qu'on l'ait décidé.
/// </summary>
public class PagesAuthorizeTests
{
    /// <summary>Pages volontairement publiques : parcours non connecté et pages techniques.</summary>
    private static readonly HashSet<string> PagesPubliques =
    [
        "/a-propos",
        "/Error",
        "/Account/AccessDenied",
        "/Account/ConfirmEmailChange",
        "/Account/ConfirmEmail",
        "/Account/ExternalLogin",
        "/Account/ForgotPassword",
        "/Account/ForgotPasswordConfirmation",
        "/Account/InvalidPasswordReset",
        "/Account/InvalidUser",
        "/Account/Lockout",
        "/Account/Login",
        "/Account/Register",
        "/Account/RegisterConfirmation",
        "/Account/ResendEmailConfirmation",
        "/Account/ResetPassword",
        "/Account/ResetPasswordConfirmation",
    ];

    private static IEnumerable<(Type type, string route)> Pages() =>
        typeof(BolDeSangManager.Services.TeamService).Assembly.GetTypes()
            .Where(t => typeof(IComponent).IsAssignableFrom(t))
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>().Select(r => (t, r.Template)));

    [Fact]
    public void ToutePageNonPublique_ExigeUneConnexion()
    {
        var ouvertes = Pages()
            .Where(p => !PagesPubliques.Contains(p.route))
            .Where(p => p.type.GetCustomAttribute<AuthorizeAttribute>(inherit: true) is null
                        || p.type.GetCustomAttribute<AllowAnonymousAttribute>(inherit: true) is not null)
            .Select(p => $"{p.route} ({p.type.Name})")
            .ToList();

        Assert.True(ouvertes.Count == 0,
            "Pages accessibles sans connexion : " + string.Join(", ", ouvertes));
    }

    /// <summary>Garde-fou du test lui-même : il voit bien les pages, dont celles d'Identity.</summary>
    [Fact]
    public void LeTestVoitLesPages()
    {
        var routes = Pages().Select(p => p.route).ToHashSet();
        Assert.Contains("/ligues", routes);
        Assert.Contains("/equipes/{Id:int}", routes);
        Assert.Contains("/Account/Login", routes);
    }
}
