using BolDeSangManager.Data;
using BolDeSangManager.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace BolDeSangManager.Services;

/// <summary>
/// Gestes réservés au COMMISSAIRE sur une équipe de sa ligue : choisir la
/// divinité (« Favori de… ») et corriger les PSP d'un joueur.
///
/// Ces deux commandes vivaient dans <see cref="TeamService"/> sans aucune
/// vérification de l'appelant : seul l'écran filtrait. Elles sont ici, avec le
/// contrôle fait par le service lui-même — l'écran propose, le service fait
/// autorité.
///
/// « Commissaire de la ligue » = son créateur (<c>League.CommissaireId</c>), un
/// coach promu, un grand commissaire ou un admin. ⚠️ Le créateur est testé à
/// part : <c>PeutGererLigueAsync</c> ne regarde pas <c>CommissaireId</c>.
/// La fiche d'équipe utilise le MÊME prédicat (<see cref="EstCommissaireDeAsync"/>)
/// pour afficher ses contrôles.
/// </summary>
public class CommissaireEquipeService(
    ApplicationDbContext db,
    IAuthorizationService auth,
    TeamService teamService,
    ILogger<CommissaireEquipeService> logger)
{
    public const string MessageRefus =
        "Seul un commissaire de la ligue peut faire cette action.";

    /// <summary>Vrai si <paramref name="userId"/> est commissaire de la ligue de cette équipe.</summary>
    public async Task<bool> EstCommissaireDeAsync(string userId, int teamId)
    {
        if (string.IsNullOrEmpty(userId)) return false;

        var ligue = await db.Teams
            .Where(t => t.Id == teamId)
            .Select(t => new { t.LeagueId, t.League.CommissaireId })
            .FirstOrDefaultAsync();
        if (ligue is null) return false;

        return ligue.CommissaireId == userId
            || await auth.PeutGererLigueAsync(userId, ligue.LeagueId);
    }

    private async Task ExigerCommissaireAsync(string userId, int teamId)
    {
        if (!await EstCommissaireDeAsync(userId, teamId))
            throw new InvalidOperationException(MessageRefus);
    }

    /// <summary>
    /// Enregistre la divinité d'une équipe.
    /// </summary>
    /// <param name="divinite">
    /// Doit appartenir aux options de la race. Chaîne vide = effacer le choix.
    /// Validé ICI : une valeur postée depuis un écran n'est jamais digne de foi.
    /// </param>
    public async Task DefinirDiviniteAsync(int teamId, string userId, string divinite)
    {
        var equipe = await db.Teams.FirstOrDefaultAsync(t => t.Id == teamId)
            ?? throw new InvalidOperationException("Équipe introuvable.");

        await ExigerCommissaireAsync(userId, teamId);

        if (string.IsNullOrWhiteSpace(divinite))
        {
            equipe.DiviniteChoisie = string.Empty;
            await db.SaveChangesAsync();
            return;
        }

        var options = await teamService.GetOptionsDiviniteAsync(equipe.TeamTypeId);
        if (options.Count == 0)
            throw new InvalidOperationException(
                "Cette équipe n'a pas la règle spéciale « Favori de… » : aucune divinité ne peut lui être attribuée.");

        var choisie = options.FirstOrDefault(o => o.Equals(divinite.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"« {divinite} » ne fait pas partie des divinités autorisées pour cette race ({string.Join(", ", options)}).");

        // On enregistre la forme canonique de la liste, pas la saisie brute.
        equipe.DiviniteChoisie = choisie;
        await db.SaveChangesAsync();
        logger.LogInformation("Divinité définie pour l'équipe id={TeamId} par {UserId} : {Divinite}",
            teamId, userId, choisie);
    }

    /// <summary>
    /// Corrige à la main les PSP d'un joueur (R4). La correction est
    /// journalisée dans <see cref="PspCorrection"/> pour rester auditable
    /// auprès des coaches.
    /// </summary>
    public async Task CorrigerPspAsync(int joueurId, string userId, int nouvelleValeur, string motif)
    {
        var joueur = await db.TeamPlayers.FirstOrDefaultAsync(j => j.Id == joueurId)
            ?? throw new InvalidOperationException("Joueur introuvable");

        await ExigerCommissaireAsync(userId, joueur.TeamId);

        if (nouvelleValeur < 0)
            throw new InvalidOperationException("Les PSP ne peuvent pas être négatifs.");

        if (string.IsNullOrWhiteSpace(motif))
            throw new InvalidOperationException("Un motif est requis pour corriger les PSP d'un joueur.");

        var ancienne = joueur.PointsStarPlayer;
        if (ancienne == nouvelleValeur) return;

        joueur.PointsStarPlayer = nouvelleValeur;
        db.PspCorrections.Add(new PspCorrection
        {
            TeamPlayerId   = joueurId,
            AncienneValeur = ancienne,
            NouvelleValeur = nouvelleValeur,
            Motif          = motif.Trim(),
            CorrigeParId   = userId
        });
        await db.SaveChangesAsync();

        logger.LogInformation(
            "PSP corrigés par commissaire {Commissaire} : joueur id={JoueurId} {Ancienne} → {Nouvelle} ({Motif})",
            userId, joueurId, ancienne, nouvelleValeur, motif);
    }
}
