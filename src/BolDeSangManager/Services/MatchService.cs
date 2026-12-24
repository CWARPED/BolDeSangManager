using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Helpers;
using Microsoft.EntityFrameworkCore;

namespace BolDeSangManager.Services;

/// <param name="notifications">
/// Diffusion temps réel aux écrans de match ouverts. Optionnel : les tests
/// unitaires instancient le service sans lui, et une notification manquante ne
/// doit jamais faire échouer une opération métier.
/// </param>
public class MatchService(
    ApplicationDbContext db,
    ILogger<MatchService> logger,
    GmailEmailSender emailSender,
    SettingsService settings,
    LeagueNotificationService? notifications = null)
{
    /// <summary>
    /// Prévient les écrans ouverts qu'un match vient de changer. Appelé APRÈS
    /// le SaveChanges : on ne diffuse que des faits déjà en base.
    /// </summary>
    private Task NotifierMatchAsync(int matchId) =>
        notifications?.NotifierMatchAsync(matchId) ?? Task.CompletedTask;

    /// <summary>
    /// Lit un match en ignorant le cache de suivi EF.
    ///
    /// ⚠️ Indispensable au rafraîchissement temps réel : le DbContext est scopé
    /// au circuit Blazor, donc à l'onglet, et il vit aussi longtemps que la
    /// page. Sans ce vidage EF rend l'instance chargée à l'ouverture, et
    /// l'écran se « rafraîchit » sur des données périmées.
    /// </summary>
    public async Task<Match?> GetMatchFraisAsync(int matchId)
    {
        db.ChangeTracker.Clear();
        return await GetMatchAsync(matchId);
    }

    /// <summary>Statuts d'un match dont le score est confirmé par les deux coachs.</summary>
    static readonly MatchStatus[] StatutsJoues =
        [MatchStatus.ValidationCompetences, MatchStatus.Termine, MatchStatus.Concede];

    IQueryable<Match> MatchsJoues(int? ligueId) =>
        db.Matches.Where(m => StatutsJoues.Contains(m.Statut) && m.Feuille != null && m.Division != null
                              && (ligueId == null || m.Division.LeagueId == ligueId));

    /// <summary>
    /// « Derniers matchs joués » : toutes ligues (ou une seule), score confirmé
    /// par les deux coachs (l'après-match peut être en cours), du plus récent au
    /// plus ancien (<c>DateJouee</c> = saisie de la feuille). Résumé par joueur
    /// et par équipe : marqueurs, éliminations, blessures subies dans CE
    /// match, JPV. Les actions à zéro sont omises.
    /// </summary>
    public async Task<List<ResumeMatch>> GetMatchsJouesAsync(int? ligueId = null, int skip = 0, int take = 3)
    {
        var matchs = await MatchsJoues(ligueId)
            .OrderByDescending(m => m.DateJouee).ThenByDescending(m => m.Id)
            .Skip(skip).Take(take)
            .Include(m => m.Division!).ThenInclude(d => d.League)
            .Include(m => m.EquipeDomicile!).ThenInclude(e => e.Coach)
            .Include(m => m.EquipeExterieur!).ThenInclude(e => e.Coach)
            .Include(m => m.Feuille!).ThenInclude(f => f.RecordsJoueurs).ThenInclude(r => r.TeamPlayer)
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync();

        var ids = matchs.Select(m => m.Id).ToList();
        var blessures = await db.PlayerInjuries
            .Where(b => b.MatchId != null && ids.Contains(b.MatchId.Value))
            .Include(b => b.TeamPlayer)
            .AsNoTracking()
            .ToListAsync();

        return matchs.Select(m =>
        {
            var duMatch = blessures.Where(b => b.MatchId == m.Id).ToList();
            ResumeCote Cote(bool domicile)
            {
                var equipe = domicile ? m.EquipeDomicile : m.EquipeExterieur;
                var lignes = m.Feuille!.RecordsJoueurs
                    .Where(r => r.EstCoteDomicile == domicile && r.TeamPlayer is not null)
                    .OrderBy(r => r.TeamPlayer.Numero).ToList();
                List<ActionJoueur> Actions(Func<MatchPlayerRecord, int> n) =>
                    [.. lignes.Where(r => n(r) > 0).OrderByDescending(n).Select(r => new ActionJoueur(r.TeamPlayer.Nom, n(r)))];
                return new ResumeCote(
                    equipe.Id, equipe.Nom, DisplayHelpers.NomCoach(equipe.Coach),
                    domicile ? m.Feuille.TouchdownsDomicile : m.Feuille.TouchdownsExterieur,
                    Actions(r => r.Touchdowns),
                    Actions(r => r.EliminationsInfligees),
                    [.. duMatch.Where(b => b.TeamPlayer.TeamId == equipe.Id)
                        .OrderBy(b => b.TeamPlayer.Numero).ThenBy(b => b.Id)
                        .Select(b => new BlessureJoueur(b.TeamPlayer.Nom, BlessureHelpers.Resume(b.Type, b.StatAffectee)))],
                    [.. lignes.Where(r => r.EstMVP).Select(r => r.TeamPlayer.Nom)]);
            }
            return new ResumeMatch(m.Id, m.Division!.LeagueId, m.Division.League?.Nom ?? "", m.Ronde, m.EstPlayoff,
                m.DateJouee, Cote(true), Cote(false));
        }).ToList();
    }

    /// <summary>Ligues ayant au moins un match joué (filtre de <c>/matchs/joues</c>), par nom.</summary>
    public async Task<List<(int Id, string Nom)>> GetLiguesAvecMatchsJouesAsync() =>
        (await MatchsJoues(null)
            .Select(m => new { m.Division!.LeagueId, m.Division.League!.Nom })
            .Distinct().ToListAsync())
        .OrderBy(l => l.Nom).Select(l => (l.LeagueId, l.Nom)).ToList();

    public async Task<Match?> GetMatchAsync(int matchId) =>
        await db.Matches
            .Include(m => m.EquipeDomicile).ThenInclude(e => e.Coach)
            .Include(m => m.EquipeExterieur).ThenInclude(e => e.Coach)
            .Include(m => m.EquipeDomicile).ThenInclude(e => e.TeamType)
            .Include(m => m.EquipeExterieur).ThenInclude(e => e.TeamType)
            .Include(m => m.Feuille).ThenInclude(f => f!.RecordsJoueurs).ThenInclude(r => r.TeamPlayer).ThenInclude(p => p!.PlayerPosition)
            // R7 : accès de catégorie du poste, pour filtrer les compétences à l'après-match
            .Include(m => m.Feuille).ThenInclude(f => f!.RecordsJoueurs).ThenInclude(r => r.TeamPlayer)
                .ThenInclude(p => p!.PlayerPosition).ThenInclude(pp => pp!.AccesCategories)
            // Compétences DÉJÀ possédées par le joueur : affichées à l'après-match
            // pour que le coach voie ce qu'il a avant de choisir une amélioration.
            .Include(m => m.Feuille).ThenInclude(f => f!.RecordsJoueurs).ThenInclude(r => r.TeamPlayer)
                .ThenInclude(p => p!.Competences).ThenInclude(c => c.Skill)
            // Améliorations déjà prises : elles donnent le RANG de la prochaine,
            // donc le coût en PSP proposé à l'après-match. Sans cet Include, le
            // rang vaudrait toujours 1 et le coût serait faux — sans erreur.
            .Include(m => m.Feuille).ThenInclude(f => f!.RecordsJoueurs).ThenInclude(r => r.TeamPlayer)
                .ThenInclude(p => p!.Improvements)
            // La version de règles porte le barème d'amélioration (hausses de
            // valeur et coûts PSP) : sans elle, l'écran retombe sur le barème LRB
            // par défaut au lieu de celui réglé par l'association.
            .Include(m => m.Division).ThenInclude(d => d!.League).ThenInclude(l => l!.RulesVersion)
                .ThenInclude(v => v!.PaliersAmelioration)
            .Include(m => m.Division).ThenInclude(d => d!.League).ThenInclude(l => l!.PaliersPoints)
            .FirstOrDefaultAsync(m => m.Id == matchId);

    public async Task<List<Match>> GetMatchsEquipeAsync(int teamId) =>
        await db.Matches
            .Include(m => m.EquipeDomicile).ThenInclude(e => e.Coach)
            .Include(m => m.EquipeExterieur).ThenInclude(e => e.Coach)
            .Include(m => m.Division).ThenInclude(d => d!.League)
            .Include(m => m.Feuille)
            .Where(m => m.EquipeDomicileId == teamId || m.EquipeExterieurId == teamId)
            .OrderBy(m => m.Ronde)
            .ToListAsync();

    /// <summary>
    /// Matchs de PLUSIEURS équipes en une seule requête.
    ///
    /// Les écrans transverses (accueil, « Mes matchs ») bouclaient sur les équipes
    /// du coach en appelant <see cref="GetMatchsEquipeAsync"/> à chaque tour :
    /// 15 équipes = 15 allers-retours SQL pour un seul affichage (motif N+1).
    /// Ici tout est ramené d'un coup, quel que soit le nombre d'équipes.
    /// </summary>
    public async Task<List<Match>> GetMatchsEquipesAsync(IReadOnlyCollection<int> teamIds)
    {
        if (teamIds.Count == 0) return [];

        return await db.Matches
            .Include(m => m.EquipeDomicile).ThenInclude(e => e.Coach)
            .Include(m => m.EquipeExterieur).ThenInclude(e => e.Coach)
            .Include(m => m.Division).ThenInclude(d => d!.League)
            .Include(m => m.Feuille)
            .Where(m => teamIds.Contains(m.EquipeDomicileId)
                     || teamIds.Contains(m.EquipeExterieurId))
            .OrderBy(m => m.Ronde)
            .ToListAsync();
    }

    /// <summary>
    /// Tous les matchs d'une ligue (#2) — sert à évaluer la règle du mode brouillard
    /// côté serveur, y compris sur accès direct à une page de match.
    /// </summary>
    public async Task<List<Match>> GetMatchsLigueAsync(int ligueId) =>
        await db.Matches
            .Include(m => m.EquipeDomicile).ThenInclude(e => e.Coach)
            .Include(m => m.EquipeExterieur).ThenInclude(e => e.Coach)
            .Include(m => m.Division)
            .Where(m => m.Division!.LeagueId == ligueId)
            .OrderBy(m => m.Ronde)
            .ToListAsync();

    /// <summary>
    /// Matchs de TOUTES les ligues ayant une date (programmée ou jouée) dans la
    /// fenêtre demandée — alimente le calendrier général de l'accueil (#27, #1).
    ///
    /// Lecture seule et bornée à la fenêtre affichée (un mois + débordements) :
    /// on ne charge jamais toute la base. Le filtrage par mode brouillard est
    /// fait par l'appelant (BrouillardHelpers) : ici on ramène tout, matchs à
    /// venir comme joués, puis la couche d'affichage masque ce qui doit l'être.
    /// Les bornes sont comparées aux dates stockées (UTC) ; la fenêtre est
    /// volontairement élargie d'un jour de chaque côté par l'appelant pour ne
    /// perdre aucun match en bord de grille à cause du fuseau.
    /// </summary>
    public async Task<List<Match>> GetMatchsCalendrierAsync(DateTime debutUtc, DateTime finUtc) =>
        await db.Matches
            .AsNoTracking()
            .Include(m => m.EquipeDomicile).ThenInclude(e => e.Coach)
            .Include(m => m.EquipeExterieur).ThenInclude(e => e.Coach)
            .Include(m => m.Division).ThenInclude(d => d!.League)
            .Where(m =>
                (m.DateProgrammee != null && m.DateProgrammee >= debutUtc && m.DateProgrammee < finUtc)
             || (m.DateJouee != null && m.DateJouee >= debutUtc && m.DateJouee < finUtc))
            .OrderBy(m => m.Ronde).ThenBy(m => m.Id)
            .ToListAsync();


    /// <summary>
    /// Date plancher pour programmer un match : la date du dernier match déjà
    /// programmé dans une ronde ANTÉRIEURE de la même ligue.
    ///
    /// Sert à éviter le cas signalé — poser la ronde 5 avant la ronde 4 — en
    /// faisant démarrer le calendrier au bon endroit plutôt qu'au mois courant.
    /// Renvoie null quand aucune ronde précédente n'est datée (rien à borner),
    /// et ignore les playoffs, qui suivent leur propre logique.
    /// </summary>
    public async Task<DateTime?> GetDatePlancherAsync(int matchId)
    {
        var match = await db.Matches
            .Include(m => m.Division)
            .FirstOrDefaultAsync(m => m.Id == matchId);

        if (match?.Division is null || match.EstPlayoff) return null;

        return await db.Matches
            .Where(m => m.Division!.LeagueId == match.Division.LeagueId
                        && !m.EstPlayoff
                        && m.Ronde < match.Ronde
                        && m.DateProgrammee != null)
            .MaxAsync(m => (DateTime?)m.DateProgrammee);
    }

    public const string MessageToursObligatoires =
        "Indiquez le nombre de tours joués : le barème de cette ligue en dépend.";

    /// <summary>
    /// Le nombre de tours est OBLIGATOIRE quand le barème de la ligue a des
    /// paliers (« à partir du tour N… ») : sans lui le match compterait avec les
    /// points de base, en silence. Même prédicat pour l'écran et le service.
    /// </summary>
    public static bool NombreDeToursRequis(League? ligue) => ligue?.PaliersPoints.Count > 0;

    private static void ExigerNombreDeTours(League? ligue, int? nombreDeTours)
    {
        if (NombreDeToursRequis(ligue) && nombreDeTours is not >= 1)
            throw new InvalidOperationException(MessageToursObligatoires);
    }

    /// <summary>
    /// Fixe (ou efface) la date et le lieu d'un match (#1).
    ///
    /// Saisie libre : les deux coaches concernés et les commissaires peuvent la
    /// modifier — on fait confiance à l'entente entre joueurs. L'habilitation est
    /// vérifiée ici et pas seulement masquée dans l'UI.
    /// </summary>
    /// <param name="date">Date/heure en UTC, ou null pour effacer.</param>
    public async Task ProgrammerMatchAsync(int matchId, DateTime? date, string lieu, string userId,
        bool estCommissaire = false)
    {
        var match = await db.Matches
            .Include(m => m.EquipeDomicile)
            .Include(m => m.EquipeExterieur)
            .FirstOrDefaultAsync(m => m.Id == matchId)
            ?? throw new InvalidOperationException("Match introuvable");

        var estCoach = match.EquipeDomicile?.CoachId == userId
                    || match.EquipeExterieur?.CoachId == userId;

        if (!estCoach && !estCommissaire)
            throw new UnauthorizedAccessException(
                "Seuls les deux coaches du match et les commissaires peuvent fixer la date.");

        if (match.Statut is MatchStatus.Termine or MatchStatus.Concede)
            throw new InvalidOperationException("Ce match est déjà joué : sa date ne peut plus être modifiée.");

        // Ordre des rondes : une ronde ne peut pas être posée avant une ronde
        // antérieure déjà datée. Vérifié ICI et pas seulement grisé dans le
        // calendrier, la saisie de date étant éditable au clavier.
        if (date is DateTime voulue)
        {
            var plancher = await GetDatePlancherAsync(matchId);
            if (plancher is DateTime p && voulue.Date < p.Date)
                throw new InvalidOperationException(
                    $"La ronde précédente se joue le {p.ToLocalTime():dd/MM/yyyy} : "
                    + "ce match ne peut pas être programmé avant.");
        }

        match.DateProgrammee = date;
        match.Lieu = (lieu ?? string.Empty).Trim();
        await db.SaveChangesAsync();

        logger.LogInformation("Match id={MatchId} programmé au {Date} à '{Lieu}' par {UserId}",
            matchId, date?.ToString("u") ?? "(non fixée)", match.Lieu, userId);

        await NotifierMatchAsync(matchId);
    }

    public async Task<MatchSheet> SaisirFeuilleMatchAsync(int matchId, MatchSheet feuille,
        List<MatchPlayerRecord> records, string saisiParId)
    {
        ValiderBlessures(records);

        var match = await db.Matches
            .Include(m => m.EquipeDomicile)
            .Include(m => m.EquipeExterieur)
            .Include(m => m.Division).ThenInclude(d => d!.League).ThenInclude(l => l!.PaliersPoints)
            .FirstOrDefaultAsync(m => m.Id == matchId)
            ?? throw new InvalidOperationException("Match introuvable");

        // Mode résurrection : la feuille ne porte RIEN qui modifie l'équipe.
        // Neutralisée AVANT l'enregistrement, pour qu'une correction ultérieure
        // n'ait rien à inverser (cf. ModifierFeuilleAsync).
        // Seul endroit qui lit le mode de la LIGUE : ensuite, la règle est celle
        // mémorisée sur la feuille (la ligue peut changer de mode en cours de saison).
        ExigerNombreDeTours(match.Division?.League, feuille.NombreDeTours);

        var figee = DisplayHelpers.EquipesFigees(match.Division?.League);
        feuille.SansEffetEquipe = figee;
        if (figee) NeutraliserPourResurrection(feuille, records);
        await ValiderCompetencesGagneesAsync(records, match.Division?.League?.RulesVersionId);

        feuille.MatchId = matchId;
        feuille.SaisiParId = saisiParId;
        feuille.SaisiLe = DateTime.UtcNow;

        db.MatchSheets.Add(feuille);
        await db.SaveChangesAsync();

        // XP : depuis R4 la valeur saisie par le coach fait foi. Le barème ne sert
        // que de valeur par défaut (pré-remplie côté UI) ; on ne recalcule ici que
        // si l'appelant n'a rien fourni, pour rester compatible avec d'anciens appels.
        var bareme = BaremePsp.DeLigue(match.Division?.League,
            match.Division?.League?.Game?.Type ?? GameType.BloodBowl);
        foreach (var record in records)
        {
            record.MatchSheetId = feuille.Id;
            if (!figee && record.PspGagnes <= 0)
                record.PspGagnes = bareme.Calculer(record);
            db.MatchPlayerRecords.Add(record);
        }
        await db.SaveChangesAsync();

        // Mettre à jour les stats des équipes (classement ; trésorerie et fans
        // seulement hors mode résurrection)
        await MettreAJourStatsEquipesAsync(match, feuille, records, figee);

        // Mode résurrection : l'équipe ne change pas — ni RPM purgé, ni
        // blessure appliquée, ni PSP crédité.
        if (!figee)
        {
            // Purger les « rate le prochain match » : ce match EST le prochain match
            // des deux équipes. À faire impérativement AVANT TraiterBlessuresAsync,
            // qui pose les sanctions issues de cette rencontre-ci.
            await PurgerManqueSuivantMatchAsync(match);

            // Traiter les blessures
            await TraiterBlessuresAsync(records, matchId);
            await AppliquerCompetencesGagneesAsync(records, feuille.Id);

            // Ajouter les PSP aux joueurs
            await MettreAJourPSPJoueursAsync(records, matchId);
        }

        // Mettre à jour le statut du match
        match.ScoreDomicile = feuille.TouchdownsDomicile;
        match.ScoreExterieur = feuille.TouchdownsExterieur;
        match.DateJouee = DateTime.UtcNow;
        match.Statut = MatchStatus.FeuilleEnSaisie; // en attente de confirmation adverse

        await db.SaveChangesAsync();
        logger.LogInformation("Feuille saisie pour match id={MatchId} : {Dom} {TdDom}-{TdExt} {Ext}, {NbRecords} joueurs",
            matchId, match.EquipeDomicile?.Nom, feuille.TouchdownsDomicile, feuille.TouchdownsExterieur, match.EquipeExterieur?.Nom, records.Count);

        await EnvoyerEmailConfirmationFeuilleAsync(match, matchId, saisiParId);
        await NotifierMatchAsync(matchId);
        return feuille;
    }

    /// <summary>
    /// Confirme la saisie d'une feuille et fait passer le match à l'après-match.
    ///
    /// Deux appelants distincts :
    /// - le coach ADVERSE (cas normal, circuit du mail « Feuille à confirmer ») ;
    /// - un COMMISSAIRE de la ligue (<paramref name="estCommissaire"/> = true),
    ///   qui débloque un match dont l'adversaire ne confirme pas. Il n'a pas
    ///   besoin d'être coach du match, et peut même confirmer sa propre saisie
    ///   s'il est coach : décision produit assumée, il engage sa responsabilité.
    ///   Sa confirmation laisse une trace sur la feuille et prévient les deux
    ///   coaches par e-mail — sans quoi elle serait indiscernable d'une
    ///   confirmation normale par l'adversaire.
    ///
    /// ⚠️ <paramref name="estCommissaire"/> vient de l'écran, donc du client :
    /// c'est l'appelant Razor qui l'établit via PeutGererLigueAsync, comme pour
    /// ProgrammerMatchAsync. Ne pas le confondre avec une autorisation.
    /// </summary>
    public async Task ConfirmerFeuilleCoachAsync(int matchId, string coachId,
        bool estCommissaire = false)
    {
        var match = await db.Matches
            .Include(m => m.EquipeDomicile)
            .Include(m => m.EquipeExterieur)
            .Include(m => m.Feuille)
            .Include(m => m.Division).ThenInclude(d => d!.League)
            .FirstOrDefaultAsync(m => m.Id == matchId)
            ?? throw new InvalidOperationException("Match introuvable");

        if (match.Statut != MatchStatus.FeuilleEnSaisie)
            throw new InvalidOperationException("Ce match n'est pas en attente de confirmation.");

        var feuille = match.Feuille
            ?? throw new InvalidOperationException("Feuille introuvable");

        bool estDomicile = match.EquipeDomicile?.CoachId == coachId;
        bool estExterieur = match.EquipeExterieur?.CoachId == coachId;
        if (!estDomicile && !estExterieur && !estCommissaire)
            throw new InvalidOperationException("Vous n'êtes pas coach de ce match.");

        if (feuille.SaisiParId == coachId && !estCommissaire)
            throw new InvalidOperationException("Vous ne pouvez pas confirmer votre propre saisie — attendez que l'adversaire confirme.");

        // La trace n'est posée que pour une confirmation d'autorité : un
        // commissaire qui confirme le match d'un AUTRE, ou sa propre saisie.
        // Un commissaire qui confirme en tant que simple adversaire fait ce que
        // n'importe quel coach ferait — rien de spécial à signaler.
        var confirmationDAutorite = estCommissaire
            && (feuille.SaisiParId == coachId || (!estDomicile && !estExterieur));

        if (confirmationDAutorite)
        {
            // Le pseudo est lu EN BASE, pas reçu de l'écran : User.Identity.Name
            // vaut l'adresse e-mail, qu'on n'a pas à publier aux deux coaches.
            var auteur = await db.Users
                .Where(u => u.Id == coachId)
                .Select(u => u.PseudoCoach)
                .FirstOrDefaultAsync();
            feuille.ConfirmeeParCommissaire = string.IsNullOrWhiteSpace(auteur)
                ? "un commissaire" : auteur;
            feuille.ConfirmeeParCommissaireLe = DateTime.UtcNow;
        }

        // Mode résurrection : pas d'après-match, le match est terminé dès
        // qu'il est confirmé. Règle de la FEUILLE (mode au moment de la saisie).
        var figee = feuille.SansEffetEquipe;
        match.Statut = figee ? MatchStatus.Termine : MatchStatus.ValidationCompetences;
        await db.SaveChangesAsync();
        logger.LogInformation(
            "Feuille du match id={MatchId} confirmée par id={CoachId} (commissaire={Commissaire}, résurrection={Figee})",
            matchId, coachId, confirmationDAutorite, figee);

        // Confirmation d'autorité : les DEUX coaches sont prévenus, y compris
        // celui qui a saisi — il n'a rien fait et doit pourtant passer à
        // l'après-match. Sinon on garde le circuit normal (l'auteur de la
        // confirmation sait déjà, on ne lui écrit pas).
        if (confirmationDAutorite)
            await EnvoyerEmailApresMatchAsync(match, matchId,
                parCommissaire: feuille.ConfirmeeParCommissaire, sansApresMatch: figee);
        else
            await EnvoyerEmailApresMatchAsync(match, matchId, excludeCoachId: coachId, sansApresMatch: figee);

        await NotifierMatchAsync(matchId);
    }

    private async Task EnvoyerEmailConfirmationFeuilleAsync(Match match, int matchId, string saisiParId)
    {
        try
        {
            var urlBase = await settings.GetUrlExterneAsync();
            if (string.IsNullOrEmpty(urlBase)) return;

            var autreCoachId = match.EquipeDomicile?.CoachId == saisiParId
                ? match.EquipeExterieur?.CoachId
                : match.EquipeDomicile?.CoachId;
            if (autreCoachId is null) return;

            var autreCoach = await db.Users.FirstOrDefaultAsync(u => u.Id == autreCoachId);
            if (autreCoach?.Email is null) return;

            var lien = $"{urlBase}/matchs/{matchId}/feuille";
            var dom = match.EquipeDomicile?.Nom ?? "";
            var ext = match.EquipeExterieur?.Nom ?? "";
            var score = $"{match.ScoreDomicile} – {match.ScoreExterieur}";

            await emailSender.EnvoyerNotificationMatchAsync(
                autreCoach.Email,
                $"Feuille à confirmer — {dom} vs {ext}",
                "Feuille de match à confirmer",
                $"La feuille du match <b>{dom} {score} {ext}</b> a été saisie. Veuillez consulter les statistiques et confirmer le résultat.",
                lien, "Voir et confirmer le match",
                footer: "Si le résultat vous semble incorrect, contactez le commissaire de la ligue.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Échec de l'envoi d'email de notification feuille pour match id={MatchId}", matchId);
        }
    }

    /// <summary>
    /// Prévient les DEUX coaches qu'un commissaire a corrigé la feuille. Envoyé
    /// même à celui dont rien n'a changé : la correction a annulé son après-match
    /// à lui aussi.
    /// </summary>
    private async Task EnvoyerEmailCorrectionAsync(
        Match match, int matchId, int ancienDom, int ancienExt, string notes, bool sansApresMatch = false)
    {
        try
        {
            var urlBase = await settings.GetUrlExterneAsync();
            if (string.IsNullOrEmpty(urlBase)) return;

            var dom = match.EquipeDomicile?.Nom ?? "";
            var ext = match.EquipeExterieur?.Nom ?? "";
            var lien = sansApresMatch
                ? $"{urlBase}/matchs/{matchId}/detail"
                : $"{urlBase}/matchs/{matchId}/apres-match";

            var scoreChange = ancienDom != match.ScoreDomicile || ancienExt != match.ScoreExterieur;
            var texteScore = scoreChange
                ? $"Le score passe de <b>{ancienDom} – {ancienExt}</b> à <b>{match.ScoreDomicile} – {match.ScoreExterieur}</b>."
                : $"Le score reste <b>{match.ScoreDomicile} – {match.ScoreExterieur}</b>, mais le détail de la feuille a changé.";

            var texteNotes = string.IsNullOrWhiteSpace(notes)
                ? ""
                : $"<br/><br/>Note du commissaire : <i>{System.Net.WebUtility.HtmlEncode(notes)}</i>";

            var coachIds = new[] { match.EquipeDomicile?.CoachId, match.EquipeExterieur?.CoachId }
                .Where(id => id is not null).ToList();
            var coaches = await db.Users.Where(u => coachIds.Contains(u.Id)).ToListAsync();

            foreach (var coach in coaches)
            {
                if (coach.Email is null) continue;
                await emailSender.EnvoyerNotificationMatchAsync(
                    coach.Email,
                    $"Feuille corrigée par le commissaire ({dom} vs {ext})",
                    "Votre feuille de match a été corrigée",
                    $"Un commissaire a corrigé la feuille du match <b>{dom}</b> contre <b>{ext}</b>. "
                    + texteScore
                    + (sansApresMatch
                        ? "<br/><br/>Ligue en mode résurrection : le classement est mis à jour, "
                          + "votre équipe reste inchangée."
                        : "<br/><br/><b>Vos choix d'après-match ont été annulés</b> (améliorations, "
                          + "recrues, renvois, relances) ; les PSP et l'or dépensés vous ont été "
                          + "rendus. Vous devez refaire "
                          + "votre après-match : vos anciens choix y sont rappelés.")
                    + texteNotes,
                    lien, sansApresMatch ? "Voir le match" : "Refaire mon après-match");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Envoi du mail de correction impossible (match id={MatchId})", matchId);
        }
    }

    /// <param name="parCommissaire">
    /// Pseudo du commissaire quand la confirmation est d'autorité. Change le
    /// texte du message : dire « confirmé par les deux coaches » à un coach qui
    /// n'a rien confirmé est faux, et le mail générique passerait pour un
    /// doublon de celui qu'il croit déjà avoir reçu (cf. la même erreur commise
    /// sur la correction de feuille).
    /// </param>
    /// <param name="sansApresMatch">
    /// Mode résurrection : le match est terminé, il n'y a pas d'après-match.
    /// Le mail annonce le résultat et renvoie vers la fiche du match.
    /// </param>
    private async Task EnvoyerEmailApresMatchAsync(Match match, int matchId,
        string? excludeCoachId = null, string? parCommissaire = null, bool sansApresMatch = false)
    {
        try
        {
            var urlBase = await settings.GetUrlExterneAsync();
            if (string.IsNullOrEmpty(urlBase)) return;

            var dom = match.EquipeDomicile?.Nom ?? "";
            var ext = match.EquipeExterieur?.Nom ?? "";
            var score = $"{match.ScoreDomicile} – {match.ScoreExterieur}";
            var lien = sansApresMatch
                ? $"{urlBase}/matchs/{matchId}/detail"
                : $"{urlBase}/matchs/{matchId}/apres-match";

            var coachIds = new[] { match.EquipeDomicile?.CoachId, match.EquipeExterieur?.CoachId }
                .Where(id => id is not null && id != excludeCoachId).ToList();
            var coaches = await db.Users.Where(u => coachIds.Contains(u.Id)).ToListAsync();

            if (sansApresMatch)
            {
                var corpsFige = parCommissaire is null
                    ? $"Le match <b>{dom} {score} {ext}</b> a été confirmé par les deux coaches. Le résultat est enregistré au classement."
                    : $"La feuille du match <b>{dom} {score} {ext}</b> a été confirmée par <b>{parCommissaire}</b>, commissaire de la ligue, sans attendre la confirmation de l'adversaire. Le résultat est enregistré au classement.";
                foreach (var coach in coaches)
                {
                    if (coach.Email is null) continue;
                    await emailSender.EnvoyerNotificationMatchAsync(
                        coach.Email, $"Match confirmé ({dom} vs {ext})", "Match confirmé",
                        corpsFige + " Ligue en mode résurrection : pas d'après-match, votre équipe reste inchangée.",
                        lien, "Voir le match",
                        footer: parCommissaire is null
                            ? null
                            : "Si le résultat vous semble incorrect, contactez le commissaire de la ligue.");
                }
                return;
            }

            var sujet = parCommissaire is null
                ? $"Match confirmé — passez à l'après-match ({dom} vs {ext})"
                : $"Match confirmé par le commissaire ({dom} vs {ext})";
            var titre = parCommissaire is null
                ? "Match confirmé — après-match disponible"
                : "Match confirmé par le commissaire";
            var corps = parCommissaire is null
                ? $"Le match <b>{dom} {score} {ext}</b> a été confirmé par les deux coaches. Effectuez votre phase d'après-match : gains de compétences, recrutements, relances."
                : $"La feuille du match <b>{dom} {score} {ext}</b> a été confirmée par <b>{parCommissaire}</b>, commissaire de la ligue, sans attendre la confirmation de l'adversaire. Le résultat est désormais définitif : effectuez votre phase d'après-match (gains de compétences, recrutements, relances).";

            foreach (var coach in coaches)
            {
                if (coach.Email is null) continue;
                await emailSender.EnvoyerNotificationMatchAsync(
                    coach.Email, sujet, titre, corps, lien, "Faire mon après-match",
                    footer: parCommissaire is null
                        ? null
                        : "Si le résultat vous semble incorrect, contactez le commissaire de la ligue.");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Échec de l'envoi d'emails après-match pour match id={MatchId}", matchId);
        }
    }

    /// <summary>
    /// Calcule les Points Star Player gagnés selon le LRB Saison 3 / Dungeon Bowl Edition 2022.
    /// </summary>
    /// <param name="record">Statistiques du joueur sur le match</param>
    /// <param name="gameType">Type de jeu (TD = 5 en DungeonBowl, 3 sinon)</param>
    public static int CalculerPSPPublic(MatchPlayerRecord record, GameType gameType)
    {
        int pspParTd = gameType == GameType.DungeonBowl ? 5 : 3;
        int psp = 0;
        psp += record.Touchdowns * pspParTd;
        psp += record.Passes * 1;
        psp += record.Interceptions * 2;
        psp += record.EliminationsInfligees * 2;
        if (record.EstMVP) psp += 4;
        return psp;
    }

    private static int CalculerPSP(MatchPlayerRecord record, GameType gameType)
        => CalculerPSPPublic(record, gameType);

    /// <summary>
    /// Lève l'indisponibilité « rate le prochain match » des joueurs des deux
    /// équipes : la sanction est purgée par le match qu'on est en train de saisir.
    ///
    /// Auparavant seule la phase de repos (entre saison régulière et play-offs)
    /// remettait ce drapeau à zéro, ce qui masquait le problème dans les formats
    /// classiques. En Open il n'y a jamais de phase de repos : sans cette purge,
    /// un joueur blessé resterait indisponible pour toujours.
    ///
    /// À appeler AVANT TraiterBlessuresAsync, sinon on effacerait aussitôt les
    /// sanctions issues du match courant.
    /// </summary>
    private async Task PurgerManqueSuivantMatchAsync(Match match)
    {
        var equipeIds = new[] { match.EquipeDomicileId, match.EquipeExterieurId };

        var joueurs = await db.TeamPlayers
            .Where(j => equipeIds.Contains(j.TeamId) && j.ManqueSuivantMatch)
            .ToListAsync();

        if (joueurs.Count == 0) return;

        foreach (var j in joueurs)
            j.ManqueSuivantMatch = false;

        await db.SaveChangesAsync();
        logger.LogInformation(
            "Match id={MatchId} : {Nb} joueur(s) ont purgé leur « rate le prochain match »",
            match.Id, joueurs.Count);
    }

    /// <summary>
    /// Applique le résultat d'une feuille aux compteurs des deux équipes.
    ///
    /// Les points de classement passent par <see cref="BaremePoints"/> : c'est la
    /// MÊME fonction pure que le recalcul complet
    /// (<c>LeagueService.RecalculerClassementAsync</c>). Un test prouve que les
    /// deux chemins donnent le même total — c'est ce qui autorise l'édition du
    /// barème en cours de saison.
    /// </summary>
    /// <param name="records">
    /// Lignes joueurs de CETTE feuille. Passées explicitement : au moment de
    /// l'appel, <c>feuille.RecordsJoueurs</c> n'est pas forcément peuplé côté
    /// entité, alors que les bonus par action en dépendent.
    /// </param>
    private async Task MettreAJourStatsEquipesAsync(
        Match match, MatchSheet feuille, IEnumerable<MatchPlayerRecord> records, bool figee = false)
    {
        var domicile = match.EquipeDomicile;
        var exterieur = match.EquipeExterieur;

        domicile.NombreMatchsJoues++;
        exterieur.NombreMatchsJoues++;
        domicile.TouchdownsMarques += feuille.TouchdownsDomicile;
        domicile.TouchdownsConcedes += feuille.TouchdownsExterieur;
        exterieur.TouchdownsMarques += feuille.TouchdownsExterieur;
        exterieur.TouchdownsConcedes += feuille.TouchdownsDomicile;
        domicile.EliminationsInfligees += feuille.EliminationsDomicile;
        exterieur.EliminationsInfligees += feuille.EliminationsExterieur;

        // Points de ligue : barème de la ligue (défaut 3 / 1 / 0 sans bonus, soit
        // le calcul historique). Les paliers dépendent du nombre de tours joués ;
        // s'il n'est pas renseigné, ce sont les points de base qui s'appliquent.
        var baremePoints = BaremePoints.DeLigue(match.Division?.League);
        var listeRecords = records as IList<MatchPlayerRecord> ?? records.ToList();

        domicile.PointsLigue += baremePoints.PointsEquipe(
            feuille.TouchdownsDomicile, feuille.TouchdownsExterieur, feuille.NombreDeTours,
            BaremePoints.ActionsDe(listeRecords, coteDomicile: true));

        exterieur.PointsLigue += baremePoints.PointsEquipe(
            feuille.TouchdownsExterieur, feuille.TouchdownsDomicile, feuille.NombreDeTours,
            BaremePoints.ActionsDe(listeRecords, coteDomicile: false));

        if (feuille.TouchdownsDomicile > feuille.TouchdownsExterieur)
        {
            domicile.NombreVictoires++;
            exterieur.NombreDefaites++;
        }
        else if (feuille.TouchdownsDomicile < feuille.TouchdownsExterieur)
        {
            exterieur.NombreVictoires++;
            domicile.NombreDefaites++;
        }
        else
        {
            domicile.NombreNuls++;
            exterieur.NombreNuls++;
        }

        // Mode résurrection : ni gains ni fans. Surtout ne PAS appeler
        // AppliquerVariationFansAsync avec 0 : son plancher à 1 ferait passer
        // une équipe à 0 fan à 1, donc modifierait l'équipe.
        if (figee)
        {
            feuille.VariationFansDomicileAppliquee = 0;
            feuille.VariationFansExterieurAppliquee = 0;
            await db.SaveChangesAsync();
            return;
        }

        // Calcul des gains (règle LRB : 2D6 * 10000 + TDs * 10000, simplifié ici)
        domicile.Tresorerie += feuille.GainsDomicile;
        exterieur.Tresorerie += feuille.GainsExterieur;

        // Variation des fans dévoués.
        // Le plafond de ligue est DUR : il s'applique aussi aux fans gagnés par
        // les résultats, pas seulement aux achats. On mémorise la variation
        // RÉELLEMENT appliquée, car l'annulation doit soustraire celle-ci et non
        // la variation théorique — sinon l'écrêtage fait disparaître des fans.
        var plafondFans = await db.LeagueStaffTypes
            .Where(l => l.LeagueId == domicile.LeagueId && l.Nom == StaffService.NomFans)
            .Select(l => l.MaxLigue)
            .FirstOrDefaultAsync();

        feuille.VariationFansDomicileAppliquee =
            await AppliquerVariationFansAsync(domicile, feuille.VariationFansDomicile, plafondFans);
        feuille.VariationFansExterieurAppliquee =
            await AppliquerVariationFansAsync(exterieur, feuille.VariationFansExterieur, plafondFans);

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Applique une variation de fans à une équipe en respectant le plancher (1)
    /// et le plafond de ligue, et retourne la variation réellement appliquée.
    /// </summary>
    private async Task<int> AppliquerVariationFansAsync(Team equipe, int variation, int? plafond)
    {
        var ligne = await db.TeamStaffs
            .Include(t => t.LeagueStaffType)
            .FirstOrDefaultAsync(t => t.TeamId == equipe.Id
                                   && t.LeagueStaffType.Nom == StaffService.NomFans);

        var avant = ligne?.Quantite ?? equipe.FansDevoues;
        var apres = StaffService.Ecreter(avant + variation, minimum: 1, maxLigue: plafond);

        if (ligne is not null) ligne.Quantite = apres;
        else if (apres > 0)
        {
            var type = await db.LeagueStaffTypes.FirstOrDefaultAsync(
                l => l.LeagueId == equipe.LeagueId && l.Nom == StaffService.NomFans);
            if (type is not null)
                db.TeamStaffs.Add(new TeamStaff
                {
                    TeamId = equipe.Id, LeagueStaffTypeId = type.Id, Quantite = apres
                });
        }

        // Colonne historique tenue à jour en miroir : les anciens écrans et les
        // exports qui la lisent encore restent cohérents.
        equipe.FansDevoues = apres;

        return apres - avant;
    }

    /// <summary>
    /// Retire d'une équipe une variation de fans précédemment appliquée.
    /// </summary>
    private async Task AnnulerVariationFansAsync(Team equipe, int variationAppliquee)
    {
        var ligne = await db.TeamStaffs
            .Include(t => t.LeagueStaffType)
            .FirstOrDefaultAsync(t => t.TeamId == equipe.Id
                                   && t.LeagueStaffType.Nom == StaffService.NomFans);

        var avant = ligne?.Quantite ?? equipe.FansDevoues;
        var apres = Math.Max(1, avant - variationAppliquee);

        if (ligne is not null) ligne.Quantite = apres;
        equipe.FansDevoues = apres;
    }

    private async Task TraiterBlessuresAsync(List<MatchPlayerRecord> records, int matchId)
    {
        var avecBlessure = records.Where(r => r.Blessure.HasValue).ToList();
        if (avecBlessure.Count == 0) return;

        var ids = avecBlessure.Select(r => r.TeamPlayerId).Distinct().ToList();
        var joueurs = await db.TeamPlayers.Where(j => ids.Contains(j.Id)).ToDictionaryAsync(j => j.Id);

        foreach (var record in avecBlessure)
        {
            if (!joueurs.TryGetValue(record.TeamPlayerId, out var joueur)) continue;

            db.PlayerInjuries.Add(new PlayerInjury
            {
                TeamPlayerId = record.TeamPlayerId,
                MatchId = matchId,
                Type = record.Blessure!.Value,
                StatAffectee = record.StatAffectee,
                Date = DateTime.UtcNow,
                Description = record.Blessure switch
                {
                    InjuryType.ManqueSuivant       => "Rate le prochain match",
                    InjuryType.BlessurePersistante => "Blessure persistante",
                    InjuryType.Sequelle            => $"Séquelle : {record.StatAffectee}",
                    InjuryType.RetraiteTemporaire  => "Retraite temporaire",
                    InjuryType.Mort                => "Mort au combat",
                    _                              => ""
                }
            });

            // Tableau d'Élimination (LRB p.42) : Amoché, Blessure sérieuse et
            // Séquelle font TOUS rater le prochain match.
            switch (record.Blessure)
            {
                case InjuryType.ManqueSuivant:
                    joueur.ManqueSuivantMatch = true;
                    logger.LogInformation("Joueur {NomJoueur} (id={Id}) rate le prochain match", joueur.Nom, joueur.Id);
                    break;
                case InjuryType.BlessurePersistante:
                    // Aucun effet sur le profil : la BP donnera +1 aux futurs
                    // jets d'élimination, elle est seulement comptée et affichée.
                    joueur.ManqueSuivantMatch = true;
                    logger.LogInformation("Joueur {NomJoueur} (id={Id}) : blessure persistante + RPM", joueur.Nom, joueur.Id);
                    break;
                case InjuryType.Sequelle:
                    AppliquerReductionCaracteristique(joueur, record.StatAffectee!.Value);
                    joueur.ManqueSuivantMatch = true;
                    logger.LogWarning("Joueur {NomJoueur} (id={Id}) : séquelle sur {Stat} + RPM", joueur.Nom, joueur.Id, record.StatAffectee.Value);
                    break;
                case InjuryType.RetraiteTemporaire:
                    joueur.EstRetraite = true;
                    logger.LogWarning("Joueur {NomJoueur} (id={Id}) mis à la retraite temporaire", joueur.Nom, joueur.Id);
                    break;
                case InjuryType.Mort:
                    joueur.EstMort = true;
                    logger.LogWarning("Joueur {NomJoueur} (id={Id}) est mort au combat !", joueur.Nom, joueur.Id);
                    break;
            }

            // « Prendre sa revanche » (#28) : la Haine est un texte sur le joueur,
            // indépendant du catalogue (Dungeon Bowl compris), sans effet sur sa
            // valeur. Déjà possédée → rien n'est ajouté et on l'oublie sur la
            // feuille, sinon une correction retirerait une Haine antérieure.
            if (record.HaineCible is { } cible)
            {
                if (HaineHelpers.Contient(joueur.Haines, cible)
                    || await HaineService.ALaHaineDansSonProfilAsync(db, joueur, cible))
                    record.HaineCible = null;
                else
                {
                    joueur.Haines = HaineHelpers.Ajouter(joueur.Haines, cible);
                    logger.LogInformation("Joueur {NomJoueur} (id={Id}) gagne Haine ({Cible})",
                        joueur.Nom, joueur.Id, cible);
                }
            }

            // Un capitaine mort ou parti perd son titre : sinon la compétence
            // qu'il accorde resterait affichée sur un joueur absent de
            // l'effectif. Le coach en redésigne un librement.
            if (joueur.EstCapitaine && (joueur.EstMort || joueur.EstRetraite))
            {
                joueur.EstCapitaine = false;
                logger.LogInformation(
                    "Titre de capitaine retiré au joueur {NomJoueur} (id={Id})", joueur.Nom, joueur.Id);
            }
        }
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Une Séquelle sans caractéristique n'aurait aucun effet : on refuse plutôt
    /// que de perdre la saisie en silence (cas d'avant #26). Toute caractéristique
    /// envoyée avec un autre type est effacée — seule la Séquelle en porte une.
    /// </summary>
    /// <summary>
    /// Mode résurrection : retire de la feuille tout ce qui modifierait une
    /// équipe — gains, fans, PSP, Haine. Les actions, le JPV et les blessures
    /// restent NOTÉS (classement, fiche résultat), sans effet sur les joueurs.
    /// Enregistrer des zéros plutôt que de simplement « ne pas appliquer » est
    /// ce qui rend une correction sûre : l'inversion de ModifierFeuilleAsync
    /// travaille sur ce que porte l'ancienne feuille. La Haine surtout : une
    /// HaineCible laissée ici serait retirée au joueur à la correction, même
    /// s'il la possédait avant le match.
    /// </summary>
    internal static void NeutraliserPourResurrection(MatchSheet feuille, IEnumerable<MatchPlayerRecord> records)
    {
        feuille.GainsDomicile = 0;
        feuille.GainsExterieur = 0;
        feuille.VariationFansDomicile = 0;
        feuille.VariationFansExterieur = 0;
        foreach (var r in records)
        {
            r.PspGagnes = 0;
            r.HaineCible = null;
            r.CompetenceGagneeSkillId = null;
        }
    }

    /// <summary>
    /// La compétence gagnée en match doit appartenir à la version de règles de
    /// la ligue : l'écran ne propose que celle-ci, mais la valeur vient du client.
    /// </summary>
    private async Task ValiderCompetencesGagneesAsync(IEnumerable<MatchPlayerRecord> records, int? rulesVersionId)
    {
        var ids = records.Where(r => r.CompetenceGagneeSkillId is not null)
            .Select(r => r.CompetenceGagneeSkillId!.Value).Distinct().ToList();
        if (ids.Count == 0) return;
        var valides = await db.Skills.CountAsync(s => ids.Contains(s.Id) && s.RulesVersionId == rulesVersionId);
        if (valides != ids.Count)
            throw new InvalidOperationException("Compétence gagnée inconnue dans la version de règles de la ligue.");
    }

    /// <summary>
    /// Compétence gagnée PENDANT le match : une amélioration à 0 PSP, rattachée
    /// à la feuille (MatchSheetId) pour qu'une correction la retire avec le
    /// reste. Déjà possédée (poste ou acquise) → rien, et on l'oublie sur la
    /// feuille : sinon la correction retirerait une compétence antérieure.
    /// </summary>
    private async Task AppliquerCompetencesGagneesAsync(List<MatchPlayerRecord> records, int feuilleId)
    {
        var avec = records.Where(r => r.CompetenceGagneeSkillId is not null).ToList();
        if (avec.Count == 0) return;

        var ids = avec.Select(r => r.TeamPlayerId).Distinct().ToList();
        var joueurs = await db.TeamPlayers
            .Include(j => j.PlayerPosition).ThenInclude(p => p.CompetencesDepart)
            .Include(j => j.Competences)
            .Where(j => ids.Contains(j.Id))
            .ToDictionaryAsync(j => j.Id);

        foreach (var record in avec)
        {
            var skillId = record.CompetenceGagneeSkillId!.Value;
            if (!joueurs.TryGetValue(record.TeamPlayerId, out var joueur)) { record.CompetenceGagneeSkillId = null; continue; }

            var possedee = joueur.Competences.Any(c => c.SkillId == skillId)
                || joueur.PlayerPosition.CompetencesDepart.Any(c => c.SkillId == skillId);
            if (possedee) { record.CompetenceGagneeSkillId = null; continue; }

            var competence = new TeamPlayerSkill { TeamPlayerId = joueur.Id, SkillId = skillId, EstCompetenceDepart = false };
            db.TeamPlayerSkills.Add(competence);
            joueur.Competences.Add(competence);   // deux lignes du même joueur : pas de doublon
            db.PlayerImprovements.Add(new PlayerImprovement
            {
                TeamPlayerId = joueur.Id,
                Palier = 0,   // hors rang
                Type = ImprovementType.CompetenceGagneeEnMatch,
                SkillId = skillId,
                PspDepensee = 0,
                ValeurHausse = BolDeSangManager.Data.Seeding.ImprovementThresholds.HausseValeur(ImprovementType.SelectionSecondaire),
                MatchSheetId = feuilleId,
                AppliqueLe = DateTime.UtcNow
            });
            logger.LogInformation("Joueur {NomJoueur} (id={Id}) gagne la compétence id={SkillId} en match (feuille id={FeuilleId})",
                joueur.Nom, joueur.Id, skillId, feuilleId);
        }
        await db.SaveChangesAsync();
    }

    private static void ValiderBlessures(IEnumerable<MatchPlayerRecord> records)
    {
        foreach (var r in records)
        {
            if (r.Blessure == InjuryType.Sequelle && !r.StatAffectee.HasValue)
                throw new InvalidOperationException(
                    "Séquelle : choisissez la caractéristique réduite.");
            if (r.Blessure != InjuryType.Sequelle)
                r.StatAffectee = null;
            // Une Haine ne se gagne que sur Amoché / Blessure sérieuse / Séquelle.
            // Normalisée ici (« Haine (Orque) » tapé en entier → « Orque ») et
            // refusée si invalide — AVANT toute écriture ou inversion.
            r.HaineCible = BlessureHelpers.PermetHaine(r.Blessure)
                ? HaineHelpers.Normaliser(r.HaineCible)
                : null;
        }
    }

    private static void AppliquerReductionCaracteristique(TeamPlayer joueur, AffectedStat stat)
    {
        switch (stat)
        {
            case AffectedStat.Mouvement: joueur.ModMouvement--; break;
            case AffectedStat.Force: joueur.ModForce--; break;
            case AffectedStat.Agilite: joueur.ModAgilite--; break;
            case AffectedStat.CapacitePasse: joueur.ModCapacitePasse--; break;
            case AffectedStat.Armure: joueur.ModArmure--; break;
        }
    }

    private async Task MettreAJourPSPJoueursAsync(List<MatchPlayerRecord> records, int matchId)
    {
        var ids = records.Select(r => r.TeamPlayerId).Distinct().ToList();
        var joueurs = await db.TeamPlayers.Where(j => ids.Contains(j.Id)).ToDictionaryAsync(j => j.Id);

        foreach (var record in records)
        {
            if (!joueurs.TryGetValue(record.TeamPlayerId, out var joueur)) continue;
            joueur.PointsStarPlayer += record.PspGagnes;
            // Trace PSP : une ligne par mouvement, pour pouvoir rejouer le
            // stock d'un joueur depuis les logs quand un signalement arrive.
            if (record.PspGagnes != 0)
                logger.LogInformation(
                    "PSP match id={MatchId} : {Nom} (id={JoueurId}) +{Gain}{Jpv} → stock {Stock}",
                    matchId, joueur.Nom, joueur.Id, record.PspGagnes,
                    record.EstMVP ? " (JPV)" : "", joueur.PointsStarPlayer);
        }
        await db.SaveChangesAsync();
    }

    // ⚠️ ValiderFeuilleAsync (« forcer la clôture par le commissaire ») a été
    // retirée : la validation d'un match par un commissaire n'est plus voulue.
    // Ne pas confondre avec ConfirmerFeuilleCoachAsync, qui est la confirmation
    // de la saisie par le coach ADVERSE — celle-là reste, c'est le circuit du
    // mail « Feuille à confirmer » (voir EnvoyerEmailConfirmationFeuilleAsync).
    // Un match se clôture désormais tout seul quand les deux coaches ont validé
    // leur après-match (voir ValiderApresMatchCoachAsync).

    public async Task ValiderApresMatchCoachAsync(
        int matchId, int teamId,
        List<AmeliorationChoisie> ameliorations,
        List<(int positionId, string nom, int numero)> nouveauxJoueurs,
        int nouvellesRelances,
        TeamService teamService,
        IReadOnlyCollection<int>? joueursRenvoyes = null)
    {
        // Tout ou rien : un refus en cours de route (relance au-delà du
        // plafond, renvoi interdit…) ne doit pas laisser des améliorations
        // appliquées sur un après-match non validé.
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            await ValiderApresMatchCoachCoreAsync(matchId, teamId, ameliorations, nouveauxJoueurs,
                nouvellesRelances, teamService, joueursRenvoyes ?? []);
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            // Contexte scopé au circuit : ne rien garder de la tentative refusée.
            db.ChangeTracker.Clear();
            throw;
        }

        // L'autre coach doit voir arriver cette validation : c'est elle qui
        // declenche l'auto-cloture quand les deux ont valide.
        await NotifierMatchAsync(matchId);
    }

    async Task ValiderApresMatchCoachCoreAsync(
        int matchId, int teamId,
        List<AmeliorationChoisie> ameliorations,
        List<(int positionId, string nom, int numero)> nouveauxJoueurs,
        int nouvellesRelances,
        TeamService teamService,
        IReadOnlyCollection<int> joueursRenvoyes)
    {
        var match = await db.Matches
            .Include(m => m.Feuille)
            .Include(m => m.EquipeDomicile).ThenInclude(e => e.TeamType)
            .Include(m => m.EquipeExterieur).ThenInclude(e => e.TeamType)
            .FirstOrDefaultAsync(m => m.Id == matchId)
            ?? throw new InvalidOperationException("Match introuvable");

        if (match.Statut != MatchStatus.ValidationCompetences)
            throw new InvalidOperationException("Ce match n'est pas en phase d'après-match.");

        var feuille = match.Feuille
            ?? throw new InvalidOperationException("Feuille introuvable");

        bool estDomicile = match.EquipeDomicileId == teamId;
        bool estExterieur = match.EquipeExterieurId == teamId;
        if (!estDomicile && !estExterieur)
            throw new InvalidOperationException("Cette équipe ne participe pas à ce match.");

        if (estDomicile && feuille.ApresMatchDomicileValide)
            throw new InvalidOperationException("L'après-match a déjà été validé pour cette équipe.");
        if (estExterieur && feuille.ApresMatchExterieurValide)
            throw new InvalidOperationException("L'après-match a déjà été validé pour cette équipe.");

        // Renvois vérifiés AVANT toute écriture (minimum de joueurs éligibles).
        var renvoyes = await teamService.VerifierRenvoisAsync(teamId, joueursRenvoyes, nouveauxJoueurs.Count);

        // Améliorations : plusieurs par joueur possibles, compétences ET
        // caractéristiques, appliquées dans l'ordre (le rang en dépend).
        // Seuls les joueurs de CETTE équipe sont acceptés.
        await VerifierJoueursDeLEquipeAsync(teamId, ameliorations);
        foreach (var a in ameliorations)
            await teamService.AppliquerAmeliorationAsync(a.JoueurId, a.Type, skillId: a.SkillId,
                statAmelioree: a.Stat, matchSheetId: feuille.Id, pspDepensee: a.PspDepensee);

        // Recruter nouveaux joueurs
        foreach (var (positionId, nom, numero) in nouveauxJoueurs)
            await teamService.RecruterJoueurAsync(teamId, positionId, nom, numero, apresMatchId: matchId);

        // Renvoyer (LRB : après les embauches, avant le staff et les relances).
        teamService.AppliquerRenvois(renvoyes, matchId);

        // Acheter relances : chemin unique, qui écrit le staff (VEA, fiche, PDF).
        var coutRelances = await teamService.AcheterRelancesAsync(teamId, nouvellesRelances);
        // Rattaché au match : c'est ce qui permet de défaire l'achat.
        if (coutRelances > 0 || nouvellesRelances > 0)
        {
            if (estDomicile) { feuille.RelancesAcheteesDomicile = nouvellesRelances; feuille.CoutRelancesDomicile = coutRelances; }
            else { feuille.RelancesAcheteesExterieur = nouvellesRelances; feuille.CoutRelancesExterieur = coutRelances; }
        }

        // Marquer la validation
        if (estDomicile) { feuille.ApresMatchDomicileValide = true; feuille.ChoixAnnulesDomicile = null; feuille.ApresMatchRouvertDomicileLe = null; }
        else { feuille.ApresMatchExterieurValide = true; feuille.ChoixAnnulesExterieur = null; feuille.ApresMatchRouvertExterieurLe = null; }

        // Auto-clôture quand les deux coaches ont validé
        if (feuille.ApresMatchDomicileValide && feuille.ApresMatchExterieurValide)
        {
            match.Statut = MatchStatus.Termine;
            logger.LogInformation("Match id={MatchId} terminé — après-match validé par les deux coaches", matchId);
        }

        await db.SaveChangesAsync();
        logger.LogInformation("Après-match validé par coach de l'équipe id={TeamId} (match id={MatchId}), {NbRenvois} renvoi(s)",
            teamId, matchId, renvoyes.Count);
    }

    /// <summary>
    /// Refuse toute amélioration visant un joueur d'une autre équipe : depuis que
    /// tout l'effectif peut progresser, la liste ne vient plus de la feuille de
    /// match, et l'id posté par l'écran n'est pas une preuve d'appartenance.
    /// </summary>
    async Task VerifierJoueursDeLEquipeAsync(int teamId, IEnumerable<AmeliorationChoisie> ameliorations)
    {
        var ids = ameliorations.Select(a => a.JoueurId).Distinct().ToList();
        if (ids.Count == 0) return;
        var valides = await db.TeamPlayers
            .CountAsync(j => ids.Contains(j.Id) && j.TeamId == teamId && !j.EstMort && !j.EstRetraite);
        if (valides != ids.Count)
            throw new InvalidOperationException("Amélioration refusée : joueur absent de l'effectif actif de l'équipe.");
    }

    /// <returns>
    /// <c>true</c> si les après-matchs ont été CONSERVÉS (correction sans effet
    /// sur les équipes : nombre de tours, note), <c>false</c> s'ils sont à refaire.
    /// </returns>
    public async Task<bool> ModifierFeuilleAsync(int matchId, MatchSheet feuilleModifiee, List<MatchPlayerRecord> nouveauxRecords,
        string? corrigeParId = null)
    {
        // AVANT toute inversion : un refus après coup laisserait la feuille
        // à moitié défaite.
        ValiderBlessures(nouveauxRecords);

        var match = await db.Matches
            .Include(m => m.EquipeDomicile)
            .Include(m => m.EquipeExterieur)
            .Include(m => m.Division).ThenInclude(d => d!.League).ThenInclude(l => l!.Game)
            .Include(m => m.Division).ThenInclude(d => d!.League).ThenInclude(l => l!.PaliersPoints)
            .Include(m => m.Feuille).ThenInclude(f => f!.RecordsJoueurs)
            .FirstOrDefaultAsync(m => m.Id == matchId)
            ?? throw new InvalidOperationException("Match introuvable");

        var feuille = match.Feuille
            ?? throw new InvalidOperationException("Feuille introuvable");

        // AVANT toute inversion : un refus ne doit rien avoir défait.
        ExigerNombreDeTours(match.Division?.League, feuilleModifiee.NombreDeTours);

        var dom = match.EquipeDomicile!;
        var ext = match.EquipeExterieur!;

        // Mode résurrection : l'ancienne feuille n'a rien écrit sur les équipes
        // (neutralisée à la saisie) et la nouvelle n'écrira rien non plus. On
        // suit la règle de la FEUILLE, pas celle de la ligue : un match joué
        // avant un passage en résurrection se corrige comme un match normal.
        var figee = feuille.SansEffetEquipe;
        if (figee) NeutraliserPourResurrection(feuilleModifiee, nouveauxRecords);
        // AVANT toute inversion, comme ValiderBlessures.
        await ValiderCompetencesGagneesAsync(nouveauxRecords, match.Division?.League?.RulesVersionId);

        // Correction SANS EFFET sur les équipes (nombre de tours, note) : on ne
        // défait RIEN. Annuler les après-matchs pour si peu faisait ressaisir
        // aux deux coachs des choix issus de jets de dés (cas vécu, 23/12/2026).
        // Seuls les points de classement dépendent du nombre de tours.
        if (MemesEffetsSurLesEquipes(feuille, feuilleModifiee, feuille.RecordsJoueurs, nouveauxRecords))
        {
            var bareme = BaremePoints.DeLigue(match.Division?.League);
            var lignes = feuille.RecordsJoueurs.ToList();
            int Points(bool cote, int? tours) => bareme.PointsEquipe(
                cote ? feuille.TouchdownsDomicile : feuille.TouchdownsExterieur,
                cote ? feuille.TouchdownsExterieur : feuille.TouchdownsDomicile,
                tours, BaremePoints.ActionsDe(lignes, coteDomicile: cote));

            dom.PointsLigue += Points(true, feuilleModifiee.NombreDeTours) - Points(true, feuille.NombreDeTours);
            ext.PointsLigue += Points(false, feuilleModifiee.NombreDeTours) - Points(false, feuille.NombreDeTours);
            feuille.NombreDeTours = feuilleModifiee.NombreDeTours;
            feuille.NotesCommissaire = feuilleModifiee.NotesCommissaire;
            await db.SaveChangesAsync();

            logger.LogInformation(
                "Feuille match id={MatchId} modifiée par commissaire id={UserId} sans effet sur les équipes (tours={Tours}) : après-matchs conservés",
                matchId, corrigeParId ?? "(inconnu)", feuille.NombreDeTours);
            await NotifierMatchAsync(matchId);
            return true;
        }

        // Inverser stats d'équipes
        dom.NombreMatchsJoues--;
        ext.NombreMatchsJoues--;
        dom.TouchdownsMarques    -= feuille.TouchdownsDomicile;
        dom.TouchdownsConcedes   -= feuille.TouchdownsExterieur;
        ext.TouchdownsMarques    -= feuille.TouchdownsExterieur;
        ext.TouchdownsConcedes   -= feuille.TouchdownsDomicile;
        dom.EliminationsInfligees -= feuille.EliminationsDomicile;
        ext.EliminationsInfligees -= feuille.EliminationsExterieur;

        // Inversion des points de classement : on soustrait ce que l'ANCIENNE
        // feuille rapportait, avec l'ancien nombre de tours et les anciennes
        // lignes joueurs — exactement comme pour VariationFansAppliquee.
        // Le barème utilisé est le barème COURANT de la ligue, ce qui est
        // correct : toute modification du barème a déjà déclenché un recalcul
        // complet, donc PointsLigue est à jour vis-à-vis de lui.
        var baremeAvant = BaremePoints.DeLigue(match.Division?.League);
        var ancienRecords = feuille.RecordsJoueurs.ToList();

        dom.PointsLigue -= baremeAvant.PointsEquipe(
            feuille.TouchdownsDomicile, feuille.TouchdownsExterieur, feuille.NombreDeTours,
            BaremePoints.ActionsDe(ancienRecords, coteDomicile: true));
        ext.PointsLigue -= baremeAvant.PointsEquipe(
            feuille.TouchdownsExterieur, feuille.TouchdownsDomicile, feuille.NombreDeTours,
            BaremePoints.ActionsDe(ancienRecords, coteDomicile: false));

        if (feuille.TouchdownsDomicile > feuille.TouchdownsExterieur)
        { dom.NombreVictoires--; ext.NombreDefaites--; }
        else if (feuille.TouchdownsDomicile < feuille.TouchdownsExterieur)
        { ext.NombreVictoires--; dom.NombreDefaites--; }
        else
        { dom.NombreNuls--; ext.NombreNuls--; }

        // Mode résurrection : rien à rendre (gains à 0) et SURTOUT pas d'appel à
        // AnnulerVariationFansAsync, dont le plancher à 1 modifierait l'équipe.
        if (!figee)
        {
            dom.Tresorerie -= feuille.GainsDomicile;
            ext.Tresorerie -= feuille.GainsExterieur;
            // Annulation des fans : on soustrait la variation RÉELLEMENT appliquée,
            // pas la variation théorique. Avec un plafond (ou le plancher à 1), les
            // deux diffèrent — soustraire la théorique ferait disparaître des fans à
            // chaque annulation. Repli sur la théorique pour les feuilles saisies
            // avant l'ajout de la colonne.
            await AnnulerVariationFansAsync(
                dom, feuille.VariationFansDomicileAppliquee ?? feuille.VariationFansDomicile);
            await AnnulerVariationFansAsync(
                ext, feuille.VariationFansExterieurAppliquee ?? feuille.VariationFansExterieur);
        }

        // Défaire l'après-match des DEUX coachs (améliorations, embauches,
        // renvois) : même fonction que la réouverture d'un seul après-match.
        // Les choix annulés sont mémorisés par équipe : le coach les retrouvera
        // sur son écran d'après-match au lieu de devoir s'en souvenir.
        var annulesDom = (await DefaireApresMatchEquipeAsync(matchId, feuille.Id, dom)).Choix;
        var annulesExt = (await DefaireApresMatchEquipeAsync(matchId, feuille.Id, ext)).Choix;

        // Restent les compétences gagnées EN match : pas un choix du coach,
        // elles sont réappliquées depuis la feuille corrigée.
        await db.SaveChangesAsync();
        var gagneesEnMatch = await db.PlayerImprovements
            .Where(pi => pi.MatchSheetId == feuille.Id)
            .ToListAsync();
        foreach (var imp in gagneesEnMatch)
            if (await db.TeamPlayers.FindAsync(imp.TeamPlayerId) is { } j)
                await AnnulerAmeliorationAsync(matchId, j, imp);
        db.PlayerImprovements.RemoveRange(gagneesEnMatch);
        await db.SaveChangesAsync();

        // Inverser les PSP gagnés — APRÈS avoir rendu la dépense ci-dessus (#25).
        // Dans l'ordre inverse, un joueur qui avait tout dépensé (stock 0) voyait
        // « 0 − gains » écrêté à 0 : les gains n'étaient jamais retirés, puis
        // ajoutés une seconde fois par la nouvelle feuille → PSP doublés.
        // Les joueurs déjà suivis par le contexte gardent leur valeur en mémoire
        // (dépense rendue) : EF n'écrase pas une entité suivie à la requête.
        // ⚠️ AUCUN plancher ici : le stock peut passer TRANSITOIREMENT sous 0
        // quand ces gains ont été dépensés à l'après-match d'un AUTRE match
        // (dépense que la correction ne rend pas, à raison). Un plancher à 0
        // avalait la différence, puis la nouvelle feuille la recréditait : le
        // JPV retrouvait ses PSP en gardant la compétence achetée avec.
        // Le plancher n'est appliqué qu'après la nouvelle feuille (plus bas).
        var pspIds = feuille.RecordsJoueurs.Select(r => r.TeamPlayerId).Distinct().ToList();
        var joueursPsp = await db.TeamPlayers.Where(j => pspIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id);
        foreach (var old in feuille.RecordsJoueurs)
        {
            if (joueursPsp.TryGetValue(old.TeamPlayerId, out var j))
            {
                j.PointsStarPlayer -= old.PspGagnes;
                if (old.PspGagnes != 0)
                    logger.LogInformation(
                        "PSP match id={MatchId} correction : {Nom} (id={JoueurId}) −{Gain}{Jpv} (ancienne feuille) → stock {Stock}",
                        matchId, j.Nom, j.Id, old.PspGagnes, old.EstMVP ? " (JPV)" : "", j.PointsStarPlayer);
            }
        }
        await db.SaveChangesAsync();

        // Inverser blessures (chargement groupé)
        var anciennesBlessures = await db.PlayerInjuries.Where(b => b.MatchId == matchId).ToListAsync();
        var blessureIds = anciennesBlessures.Select(b => b.TeamPlayerId).Distinct().ToList();
        var joueursBlessures = await db.TeamPlayers.Where(j => blessureIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id);
        foreach (var b in anciennesBlessures)
        {
            if (!joueursBlessures.TryGetValue(b.TeamPlayerId, out var j)) continue;
            switch (b.Type)
            {
                case InjuryType.ManqueSuivant:      j.ManqueSuivantMatch = false; break;
                case InjuryType.BlessurePersistante: j.ManqueSuivantMatch = false; break;
                // Un joueur renvoyé ensuite reste hors effectif.
                case InjuryType.RetraiteTemporaire: j.EstRetraite = j.RenvoyeLe is not null; break;
                case InjuryType.Mort:               j.EstMort = false; break;
                // Séquelle : RPM + caractéristique. Le cas « BlessurePersistante
                // avec caractéristique » ne peut plus exister après la migration
                // SeparerBlessurePersistanteEtSequelle.
                case InjuryType.Sequelle when b.StatAffectee.HasValue:
                    j.ManqueSuivantMatch = false;
                    switch (b.StatAffectee.Value)
                    {
                        case AffectedStat.Mouvement:     j.ModMouvement++; break;
                        case AffectedStat.Force:         j.ModForce++; break;
                        case AffectedStat.Agilite:       j.ModAgilite++; break;
                        case AffectedStat.CapacitePasse: j.ModCapacitePasse++; break;
                        case AffectedStat.Armure:        j.ModArmure++; break;
                    }
                    break;
            }
        }
        db.PlayerInjuries.RemoveRange(anciennesBlessures);

        // Haines gagnées sur l'ancienne feuille (#28). HaineSkillId n'est
        // renseigné que si la feuille a réellement ajouté le Trait : une Haine
        // que le joueur avait AVANT ce match n'est donc jamais retirée ici.
        foreach (var old in feuille.RecordsJoueurs.Where(r => !string.IsNullOrEmpty(r.HaineCible)))
        {
            var j = await db.TeamPlayers.FindAsync(old.TeamPlayerId);
            if (j is not null) j.Haines = HaineHelpers.Retirer(j.Haines, old.HaineCible!);
        }
        db.MatchPlayerRecords.RemoveRange(feuille.RecordsJoueurs);
        await db.SaveChangesAsync();

        // Traçabilité de la correction, AVANT d'écraser l'ancien score : c'est ce
        // qui permet de dire au coach « 2-1 est devenu 3-1 » et de lui expliquer
        // pourquoi son après-match est à refaire.
        var ancienScoreDom = feuille.TouchdownsDomicile;
        var ancienScoreExt = feuille.TouchdownsExterieur;
        feuille.CorrigeeLe = DateTime.UtcNow;
        // Une liste vide ne remplace pas la précédente : deux corrections de
        // suite (sans après-match refait entre les deux) gardent la mémoire.
        if (annulesDom.Count > 0) feuille.ChoixAnnulesDomicile = string.Join("\n", annulesDom);
        if (annulesExt.Count > 0) feuille.ChoixAnnulesExterieur = string.Join("\n", annulesExt);
        feuille.ApresMatchRouvertDomicileLe = null;
        feuille.ApresMatchRouvertExterieurLe = null;
        feuille.ScoreAvantCorrectionDomicile  = ancienScoreDom;
        feuille.ScoreAvantCorrectionExterieur = ancienScoreExt;

        // Appliquer la nouvelle feuille
        feuille.TouchdownsDomicile    = feuilleModifiee.TouchdownsDomicile;
        feuille.TouchdownsExterieur   = feuilleModifiee.TouchdownsExterieur;
        feuille.EliminationsDomicile  = feuilleModifiee.EliminationsDomicile;
        feuille.EliminationsExterieur = feuilleModifiee.EliminationsExterieur;
        feuille.GainsDomicile         = feuilleModifiee.GainsDomicile;
        feuille.GainsExterieur        = feuilleModifiee.GainsExterieur;
        feuille.VariationFansDomicile  = feuilleModifiee.VariationFansDomicile;
        feuille.VariationFansExterieur = feuilleModifiee.VariationFansExterieur;
        feuille.NotesCommissaire       = feuilleModifiee.NotesCommissaire;
        feuille.NombreDeTours          = feuilleModifiee.NombreDeTours;

        var gameType = match.Division?.League?.Game?.Type ?? GameType.BloodBowl;
        var baremeModif = BaremePsp.DeLigue(match.Division?.League, gameType);
        foreach (var r in nouveauxRecords)
        {
            r.MatchSheetId = feuille.Id;
            if (!figee && r.PspGagnes <= 0)
                r.PspGagnes = baremeModif.Calculer(r);
            db.MatchPlayerRecords.Add(r);
        }
        await db.SaveChangesAsync();

        await MettreAJourStatsEquipesAsync(match, feuille, nouveauxRecords, figee);
        if (!figee)
        {
            await TraiterBlessuresAsync(nouveauxRecords, matchId);
            // L'ancienne compétence gagnée a été retirée plus haut avec les
            // améliorations rattachées à la feuille (MatchSheetId).
            await AppliquerCompetencesGagneesAsync(nouveauxRecords, feuille.Id);
            await MettreAJourPSPJoueursAsync(nouveauxRecords, matchId);
        }

        // Plancher FINAL, seulement après inversion ET réapplication. Un stock
        // encore négatif ici = la correction a retiré des PSP déjà dépensés
        // ailleurs ; on le ramène à 0 et on le trace pour le commissaire.
        foreach (var j in joueursPsp.Values.Where(j => j.PointsStarPlayer < 0))
        {
            logger.LogWarning(
                "Correction match id={MatchId} : PSP du joueur id={JoueurId} à {Psp} (déjà dépensés), ramenés à 0",
                matchId, j.Id, j.PointsStarPlayer);
            j.PointsStarPlayer = 0;
        }

        match.ScoreDomicile  = feuille.TouchdownsDomicile;
        match.ScoreExterieur = feuille.TouchdownsExterieur;
        // Le commissaire qui modifie = confirmation directe. En mode résurrection
        // il n'y a pas d'après-match : le match reste terminé.
        match.Statut = figee ? MatchStatus.Termine : MatchStatus.ValidationCompetences;
        feuille.ValideParCommissaire = false;
        feuille.ApresMatchDomicileValide = false;
        feuille.ApresMatchExterieurValide = false;
        await db.SaveChangesAsync();

        // Mail DÉDIÉ : « Match confirmé » aurait été trompeur pour un coach qui
        // avait déjà tout validé — il ne comprendrait ni pourquoi recommencer,
        // ni ce qui a changé.
        await EnvoyerEmailCorrectionAsync(match, matchId, ancienScoreDom, ancienScoreExt,
                                          feuille.NotesCommissaire, sansApresMatch: figee);
        logger.LogInformation(
            "Feuille match id={MatchId} modifiée par commissaire id={UserId} : score {AncDom}-{AncExt} → {NouvDom}-{NouvExt}, {NbRecords} joueurs, après-match des deux coaches à refaire",
            matchId, corrigeParId ?? "(inconnu)", ancienScoreDom, ancienScoreExt,
            feuille.TouchdownsDomicile, feuille.TouchdownsExterieur, nouveauxRecords.Count);
        await NotifierMatchAsync(matchId);
        return false;
    }

    /// <summary>
    /// Vrai si la feuille corrigée produit EXACTEMENT les mêmes effets sur les
    /// deux équipes que la feuille en place : mêmes score, éliminations, gains,
    /// fans, et mêmes lignes de joueurs. Le nombre de tours et la note du
    /// commissaire n'entrent pas dans la comparaison : ils ne touchent ni les
    /// joueurs ni la trésorerie. Les lignes sont comparées sur TOUTES leurs
    /// propriétés simples (par réflexion) : un champ ajouté plus tard à
    /// <see cref="MatchPlayerRecord"/> est couvert sans y penser.
    /// </summary>
    public static bool MemesEffetsSurLesEquipes(MatchSheet avant, MatchSheet apres,
        IEnumerable<MatchPlayerRecord> lignesAvant, IEnumerable<MatchPlayerRecord> lignesApres)
    {
        if (avant.TouchdownsDomicile != apres.TouchdownsDomicile
            || avant.TouchdownsExterieur != apres.TouchdownsExterieur
            || avant.EliminationsDomicile != apres.EliminationsDomicile
            || avant.EliminationsExterieur != apres.EliminationsExterieur
            || avant.GainsDomicile != apres.GainsDomicile
            || avant.GainsExterieur != apres.GainsExterieur
            || avant.VariationFansDomicile != apres.VariationFansDomicile
            || avant.VariationFansExterieur != apres.VariationFansExterieur)
            return false;

        var a = lignesAvant.Select(EmpreinteLigne).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var b = lignesApres.Select(EmpreinteLigne).OrderBy(x => x, StringComparer.Ordinal).ToList();
        return a.SequenceEqual(b);
    }

    private static readonly System.Reflection.PropertyInfo[] ProprietesComparees =
        typeof(MatchPlayerRecord).GetProperties()
            .Where(p => p.Name is not (nameof(MatchPlayerRecord.Id) or nameof(MatchPlayerRecord.MatchSheetId)))
            .Where(p => p.PropertyType.IsValueType || p.PropertyType == typeof(string))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToArray();

    private static string EmpreinteLigne(MatchPlayerRecord r) =>
        string.Join("|", ProprietesComparees.Select(p => p.GetValue(r) switch
        {
            null => "",
            string texte => texte.Trim(),   // Haine : « » et null se valent
            var v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)
        }));

    /// <summary>Ce qu'une réouverture ou une correction a défait pour une équipe.</summary>
    /// <param name="Choix">Choix annulés, une ligne chacun, à rappeler au coach.</param>
    /// <param name="Conserves">Recrues qu'on n'a PAS pu retirer (déjà alignées depuis), pour le commissaire.</param>
    public record ApresMatchDefait(List<string> Choix, List<string> Conserves);

    /// <summary>
    /// Un commissaire fait refaire son après-match à UN coach, sans toucher à la
    /// feuille ni à l'adversaire. Les choix de ce coach pour ce match sont
    /// défaits (améliorations, embauches, renvois — voir
    /// <see cref="DefaireApresMatchEquipeAsync"/>), mémorisés pour lui être
    /// rappelés, et le match repasse en phase d'après-match s'il était terminé.
    /// Le service vérifie lui-même l'appelant.
    /// </summary>
    public async Task<ApresMatchDefait> RouvrirApresMatchAsync(
        int matchId, int teamId, string userId, IAuthorizationService auth)
    {
        var match = await db.Matches
            .Include(m => m.EquipeDomicile)
            .Include(m => m.EquipeExterieur)
            .Include(m => m.Division)
            .Include(m => m.Feuille)
            .FirstOrDefaultAsync(m => m.Id == matchId)
            ?? throw new InvalidOperationException("Match introuvable");

        if (match.Division is null || string.IsNullOrEmpty(userId)
            || !await auth.PeutGererLigueAsync(userId, match.Division.LeagueId))
            throw new UnauthorizedAccessException("Seul un commissaire de la ligue peut rouvrir un après-match.");

        var feuille = match.Feuille ?? throw new InvalidOperationException("Feuille introuvable");
        if (feuille.SansEffetEquipe)
            throw new InvalidOperationException("Match en mode résurrection : il n'a pas d'après-match.");
        if (match.Statut is not (MatchStatus.ValidationCompetences or MatchStatus.Termine))
            throw new InvalidOperationException("Ce match n'a pas d'après-match à rouvrir.");

        bool estDomicile = match.EquipeDomicileId == teamId;
        if (!estDomicile && match.EquipeExterieurId != teamId)
            throw new InvalidOperationException("Cette équipe ne participe pas à ce match.");
        if (!(estDomicile ? feuille.ApresMatchDomicileValide : feuille.ApresMatchExterieurValide))
            throw new InvalidOperationException("Cet après-match n'est pas encore validé : rien à rouvrir.");

        var equipe = estDomicile ? match.EquipeDomicile! : match.EquipeExterieur!;

        ApresMatchDefait defait;
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            defait = await DefaireApresMatchEquipeAsync(matchId, feuille.Id, equipe);

            // Une réouverture qui n'annule aucun choix ne vide pas la mémoire
            // d'une correction précédente (même règle que la correction).
            if (estDomicile)
            {
                feuille.ApresMatchDomicileValide = false;
                feuille.ApresMatchRouvertDomicileLe = DateTime.UtcNow;
                if (defait.Choix.Count > 0) feuille.ChoixAnnulesDomicile = string.Join("\n", defait.Choix);
            }
            else
            {
                feuille.ApresMatchExterieurValide = false;
                feuille.ApresMatchRouvertExterieurLe = DateTime.UtcNow;
                if (defait.Choix.Count > 0) feuille.ChoixAnnulesExterieur = string.Join("\n", defait.Choix);
            }
            match.Statut = MatchStatus.ValidationCompetences;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            throw;
        }

        logger.LogInformation(
            "Après-match rouvert par commissaire id={UserId} : équipe id={TeamId}, match id={MatchId}, {Nb} choix annulé(s), {NbConserves} recrue(s) conservée(s)",
            userId, teamId, matchId, defait.Choix.Count, defait.Conserves.Count);
        await EnvoyerEmailReouvertureAsync(match, matchId, equipe);
        await NotifierMatchAsync(matchId);
        return defait;
    }

    /// <summary>
    /// Mail DÉDIÉ au seul coach concerné : ni « Match confirmé » ni « Feuille
    /// corrigée », qu'il croirait avoir déjà reçus.
    /// </summary>
    private async Task EnvoyerEmailReouvertureAsync(Match match, int matchId, Team equipe)
    {
        try
        {
            var urlBase = await settings.GetUrlExterneAsync();
            if (string.IsNullOrEmpty(urlBase) || equipe.CoachId is null) return;
            var email = await db.Users.Where(u => u.Id == equipe.CoachId).Select(u => u.Email).FirstOrDefaultAsync();
            if (email is null) return;

            var dom = match.EquipeDomicile?.Nom ?? "";
            var ext = match.EquipeExterieur?.Nom ?? "";
            await emailSender.EnvoyerNotificationMatchAsync(
                email,
                $"Après-match à refaire ({dom} vs {ext})",
                "Votre après-match a été rouvert",
                $"Un commissaire a rouvert l'après-match de <b>{System.Net.WebUtility.HtmlEncode(equipe.Nom)}</b> "
                + $"pour le match <b>{dom}</b> contre <b>{ext}</b>. La feuille de match ne change pas."
                + "<br/><br/><b>Vos choix d'après-match ont été annulés</b> (améliorations, recrues, renvois, "
                + "relances) ; les PSP et l'or dépensés vous ont été rendus. Vos anciens choix sont "
                + "rappelés sur l'écran.",
                $"{urlBase}/matchs/{matchId}/apres-match", "Refaire mon après-match");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Envoi du mail de réouverture impossible (match id={MatchId})", matchId);
        }
    }

    /// <summary>
    /// Défait les CHOIX d'après-match d'une équipe pour un match :
    /// améliorations, embauches, renvois, relances achetées (familles sans
    /// stock commun autre que la trésorerie, qui ne fait que remonter :
    /// l'ordre entre elles est indifférent). Chemin unique, partagé par la réouverture d'un après-match et par la
    /// correction de feuille. N'enregistre pas : à l'appelant de le faire.
    ///
    /// — Renvoi : le joueur réintègre l'effectif (il reste en retraite
    ///   temporaire s'il y était).
    /// — Embauche (payante ou offerte) : le joueur est supprimé et l'or
    ///   réellement payé est rendu. ⚠️ Une recrue qui a déjà une ligne de
    ///   feuille, une blessure ou une amélioration d'un autre match fait partie
    ///   de l'historique : elle est CONSERVÉE et signalée au commissaire.
    /// — Amélioration : supprimée, PSP dépensés rendus.
    ///
    /// — Relances achetées : retirées du staff, or payé rendu
    ///   (<c>MatchSheet.RelancesAchetees*</c> / <c>CoutRelances*</c>).
    ///
    /// N'est PAS défait : ce qui date d'avant les colonnes de rattachement
    /// (<c>RecruteApresMatchId</c>, <c>RenvoyeApresMatchId</c>, <c>RelancesAchetees*</c>).
    /// Les compétences gagnées EN match ne sont pas des choix : intactes ici.
    /// </summary>
    internal async Task<ApresMatchDefait> DefaireApresMatchEquipeAsync(int matchId, int feuilleId, Team equipe)
    {
        var choix = new List<string>();
        var conserves = new List<string>();

        // 1. Améliorations choisies (décrites d'abord, la liste du coach
        //    commence par elles ; l'ordre d'écriture en base est indifférent,
        //    ces trois familles ne partagent aucun stock).
        var ameliorations = await db.PlayerImprovements
            .Where(pi => pi.MatchSheetId == feuilleId
                      && pi.Type != ImprovementType.CompetenceGagneeEnMatch
                      && pi.TeamPlayer.TeamId == equipe.Id)
            .OrderBy(pi => pi.Id)
            .ToListAsync();
        foreach (var imp in ameliorations)
        {
            var j = await db.TeamPlayers.FindAsync(imp.TeamPlayerId);
            if (j is null) continue;
            choix.Add(await DecrireChoixAnnuleAsync(j, imp));
            await AnnulerAmeliorationAsync(matchId, j, imp);
        }
        db.PlayerImprovements.RemoveRange(ameliorations);
        var idsAnnulees = ameliorations.Select(a => a.Id).ToList();

        // 2. Embauches de cet après-match. RecrueGratuiteMatchId couvre les
        //    recrues offertes d'avant la colonne RecruteApresMatchId.
        var recrues = await db.TeamPlayers
            .Where(j => j.TeamId == equipe.Id
                     && (j.RecruteApresMatchId == matchId || j.RecrueGratuiteMatchId == matchId))
            .OrderBy(j => j.Numero)
            .ToListAsync();
        foreach (var j in recrues)
        {
            var qui = await DecrireJoueurAsync(j);
            var aUnHistorique =
                await db.MatchPlayerRecords.AnyAsync(r => r.TeamPlayerId == j.Id)
                || await db.PlayerInjuries.AnyAsync(b => b.TeamPlayerId == j.Id)
                || await db.PlayerImprovements.AnyAsync(pi => pi.TeamPlayerId == j.Id && !idsAnnulees.Contains(pi.Id));
            if (aUnHistorique)
            {
                conserves.Add(qui);
                logger.LogInformation(
                    "Après-match défait (match id={MatchId}) : recrue {Nom} (id={JoueurId}) conservée, elle a déjà un historique",
                    matchId, j.Nom, j.Id);
                continue;
            }

            var rendu = j.CoutRecrutementPaye ?? 0;
            equipe.Tresorerie += rendu;
            choix.Add(rendu > 0
                ? $"Recrue : {qui} — {rendu.ToString("N0", CultureFr)} po rendus"
                : $"Recrue offerte : {qui}");
            db.TeamPlayerSkills.RemoveRange(await db.TeamPlayerSkills.Where(c => c.TeamPlayerId == j.Id).ToListAsync());
            db.TeamPlayers.Remove(j);
            logger.LogInformation(
                "Après-match défait (match id={MatchId}) : recrue {Nom} (id={JoueurId}) retirée, {Rendu} po rendus à l'équipe id={TeamId}",
                matchId, j.Nom, j.Id, rendu, equipe.Id);
        }

        // 3. Renvois de cet après-match.
        var renvoyes = await db.TeamPlayers
            .Where(j => j.TeamId == equipe.Id && j.RenvoyeApresMatchId == matchId)
            .OrderBy(j => j.Numero)
            .ToListAsync();
        foreach (var j in renvoyes)
        {
            // Il pouvait être en retraite temporaire AVANT son renvoi : il y reste.
            j.EstRetraite = await db.PlayerInjuries
                .AnyAsync(b => b.TeamPlayerId == j.Id && b.Type == InjuryType.RetraiteTemporaire);
            j.RenvoyeLe = null;
            j.RenvoyeApresMatchId = null;
            choix.Add($"Renvoi : {await DecrireJoueurAsync(j)}");
            logger.LogInformation(
                "Après-match défait (match id={MatchId}) : renvoi de {Nom} (id={JoueurId}) annulé",
                matchId, j.Nom, j.Id);
        }

        // 4. Relances achetées à cet après-match : retirées du staff, or payé rendu.
        var feuille = await db.MatchSheets.FirstAsync(f => f.Id == feuilleId);
        var estDomicile = await db.Matches.Where(m => m.Id == matchId)
            .Select(m => m.EquipeDomicileId == equipe.Id).FirstAsync();
        var achetees = estDomicile ? feuille.RelancesAcheteesDomicile : feuille.RelancesAcheteesExterieur;
        if (achetees > 0)
        {
            var paye = estDomicile ? feuille.CoutRelancesDomicile : feuille.CoutRelancesExterieur;
            var retirees = await TeamService.RetirerRelancesAsync(db, equipe, achetees);
            // Staff réduit entre-temps par un commissaire : on ne rend que la
            // part des relances effectivement retirées.
            var rendu = retirees == achetees ? paye : paye / achetees * retirees;
            equipe.Tresorerie += rendu;
            if (retirees > 0)
                choix.Add($"{(retirees > 1 ? "Relances" : "Relance")} : {retirees} — {rendu.ToString("N0", CultureFr)} po rendus");
            if (estDomicile) { feuille.RelancesAcheteesDomicile = 0; feuille.CoutRelancesDomicile = 0; }
            else { feuille.RelancesAcheteesExterieur = 0; feuille.CoutRelancesExterieur = 0; }
            logger.LogInformation(
                "Après-match défait (match id={MatchId}) : {Nb} relance(s) retirée(s) sur {Achetees}, {Rendu} po rendus à l'équipe id={TeamId}",
                matchId, retirees, achetees, rendu, equipe.Id);
        }

        return new ApresMatchDefait(choix, conserves);
    }

    static readonly System.Globalization.CultureInfo CultureFr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>
    /// Inverse UNE amélioration sur son joueur : PSP dépensés rendus, bonus de
    /// caractéristique retiré, compétence acquise supprimée. La ligne
    /// <see cref="PlayerImprovement"/> elle-même est supprimée par l'appelant.
    /// La valeur du joueur n'est pas stockée (ValeurJoueurCalculator) : rien
    /// d'autre à décrémenter.
    /// </summary>
    private async Task AnnulerAmeliorationAsync(int matchId, TeamPlayer j, PlayerImprovement imp)
    {
        // R4 : sans cette restitution la dépense serait perdue.
        j.PointsStarPlayer += imp.PspDepensee;
        if (imp.PspDepensee != 0)
            logger.LogInformation(
                "PSP match id={MatchId} : {Nom} (id={JoueurId}) amélioration annulée, +{Rendus} rendus → stock {Stock}",
                matchId, j.Nom, j.Id, imp.PspDepensee, j.PointsStarPlayer);

        switch (imp.StatAmelioree)
        {
            case AffectedStat.Mouvement: j.ModMouvement--; break;
            case AffectedStat.Force: j.ModForce--; break;
            case AffectedStat.Agilite: j.ModAgilite--; break;
            case AffectedStat.CapacitePasse: j.ModCapacitePasse--; break;
            case AffectedStat.Armure: j.ModArmure--; break;
        }

        if (imp.SkillId.HasValue)
        {
            var skillAcquise = await db.TeamPlayerSkills.FirstOrDefaultAsync(
                tps => tps.TeamPlayerId == imp.TeamPlayerId
                    && tps.SkillId == imp.SkillId.Value
                    && !tps.EstCompetenceDepart);
            if (skillAcquise is not null)
                db.TeamPlayerSkills.Remove(skillAcquise);
        }
    }

    private async Task<string> DecrireJoueurAsync(TeamPlayer joueur)
    {
        var poste = await db.PlayerPositions.Where(p => p.Id == joueur.PlayerPositionId)
            .Select(p => p.Nom).FirstOrDefaultAsync() ?? "";
        return joueur.Nom == $"#{joueur.Numero}"
            ? $"#{joueur.Numero} {poste}".Trim()
            : $"#{joueur.Numero} {joueur.Nom.Trim()} ({poste})";
    }

    private async Task<string> DecrireChoixAnnuleAsync(TeamPlayer joueur, PlayerImprovement imp)
    {
        var qui = await DecrireJoueurAsync(joueur);

        string quoi;
        if (imp.SkillId is int skillId)
            quoi = await db.Skills.Where(k => k.Id == skillId).Select(k => k.Nom).FirstOrDefaultAsync() ?? "compétence";
        else if (imp.StatAmelioree is AffectedStat stat)
            quoi = $"+1 {BlessureHelpers.AbregeStat(stat)}";
        else
            quoi = "amélioration";

        var nature = imp.Type switch
        {
            ImprovementType.AleaPrimaire        => "principale au hasard",
            ImprovementType.SelectionPrimaire   => "principale choisie",
            ImprovementType.AleaSecondaire      => "secondaire au hasard",
            ImprovementType.SelectionSecondaire => "secondaire choisie",
            _                                   => "caractéristique"
        };
        return $"{qui} : {quoi} — {nature}, {imp.PspDepensee} PSP";
    }

    // ⚠️ GetMatchsEnAttenteValidationAsync retirée avec la validation commissaire :
    // elle listait les matchs « en attente du commissaire », notion abandonnée.

    // Calcul simplifié des gains d'après-match selon les règles LRB
    public static (int gainsDomicile, int gainsExterieur) CalculerGains(
        int tdDomicile, int tdExterieur, int fansDomicile, int fansExterieur)
    {
        // Revenus de base : affluence * 10000 (simulé avec fans)
        var affluence = (fansDomicile + fansExterieur) * 5;
        var revenusBase = (int)(affluence * 10_000 * 0.5); // moitié pour chaque équipe simplifiée

        var gainsDomicile = revenusBase + tdDomicile * 10_000;
        var gainsExterieur = revenusBase + tdExterieur * 10_000;

        return (gainsDomicile, gainsExterieur);
    }
}
