using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;

namespace BolDeSangManager.Components.Account;

internal sealed class IdentityRedirectManager(NavigationManager navigationManager)
{
    public const string StatusCookieName = "Identity.StatusMessage";

    private static readonly CookieBuilder StatusCookieBuilder = new()
    {
        SameSite = SameSiteMode.Strict,
        HttpOnly = true,
        IsEssential = true,
        MaxAge = TimeSpan.FromSeconds(5),
    };

    [DoesNotReturn]
    public void RedirectTo(string? uri)
    {
        // Jamais hors du site : voir RedirectionLocale.
        uri = RedirectionLocale.Chemin(uri, navigationManager.BaseUri);

        // During static rendering, NavigateTo throws a NavigationException which is handled by the framework as a redirect.
        // So as long as this is called from a statically rendered Identity component, the InvalidOperationException is never thrown.
        navigationManager.NavigateTo(uri);
        throw new InvalidOperationException($"{nameof(IdentityRedirectManager)} can only be used during static rendering.");
    }

    [DoesNotReturn]
    public void RedirectTo(string uri, Dictionary<string, object?> queryParameters)
    {
        var uriWithoutQuery = navigationManager.ToAbsoluteUri(uri).GetLeftPart(UriPartial.Path);
        var newUri = navigationManager.GetUriWithQueryParameters(uriWithoutQuery, queryParameters);
        RedirectTo(newUri);
    }

    [DoesNotReturn]
    public void RedirectToWithStatus(string uri, string message, HttpContext context)
    {
        context.Response.Cookies.Append(StatusCookieName, message, StatusCookieBuilder.Build(context));
        RedirectTo(uri);
    }

    private string CurrentPath => navigationManager.ToAbsoluteUri(navigationManager.Uri).GetLeftPart(UriPartial.Path);

    [DoesNotReturn]
    public void RedirectToCurrentPage() => RedirectTo(CurrentPath);

    [DoesNotReturn]
    public void RedirectToCurrentPageWithStatus(string message, HttpContext context)
        => RedirectToWithStatus(CurrentPath, message, context);
}

/// <summary>
/// Garde contre la redirection ouverte (ReturnUrl après connexion). Le code
/// d'origine du squelette Identity acceptait <c>//evil.com</c> : c'est une URL
/// relative « bien formée », que le navigateur résout pourtant vers un autre
/// site. Un lien piégé ouvrait la vraie page de connexion puis envoyait la
/// victime, une fois connectée, sur une copie du site.
/// </summary>
public static class RedirectionLocale
{
    /// <summary>
    /// Chemin interne au site pour <paramref name="uri"/> ; tout ce qui sort du
    /// site (autre hôte, schéma, chemin « réseau » //, antislash, caractère de
    /// contrôle que le navigateur ignorerait) ramène à l'accueil.
    /// </summary>
    public static string Chemin(string? uri, string baseUri)
    {
        uri ??= "";
        if (uri.Length == 0) return "";
        if (uri.Any(char.IsControl)) return "/";
        if (uri.StartsWith("//") || uri.StartsWith("/\\") || uri.StartsWith("\\")) return "/";

        // « x:… » avant tout / ? # = un schéma (javascript:, data:…), pas un chemin.
        var debut = uri.IndexOfAny(['/', '?', '#']);
        var aUnSchema = uri[..(debut < 0 ? uri.Length : debut)].Contains(':');
        if (Uri.IsWellFormedUriString(uri, UriKind.Relative) && !aUnSchema)
            return uri;

        // Absolue : acceptée seulement sur NOTRE adresse, ramenée en relatif.
        return uri.StartsWith(baseUri, StringComparison.OrdinalIgnoreCase) && baseUri.EndsWith('/')
            ? uri[baseUri.Length..]
            : "/";
    }
}
