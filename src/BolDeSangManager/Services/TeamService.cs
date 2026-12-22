using BolDeSangManager.Data;
using BolDeSangManager.Data.Enums;
using BolDeSangManager.Data.Models;
using BolDeSangManager.Data.Seeding;
using BolDeSangManager.Helpers;
using Microsoft.EntityFrameworkCore;

namespace BolDeSangManager.Services;

public class TeamService(ApplicationDbContext db, ILogger<TeamService> logger)
{
    public async Task<List<TeamType>> GetTypesEquipesAsync(int gameId) =>
        await db.TeamTypes
            .Include(t => t.Postes)
            .Where(t => t.GameId == gameId)
            .OrderBy(t => t.Nom)
            .ToListAsync();

    public async Task<List<TeamType>> GetTypesEquipesParVersionAsync(int versionId) =>
        await db.TeamTypes
            .Include(t => t.Postes)
            // Règles spéciales : affichées dès le choix de la race, c'est un
            // critère de décision pour le coach.
            .Include(t => t.ReglesSpecialesListe).ThenInclude(l => l.SpecialRule)
            .Where(t => t.RulesVersionId == versionId)
            .OrderBy(t => t.Nom)
            .ToListAsync();

    public async Task<TeamType?> GetTeamTypeAvecPostesAsync(int teamTypeId) =>
        await db.TeamTypes
            .Include(t => t.Postes)
                .ThenInclude(p => p.CompetencesDepart)
                .ThenInclude(pps => pps.Skill)
            .Include(t => t.Postes)
                .ThenInclude(p => p.AccesCategories)
                .ThenInclude(a => a.SkillCategoryDef)
            .Include(t => t.LimitesMotsCles)
            .Include(t => t.ReglesSpecialesListe).ThenInclude(l => l.SpecialRule)
            .FirstOrDefaultAsync(t => t.Id == teamTypeId);

    // ── « Favori de… » : divinité de l'équipe (LRB p.93) ─────────────────────

    /// <summary>
    /// Divinités que la RACE autorise, d'après la règle « Favori de… »
    /// rattachée à sa fiche. Liste vide = la race n'est pas concernée.
    ///
    /// Le cadre est défini une fois en admin (options cochées sur la fiche
    /// d'équipe) ; le commissaire choisit ensuite pour chaque équipe dans cette
    /// liste. Un cas particulier se règle en élargissant les options de la race,
    /// pas en rattachant une règle à une équipe isolée.
    /// </summary>
    public async Task<List<string>> GetOptionsDiviniteAsync(int teamTypeId)
    {
        var lien = await db.TeamTypeSpecialRules
            .Include(l => l.SpecialRule)
            .FirstOrDefaultAsync(l => l.TeamTypeId == teamTypeId
                                   && l.SpecialRule.Code == SpecialRuleCodes.FavoriDe);

        if (lien is null) return [];

        return lien.OptionsChoix
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    /// <summary>
    /// Enregistre la divinité d'une équipe. Action de COMMISSAIRE.
    /// </summary>
    /// <param name="divinite">
    /// Doit appartenir aux options de la race. Chaîne vide = effacer le choix.
    /// Validé ICI : une valeur postée depuis un écran n'est jamais digne de foi.
    /// </param>
    public async Task DefinirDiviniteAsync(int teamId, string divinite)
    {
        var equipe = await db.Teams.FirstOrDefaultAsync(t => t.Id == teamId)
            ?? throw new InvalidOperationException("Équipe introuvable.");

        if (string.IsNullOrWhiteSpace(divinite))
        {
            equipe.DiviniteChoisie = string.Empty;
            await db.SaveChangesAsync();
            return;
        }

        var options = await GetOptionsDiviniteAsync(equipe.TeamTypeId);
        if (options.Count == 0)
            throw new InvalidOperationException(
                "Cette équipe n'a pas la règle spéciale « Favori de… » : aucune divinité ne peut lui être attribuée.");

        var choisie = options.FirstOrDefault(o => o.Equals(divinite.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"« {divinite} » ne fait pas partie des divinités autorisées pour cette race ({string.Join(", ", options)}).");

        // On enregistre la forme canonique de la liste, pas la saisie brute.
        equipe.DiviniteChoisie = choisie;
        await db.SaveChangesAsync();
        logger.LogInformation("Divinité définie pour l'équipe id={TeamId} : {Divinite}", teamId, choisie);
    }

    public async Task<Team?> GetEquipeAsync(int teamId) =>
        await db.Teams
            .Include(t => t.Coach)
            .Include(t => t.TeamType).ThenInclude(tt => tt.Game)
            // Règles spéciales de la race : affichées sur la feuille d'équipe
            // et sur le PDF. Sans ce Include, elles disparaîtraient en silence.
            .Include(t => t.TeamType).ThenInclude(tt => tt.ReglesSpecialesListe).ThenInclude(l => l.SpecialRule)
            // RulesVersion : porte le barème des améliorations, dont dépend la
            // valeur CALCULÉE de chaque joueur (ValeurJoueurCalculator). Sans ce
            // Include, le barème retombe sur le LRB par défaut en silence.
            .Include(t => t.League).ThenInclude(l => l.RulesVersion).ThenInclude(v => v.PaliersAmelioration)
            .Include(t => t.Joueurs)
                .ThenInclude(j => j.PlayerPosition)
                    .ThenInclude(pp => pp.CompetencesDepart)
                    .ThenInclude(pps => pps.Skill)
                    .ThenInclude(s => s!.SkillCategoryDef)
            .Include(t => t.Joueurs)
                .ThenInclude(j => j.PlayerPosition)
                    .ThenInclude(pp => pp.AccesCategories)
                    .ThenInclude(a => a.SkillCategoryDef)
            .Include(t => t.Joueurs)
                .ThenInclude(j => j.Competences.Where(c => !c.EstCompetenceDepart))
                .ThenInclude(c => c.Skill)
                .ThenInclude(s => s!.SkillCategoryDef)
            .Include(t => t.Joueurs)
                .ThenInclude(j => j.Blessures)
            // Améliorations + leur compétence (drapeau Élite) : la valeur du
            // joueur est RECALCULÉE depuis elles. Un Include manquant donnerait
            // une valeur fausse sans la moindre erreur.
            .Include(t => t.Joueurs)
                .ThenInclude(j => j.Improvements)
                .ThenInclude(i => i.Skill)
            // Staff : indispensable au calcul de VEA, qui vaudrait sinon zéro.
            .Include(t => t.Staff).ThenInclude(s => s.LeagueStaffType)
            // Stars recrutées (saisie libre) : affichées et comptées dans la VEA.
            .Include(t => t.CoupsDePouce).ThenInclude(c => c.Inducement)
            .Include(t => t.CoupsDePouce).ThenInclude(c => c.StarPlayer)
            .FirstOrDefaultAsync(t => t.Id == teamId);

    public async Task<List<Team>> GetEquipesCoachAsync(string coachId) =>
        await db.Teams
            .Include(t => t.TeamType).ThenInclude(tt => tt.Game)
            .Include(t => t.League).ThenInclude(l => l.RulesVersion).ThenInclude(v => v.PaliersAmelioration)
            .Include(t => t.Joueurs.Where(j => !j.EstMort && !j.EstRetraite))
                .ThenInclude(j => j.PlayerPosition)
            .Include(t => t.Joueurs.Where(j => !j.EstMort && !j.EstRetraite))
                .ThenInclude(j => j.Improvements).ThenInclude(i => i.Skill)
            .Include(t => t.Staff).ThenInclude(s => s.LeagueStaffType)
            .Include(t => t.CoupsDePouce).ThenInclude(c => c.Inducement)
            .Include(t => t.CoupsDePouce).ThenInclude(c => c.StarPlayer)
            .Where(t => t.CoachId == coachId)
            .OrderByDescending(t => t.CreeLe)
            .ToListAsync();

    public async Task<List<Team>> GetEquipesLigueAsync(int ligueId) =>
        await db.Teams
            .Include(t => t.Coach)
            .Include(t => t.TeamType)
            .Include(t => t.Division)
            .Include(t => t.League).ThenInclude(l => l.RulesVersion).ThenInclude(v => v.PaliersAmelioration)
            .Include(t => t.Joueurs.Where(j => !j.EstMort && !j.EstRetraite))
                .ThenInclude(j => j.PlayerPosition)
            .Include(t => t.Joueurs.Where(j => !j.EstMort && !j.EstRetraite))
                .ThenInclude(j => j.Improvements).ThenInclude(i => i.Skill)
            .Include(t => t.Staff).ThenInclude(s => s.LeagueStaffType)
            .Include(t => t.CoupsDePouce).ThenInclude(c => c.Inducement)
            .Include(t => t.CoupsDePouce).ThenInclude(c => c.StarPlayer)
            .Where(t => t.LeagueId == ligueId)
            .OrderByDescending(t => t.PointsLigue)
            .ToListAsync();

    /// <param name="staff">
    /// Quantités de staff par identifiant de LeagueStaffType. Les bornes de
    /// création (min/max) sont vérifiées ici, pas seulement dans l'UI.
    /// </param>
    /// <param name="coupsDePouce">
    /// Coups de pouce (id → quantité, prix saisi, star) — ligue en saisie libre
    /// uniquement. Voir <see cref="CoupsDePouceEquipe.ValiderAsync"/>.
    /// </param>
    public async Task<Team> CreerEquipeAsync(
        Team equipe,
        List<(int positionId, string nom, int numero)> joueurs,
        IReadOnlyDictionary<int, int>? staff = null,
        IReadOnlyDictionary<int, CoupDePouceSaisi>? coupsDePouce = null)
    {
        var ligue = await db.Leagues.FirstOrDefaultAsync(l => l.Id == equipe.LeagueId)
            ?? throw new InvalidOperationException("Ligue introuvable");
        if (!DisplayHelpers.InscriptionOuverte(ligue.Statut, ligue.Format))
            throw new InvalidOperationException("Création d'équipe possible uniquement en phase Inscription.");

        var teamType = await GetTeamTypeAvecPostesAsync(equipe.TeamTypeId)
            ?? throw new InvalidOperationException("Type d'équipe introuvable");

        // Saisie libre (#29) : les limites de composition ne sont qu'un
        // avertissement, affiché par l'écran.
        if (!ligue.SaisieLibre)
            ValiderRoster(teamType, joueurs);
        var tresorerieSaisie = equipe.Tresorerie;
        var cdp = await ValiderCoupsDePouceAsync(ligue, teamType.Id, coupsDePouce);

        // « Favori de… » : quand la race n'autorise qu'une seule divinité, elle
        // est IMPOSÉE — on l'assigne sans rien demander (Pestiférés → Nurgle).
        // Plusieurs options = c'est au commissaire de trancher, le champ reste
        // vide jusque-là. Une valeur postée par l'écran n'est jamais reprise
        // telle quelle.
        var optionsDivinite = teamType.ReglesSpecialesListe
            .FirstOrDefault(l => l.SpecialRule?.Code == SpecialRuleCodes.FavoriDe)
            ?.OptionsChoix
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            ?? [];

        equipe.DiviniteChoisie = optionsDivinite.Length == 1 ? optionsDivinite[0] : string.Empty;

        equipe.CreeLe = DateTime.UtcNow;
        db.Teams.Add(equipe);
        await db.SaveChangesAsync();

        // Staff : validé contre les bornes de la ligue (min/max à la création).
        // Le coût retourné exclut les minimums, compris de base dans l'équipe.
        var coutStaff = await AppliquerStaffAsync(equipe, staff ?? new Dictionary<int, int>(),
            aLaCreation: true, libre: ligue.SaisieLibre);

        // Trésorerie recalculée par le SERVEUR : l'écran la propose, mais la
        // valeur postée ne fait pas foi (elle est modifiable côté client).
        // Saisie libre : c'est l'inverse, la trésorerie EST la saisie du coach
        // (une équipe qui a déjà vécu arrive avec sa caisse).
        if (ligue.SaisieLibre)
        {
            equipe.Tresorerie = SaisieLibreRegles.ValiderTresorerie(tresorerieSaisie);
        }
        else
        {
            var coutJoueurs = joueurs.Sum(j => teamType.Postes.First(p => p.Id == j.positionId).Cout);
            equipe.Tresorerie = ligue.BudgetDepart - coutJoueurs - coutStaff;
            if (equipe.Tresorerie < 0)
                throw new InvalidOperationException("Budget dépassé : le coût de l'équipe excède le budget de départ.");
        }

        foreach (var (positionId, nom, numero) in joueurs)
        {
            var position = teamType.Postes.First(p => p.Id == positionId);
            var joueur = new TeamPlayer
            {
                TeamId = equipe.Id,
                PlayerPositionId = positionId,
                Nom = string.IsNullOrWhiteSpace(nom) ? $"#{numero}" : nom,
                Numero = numero,
                RecruteLe = DateTime.UtcNow
            };
            db.TeamPlayers.Add(joueur);
            await db.SaveChangesAsync();

            AjouterCompetencesDepart(joueur.Id, position.CompetencesDepart);
        }

        CoupsDePouceEquipe.Appliquer(db, equipe.Id, [], cdp);

        await db.SaveChangesAsync();
        logger.LogInformation("Équipe créée : {NomEquipe} (id={Id}), {NbJoueurs} joueurs initiaux", equipe.Nom, equipe.Id, joueurs.Count);
        return equipe;
    }

    /// <summary>
    /// Le roster d'une équipe peut-il encore être refondu (modification complète
    /// ou suppression) ?
    ///
    /// En phase Inscription : oui, rien n'a commencé.
    /// En format Open la ligue reste ouverte indéfiniment, mais autoriser la
    /// refonte à vie effacerait des joueurs déjà présents dans des feuilles de
    /// match validées. On la limite donc aux équipes qui n'ont pas encore joué :
    /// une équipe fraîchement inscrite peut corriger son roster, une équipe
    /// engagée est figée comme dans les autres formats.
    /// </summary>
    private async Task<bool> RosterEncoreEditableAsync(Team equipe)
    {
        if (equipe.League!.Statut == LeagueStatus.Inscription) return true;
        if (!DisplayHelpers.SansCalendrier(equipe.League.Format)) return false;
        if (equipe.League.Statut == LeagueStatus.Termine) return false;

        var aJoue = await db.Matches.AnyAsync(m =>
            (m.EquipeDomicileId == equipe.Id || m.EquipeExterieurId == equipe.Id)
            && m.Statut != MatchStatus.Programme);
        return !aJoue;
    }

    /// <summary>Catalogue des coups de pouce d'une version (saisie libre : tous proposés).</summary>
    public async Task<List<Inducement>> GetCoupsDePouceCatalogueAsync(int versionId) =>
        await db.Inducements.Where(i => i.RulesVersionId == versionId)
            .OrderBy(i => i.Ordre).ThenBy(i => i.Nom).ToListAsync();

    /// <summary>Stars du catalogue qu'une race peut recruter (saisie libre).</summary>
    public Task<List<StarPlayer>> GetStarPlayersRecrutablesAsync(int teamTypeId) =>
        StarPlayerRecrutement.AccessiblesAsync(db, teamTypeId);

    /// <summary>
    /// Coups de pouce voulus à la création ou à la refonte : refusés hors saisie
    /// libre, validés contre le catalogue de la version sinon.
    /// </summary>
    private async Task<List<CoupDePouceValide>> ValiderCoupsDePouceAsync(
        League ligue, int teamTypeId, IReadOnlyDictionary<int, CoupDePouceSaisi>? coupsDePouce,
        IReadOnlyCollection<int>? starsDejaDetenues = null)
    {
        if (coupsDePouce is null || coupsDePouce.Values.All(v => v.Quantite == 0)) return [];
        if (!ligue.SaisieLibre)
            throw new InvalidOperationException("Les coups de pouce ne s'attachent à une équipe que dans une ligue en saisie libre.");
        return await CoupsDePouceEquipe.ValiderAsync(db, ligue.RulesVersionId, teamTypeId, coupsDePouce, starsDejaDetenues);
    }

    /// <summary>
    /// Écrit les quantités de staff d'une équipe, en validant les bornes de la
    /// ligue. Un type absent du dictionnaire est remis à zéro : l'écran envoie
    /// toujours l'état complet.
    /// </summary>
    /// <returns>
    /// Coût FACTURÉ du staff (minimums inclus déduits) quand
    /// <paramref name="aLaCreation"/> est vrai, sinon 0. Voir
    /// <see cref="StaffService.UnitesFacturees"/>.
    /// </returns>
    /// <param name="libre">
    /// Saisie libre (#29) : seuls le négatif et un staff absent de la ligue sont
    /// refusés ; minimums, maximums et plafonds ne s'appliquent plus.
    /// </param>
    internal async Task<int> AppliquerStaffAsync(
        Team equipe, IReadOnlyDictionary<int, int> staff, bool aLaCreation, bool libre = false)
    {
        var typesLigue = await db.LeagueStaffTypes
            .Where(l => l.LeagueId == equipe.LeagueId)
            .ToListAsync();

        var teamType = await db.TeamTypes.FirstOrDefaultAsync(t => t.Id == equipe.TeamTypeId);
        var coutFacture = 0;

        var lignes = await db.TeamStaffs
            .Where(t => t.TeamId == equipe.Id)
            .ToListAsync();

        foreach (var type in typesLigue)
        {
            var voulu = staff.TryGetValue(type.Id, out var q) ? q : 0;

            if (voulu < 0)
                throw new InvalidOperationException("Une quantité de staff ne peut pas être négative.");
            if (!type.EstActif && voulu > 0)
                throw new InvalidOperationException($"« {type.Nom} » n'est pas disponible dans cette ligue.");

            if (aLaCreation && !libre)
            {
                if (voulu < type.MinCreation)
                    throw new InvalidOperationException(
                        $"« {type.Nom} » : minimum {type.MinCreation} à la création de l'équipe.");
                if (voulu > type.MaxCreation)
                    throw new InvalidOperationException(
                        $"« {type.Nom} » : maximum {type.MaxCreation} à la création de l'équipe.");
            }

            if (!libre && type.MaxLigue is int plafond && voulu > plafond)
                throw new InvalidOperationException(
                    $"« {type.Nom} » : plafond de {plafond} atteint pour cette ligue.");

            // Le minimum imposé par les règles est COMPRIS DE BASE dans l'équipe :
            // il n'est pas décompté du budget de départ. Il compte en revanche
            // toujours dans la VEA, qui somme la quantité totale.
            if (aLaCreation)
                coutFacture += StaffService.CoutFactureCreation(type, teamType, voulu);

            var ligne = lignes.FirstOrDefault(l => l.LeagueStaffTypeId == type.Id);
            if (ligne is null)
            {
                if (voulu > 0)
                    db.TeamStaffs.Add(new TeamStaff
                    {
                        TeamId = equipe.Id, LeagueStaffTypeId = type.Id, Quantite = voulu
                    });
            }
            else
            {
                ligne.Quantite = voulu;
            }

            // Colonnes historiques tenues en miroir : les exports et écrans qui
            // les lisent encore restent cohérents.
            switch (type.Nom)
            {
                case StaffService.NomFans:         equipe.FansDevoues = voulu; break;
                case StaffService.NomRelances:     equipe.NombreRelances = voulu; break;
                case StaffService.NomCoachs:       equipe.NombreCoachsAssistants = voulu; break;
                case StaffService.NomCheerleaders: equipe.NombreCheerleaders = voulu; break;
                case StaffService.NomApothicaire:  equipe.Apothicaire = voulu > 0; break;
            }
        }

        await db.SaveChangesAsync();
        return coutFacture;
    }

    /// <param name="staff">
    /// Quantités par identifiant de LeagueStaffType. Remplace les anciens
    /// paramètres relances/fans/coachs/cheerleaders/apothicaire : le staff est
    /// désormais une liste ouverte définie dans les règles.
    /// </param>
    public async Task<Team> ModifierEquipeAsync(
        int teamId,
        string coachId,
        string nouveauNom,
        int tresorerie,
        IReadOnlyDictionary<int, int> staff,
        List<(int positionId, string nom, int numero)> joueurs,
        IReadOnlyDictionary<int, CoupDePouceSaisi>? coupsDePouce = null)
    {
        var equipe = await db.Teams
            .Include(t => t.League)
            .Include(t => t.Joueurs).ThenInclude(j => j.Competences)
            .Include(t => t.Joueurs).ThenInclude(j => j.Blessures)
            .Include(t => t.Joueurs).ThenInclude(j => j.Improvements)
            .Include(t => t.CoupsDePouce).ThenInclude(c => c.Inducement)
            .Include(t => t.CoupsDePouce).ThenInclude(c => c.StarPlayer)
            .FirstOrDefaultAsync(t => t.Id == teamId)
            ?? throw new InvalidOperationException("Équipe introuvable");

        if (equipe.CoachId != coachId)
            throw new InvalidOperationException("Vous n'êtes pas le coach de cette équipe.");
        if (equipe.League is null || !await RosterEncoreEditableAsync(equipe))
            throw new InvalidOperationException("Modification possible uniquement en phase Inscription.");
        // Saisie libre : compétences, PSP, blessures… saisis à la main avant le
        // lancement seraient effacés par la recréation du roster (signalement
        // « Coupe »). L'équipe se modifie alors sans être refaite.
        if (equipe.League.SaisieLibre && equipe.Joueurs.Any(SaisieLibreRegles.PorteDesAcquis))
            throw new InvalidOperationException(
                "Des joueurs ont déjà des compétences, PSP ou blessures : l'équipe ne peut plus être refaite, modifiez-la joueur par joueur.");
        // Refonte = suppression puis recréation du roster : elle effacerait
        // PSP, compétences et blessures d'une équipe importée.
        if (equipe.ImporteeDeTeamId is not null)
            throw new InvalidOperationException(
                "Une équipe importée ne peut pas être refaite : modifiez-la joueur par joueur.");

        var teamType = await GetTeamTypeAvecPostesAsync(equipe.TeamTypeId)
            ?? throw new InvalidOperationException("Type d'équipe introuvable");

        var libre = equipe.League!.SaisieLibre;
        if (!libre)
            ValiderRoster(teamType, joueurs);
        if (libre)
            SaisieLibreRegles.ValiderTresorerie(tresorerie);
        // null = l'écran ne touche pas aux coups de pouce ; sinon l'état complet.
        var cdp = coupsDePouce is null ? null
            : await ValiderCoupsDePouceAsync(equipe.League, teamType.Id, coupsDePouce,
                equipe.CoupsDePouce.Select(c => c.StarPlayerId).OfType<int>().ToList());

        // Supprimer l'ancien roster (compétences puis joueurs)
        var anciennesCompetences = equipe.Joueurs.SelectMany(j => j.Competences).ToList();
        if (anciennesCompetences.Count > 0)
            db.TeamPlayerSkills.RemoveRange(anciennesCompetences);
        if (equipe.Joueurs.Count > 0)
            db.TeamPlayers.RemoveRange(equipe.Joueurs);

        equipe.Nom = nouveauNom;
        await db.SaveChangesAsync();

        var coutStaff = await AppliquerStaffAsync(equipe, staff, aLaCreation: true, libre: libre);

        // Même recalcul serveur qu'à la création (le paramètre tresorerie posté
        // par l'écran n'est qu'indicatif) : minimums de staff non facturés.
        // Saisie libre : la trésorerie saisie fait foi.
        if (libre)
        {
            equipe.Tresorerie = tresorerie;
        }
        else
        {
            var coutJoueurs = joueurs.Sum(j => teamType.Postes.First(p => p.Id == j.positionId).Cout);
            equipe.Tresorerie = equipe.League!.BudgetDepart - coutJoueurs - coutStaff;
            if (equipe.Tresorerie < 0)
                throw new InvalidOperationException("Budget dépassé : le coût de l'équipe excède le budget de départ.");
        }


        // Recréer le roster
        foreach (var (positionId, nom, numero) in joueurs)
        {
            var position = teamType.Postes.First(p => p.Id == positionId);
            var joueur = new TeamPlayer
            {
                TeamId = equipe.Id,
                PlayerPositionId = positionId,
                Nom = string.IsNullOrWhiteSpace(nom) ? $"#{numero}" : nom,
                Numero = numero,
                RecruteLe = DateTime.UtcNow
            };
            db.TeamPlayers.Add(joueur);
            await db.SaveChangesAsync();

            AjouterCompetencesDepart(joueur.Id, position.CompetencesDepart);
        }

        if (cdp is not null)
            CoupsDePouceEquipe.Appliquer(db, equipe.Id, equipe.CoupsDePouce, cdp);

        await db.SaveChangesAsync();
        logger.LogInformation("Équipe modifiée : {NomEquipe} (id={Id}), {NbJoueurs} joueurs", equipe.Nom, equipe.Id, joueurs.Count);
        return equipe;
    }

    public async Task SupprimerEquipeAsync(int teamId, string coachId)
    {
        var equipe = await db.Teams
            .Include(t => t.League)
            .Include(t => t.Joueurs).ThenInclude(j => j.Competences)
            .FirstOrDefaultAsync(t => t.Id == teamId)
            ?? throw new InvalidOperationException("Équipe introuvable");

        if (equipe.CoachId != coachId)
            throw new InvalidOperationException("Vous n'êtes pas le coach de cette équipe.");
        if (equipe.League is null || !await RosterEncoreEditableAsync(equipe))
            throw new InvalidOperationException("Suppression possible uniquement en phase Inscription.");

        var competences = equipe.Joueurs.SelectMany(j => j.Competences).ToList();
        if (competences.Count > 0)
            db.TeamPlayerSkills.RemoveRange(competences);
        if (equipe.Joueurs.Count > 0)
            db.TeamPlayers.RemoveRange(equipe.Joueurs);
        db.Teams.Remove(equipe);
        await db.SaveChangesAsync();

        logger.LogInformation("Équipe supprimée : {NomEquipe} (id={Id})", equipe.Nom, equipe.Id);
    }

    private static void ValiderRoster(TeamType teamType, List<(int positionId, string nom, int numero)> joueurs)
    {
        // Limites par poste (quantité max)
        foreach (var (posId, _, _) in joueurs)
        {
            var pos = teamType.Postes.FirstOrDefault(p => p.Id == posId)
                ?? throw new InvalidOperationException($"Poste {posId} introuvable");
            var countPoste = joueurs.Count(j => j.positionId == posId);
            if (countPoste > pos.QuantiteMax)
                throw new InvalidOperationException($"Limite dépassée pour {pos.Nom} : maximum {pos.QuantiteMax} par équipe.");
        }

        // Limites par mot-clé (ex : max 3 Gros Bras pour Renégats du Chaos)
        if (teamType.LimitesMotsCles.Count > 0)
        {
            var keywordsParPosition = teamType.Postes.ToDictionary(
                p => p.Id,
                p => p.MotsCles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .ToHashSet(StringComparer.OrdinalIgnoreCase));

            foreach (var limite in teamType.LimitesMotsCles)
            {
                var count = joueurs.Count(j =>
                    keywordsParPosition.TryGetValue(j.positionId, out var kws) && kws.Contains(limite.MotCle));
                if (count > limite.Max)
                    throw new InvalidOperationException(
                        $"Limite « {limite.MotCle} » dépassée : maximum {limite.Max} joueurs avec ce mot-clé.");
            }
        }
    }

    /// <summary>
    /// Retire le titre à un capitaine mort ou retraité. Appelé après
    /// l'après-match : sans ça, la compétence resterait affichée sur un joueur
    /// absent de l'effectif.
    /// </summary>
    public async Task NettoyerCapitaineAsync(int teamId)
    {
        var perimes = await db.TeamPlayers
            .Where(p => p.TeamId == teamId && p.EstCapitaine && (p.EstMort || p.EstRetraite))
            .ToListAsync();

        if (perimes.Count == 0) return;

        foreach (var p in perimes)
            p.EstCapitaine = false;

        await db.SaveChangesAsync();
        logger.LogInformation(
            "Capitaine retiré (joueur mort ou retraité) pour l'équipe id={TeamId}", teamId);
    }

    /// <summary>
    /// Achat de relances APRÈS la création (après-match, phase de repos) : un
    /// seul chemin pour les deux. Écrit la ligne de staff « Relances » de la
    /// ligue — ce que lisent la VEA, la fiche et le PDF — et tient la colonne
    /// historique en miroir. Prix : celui de la race ×
    /// <see cref="StaffService.MultiplicateurPrixRelanceEnCours"/>. Plafond :
    /// <c>MaxLigue</c> du staff de la ligue (null = aucun). Saisie libre : ni
    /// contrôle de fonds ni plafond, le débit reste.
    /// </summary>
    /// <summary>
    /// Renvoi de joueurs à l'après-match (LRB, « Embauches, Renvois et
    /// Retraites Temporaires », étape 3) — VÉRIFICATION seule, rien n'est
    /// écrit : l'appelant la fait passer AVANT toute autre écriture, puis
    /// applique avec <see cref="AppliquerRenvois"/>.
    ///
    /// Refus si le renvoi laisse moins de <c>MinJoueursApresRenvoi</c> joueurs
    /// éligibles pour le prochain match (présents, sans « rate le prochain
    /// match ») ; les recrues du même après-match comptent, l'embauche (étape 2)
    /// précédant le renvoi. Saisie libre : aucun minimum, comme toute règle de
    /// composition.
    /// </summary>
    public async Task<List<TeamPlayer>> VerifierRenvoisAsync(int teamId, IReadOnlyCollection<int> joueurIds, int recruesAjoutees)
    {
        if (joueurIds.Count == 0) return [];
        var equipe = await db.Teams
            .Include(t => t.League).ThenInclude(l => l!.RulesVersion)
            .Include(t => t.Joueurs)
            .FirstOrDefaultAsync(t => t.Id == teamId)
            ?? throw new InvalidOperationException("Équipe introuvable.");

        var ids = joueurIds.Distinct().ToList();
        var renvoyes = equipe.Joueurs.Where(j => ids.Contains(j.Id)).ToList();
        if (renvoyes.Count != ids.Count)
            throw new InvalidOperationException("Joueur introuvable dans cette équipe.");
        // Un joueur en retraite temporaire reste sur la Liste d'Équipe (LRB) :
        // il peut être renvoyé. Un mort ou un renvoyé, non.
        if (renvoyes.FirstOrDefault(j => j.EstMort || j.RenvoyeLe is not null) is { } absent)
            throw new InvalidOperationException($"« {absent.Nom} » ne fait plus partie de l'effectif.");

        var minimum = equipe.League is { SaisieLibre: false } l ? l.RulesVersion.MinJoueursApresRenvoi : 0;
        if (RefusRenvoi(equipe.Joueurs, ids, recruesAjoutees, minimum) is { } refus)
            throw new InvalidOperationException(refus);
        return renvoyes;
    }

    /// <summary>Joueur éligible pour le prochain match : présent et sans « rate le prochain match ».</summary>
    public static bool EligibleProchainMatch(TeamPlayer j) =>
        !j.EstMort && !j.EstRetraite && !j.ManqueSuivantMatch;

    /// <summary>
    /// Règle du minimum (LRB) : un renvoi ne doit pas AMENER l'effectif éligible
    /// sous <paramref name="minimum"/>. Renvoyer un joueur non éligible (en
    /// retraite temporaire, ou qui rate le prochain match) ne fait pas baisser
    /// ce nombre : autorisé même si l'équipe est déjà en dessous. Même fonction
    /// pour l'écran d'après-match et le service. Renvoie le motif du refus, ou
    /// <c>null</c>.
    /// </summary>
    public static string? RefusRenvoi(IEnumerable<TeamPlayer> joueurs, IReadOnlyCollection<int> renvoyes,
        int recruesAjoutees, int minimum)
    {
        if (minimum <= 0) return null;
        var eligibles = joueurs.Where(EligibleProchainMatch).ToList();
        var avant = recruesAjoutees + eligibles.Count;
        var apres = avant - eligibles.Count(j => renvoyes.Contains(j.Id));
        return apres < minimum && apres < avant
            ? $"Renvoi impossible : il resterait {apres} joueur(s) disponible(s) pour le prochain match, {minimum} minimum."
            : null;
    }

    /// <summary>
    /// Applique un renvoi : le joueur sort de l'effectif (<c>EstRetraite</c>,
    /// donc de la VEA, des feuilles et du PDF) mais reste en base — ses lignes
    /// de feuilles de match font partie de l'historique. Il perd le titre de
    /// capitaine. À enregistrer par l'appelant.
    /// </summary>
    public void AppliquerRenvois(IEnumerable<TeamPlayer> joueurs)
    {
        foreach (var j in joueurs)
        {
            j.EstRetraite = true;
            j.RenvoyeLe = DateTime.UtcNow;
            j.EstCapitaine = false;
            logger.LogInformation("Joueur renvoyé : {Nom} (id={Id}) de l'équipe id={TeamId}", j.Nom, j.Id, j.TeamId);
        }
    }

    public async Task AcheterRelancesAsync(int teamId, int nombre)
    {
        if (nombre <= 0) return;

        var equipe = await db.Teams.Include(t => t.TeamType).Include(t => t.League)
            .FirstOrDefaultAsync(t => t.Id == teamId)
            ?? throw new InvalidOperationException("Équipe introuvable");
        var type = await db.LeagueStaffTypes
            .FirstOrDefaultAsync(s => s.LeagueId == equipe.LeagueId && s.Nom == StaffService.NomRelances && s.EstActif)
            ?? throw new InvalidOperationException("Les relances ne sont pas proposées dans cette ligue.");
        var ligne = await db.TeamStaffs
            .FirstOrDefaultAsync(s => s.TeamId == teamId && s.LeagueStaffTypeId == type.Id);
        var actuelles = ligne?.Quantite ?? 0;

        var total = nombre * StaffService.CoutUnitaire(type, equipe.TeamType) * StaffService.MultiplicateurPrixRelanceEnCours;
        if (!equipe.League.SaisieLibre)
        {
            if (equipe.Tresorerie < total)
                throw new InvalidOperationException("Fonds insuffisants pour acheter les relances.");
            if (type.MaxLigue is int plafond && actuelles + nombre > plafond)
                throw new InvalidOperationException($"Maximum {plafond} relances par équipe dans cette ligue.");
        }

        equipe.Tresorerie -= total;
        if (ligne is null)
            db.TeamStaffs.Add(new TeamStaff { TeamId = teamId, LeagueStaffTypeId = type.Id, Quantite = nombre });
        else
            ligne.Quantite = actuelles + nombre;
        equipe.NombreRelances = actuelles + nombre;   // colonne historique en miroir
        await db.SaveChangesAsync();

        logger.LogInformation("Relances : équipe id={TeamId} +{Nombre} → {Total} ({Cout} po)",
            teamId, nombre, actuelles + nombre, total);
    }

    public async Task<TeamPlayer> RecruterJoueurAsync(int teamId, int positionId, string nom, int numero) =>
        await RecruterAsync(teamId, positionId, nom, numero, gratuit: false);

    /// <summary>
    /// Saisie libre, écran « Modifier » pendant le tournoi : ajoute un joueur
    /// SANS débit — la trésorerie est saisie dans le même formulaire et fait foi.
    /// </summary>
    internal async Task<TeamPlayer> AjouterJoueurSaisieLibreAsync(int teamId, int positionId, string nom, int numero) =>
        await RecruterAsync(teamId, positionId, nom, numero, gratuit: true);

    /// <summary>
    /// Recrutement gratuit au titre d'une règle spéciale (« Maîtres de la
    /// Non-Vie », LRB p.94) : le joueur est embauché sans débiter la trésorerie.
    ///
    /// Le poste doit porter le mot-clé visé par la règle sur la fiche de race.
    /// Vérifié ICI, côté serveur : l'écran propose, il ne fait pas foi.
    ///
    /// Le droit est PLAFONNÉ par phase d'après-match (1 dans le LRB, réglable
    /// par race). Sans ce plafond, un coach remplissait tout son effectif
    /// gratuitement d'un coup. Le compte se fait sur les joueurs déjà marqués
    /// comme offerts pour CE match : supprimer une recrue rend donc le droit,
    /// sans compteur à corriger.
    /// </summary>
    public async Task<TeamPlayer> RecruterJoueurGratuitAsync(
        int teamId, int positionId, string nom, int numero, int? matchId = null)
    {
        var eligibles = await GetPostesRecrutementGratuitAsync(teamId);
        if (eligibles.All(p => p.Id != positionId))
            throw new InvalidOperationException(
                "Ce poste n'est pas éligible au recrutement gratuit de cette équipe.");

        if (matchId is not null)
        {
            var limite = await LimiteRecruesGratuitesAsync(teamId);
            if (limite > 0)
            {
                var dejaOffertes = await db.TeamPlayers
                    .CountAsync(p => p.TeamId == teamId && p.RecrueGratuiteMatchId == matchId);

                if (dejaOffertes >= limite)
                    throw new InvalidOperationException(
                        limite == 1
                            ? "Cette équipe a déjà utilisé sa recrue offerte pour ce match."
                            : $"Cette équipe a déjà utilisé ses {limite} recrues offertes pour ce match.");
            }
        }

        return await RecruterAsync(teamId, positionId, nom, numero, gratuit: true, matchId: matchId);
    }

    /// <summary>
    /// Nombre de recrues offertes autorisées par phase d'après-match pour cette
    /// équipe. 0 = pas de plafond.
    /// </summary>
    public async Task<int> LimiteRecruesGratuitesAsync(int teamId)
    {
        var equipe = await db.Teams
            .Include(t => t.TeamType).ThenInclude(tt => tt.ReglesSpecialesListe).ThenInclude(l => l.SpecialRule)
            .FirstOrDefaultAsync(t => t.Id == teamId);

        var lien = equipe?.TeamType?.ReglesSpecialesListe
            .FirstOrDefault(l => l.SpecialRule?.Code == SpecialRuleCodes.RecrutementGratuitParMotCle);

        return lien?.LimiteParApresMatch ?? 0;
    }

    /// <summary>
    /// Recrues offertes déjà utilisées par cette équipe pour ce match : sert à
    /// l'écran pour masquer le bouton une fois le droit consommé.
    /// </summary>
    public async Task<int> RecruesGratuitesUtiliseesAsync(int teamId, int matchId) =>
        await db.TeamPlayers.CountAsync(p => p.TeamId == teamId && p.RecrueGratuiteMatchId == matchId);

    /// <summary>
    /// Postes que l'équipe peut embaucher gratuitement. Liste vide = la race
    /// ne porte pas la règle, ou aucun mot-clé n'est renseigné.
    ///
    /// Comme pour « Vil Prix », le mot-clé vient de la fiche de race
    /// (<c>OptionsChoix</c>) : viser un autre poste est un réglage admin, pas
    /// un développement. Un mot-clé vide ne propose RIEN — sinon il
    /// correspondrait à tous les postes.
    /// </summary>
    public async Task<List<PlayerPosition>> GetPostesRecrutementGratuitAsync(int teamId)
    {
        var equipe = await db.Teams
            .Include(t => t.TeamType).ThenInclude(tt => tt.ReglesSpecialesListe).ThenInclude(l => l.SpecialRule)
            .FirstOrDefaultAsync(t => t.Id == teamId);

        if (equipe?.TeamType is null) return [];

        var motsCles = equipe.TeamType.ReglesSpecialesListe
            .Where(l => l.SpecialRule?.Code == SpecialRuleCodes.RecrutementGratuitParMotCle)
            .SelectMany(l => SpecialRuleCodes.DecouperOptions(l.OptionsChoix))
            .ToList();

        if (motsCles.Count == 0) return [];

        // Le filtrage par mot-clé se fait en mémoire : les mots-clés sont un CSV
        // en base, et une comparaison SQL par sous-chaîne ferait correspondre
        // « Trois-quart » à « Trois-quartier ».
        var postes = await db.PlayerPositions
            .Include(p => p.CompetencesDepart).ThenInclude(pps => pps.Skill)
            .Include(p => p.AccesCategories).ThenInclude(a => a.SkillCategoryDef)
            .Where(p => p.TeamTypeId == equipe.TeamTypeId)
            .ToListAsync();

        return postes
            .Where(p => SpecialRuleCodes.DecouperOptions(p.MotsCles)
                .Any(m => motsCles.Contains(m, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(p => p.Nom)
            .ToList();
    }

    /// <param name="gratuit">
    /// Quand vrai, ni contrôle de fonds ni débit — mais TOUTES les autres
    /// règles de roster (maximum par poste, limites de mots-clés) restent
    /// opposables : la gratuité ne dispense pas des plafonds.
    /// </param>
    private async Task<TeamPlayer> RecruterAsync(
        int teamId, int positionId, string nom, int numero, bool gratuit, int? matchId = null)
    {
        var equipe = await db.Teams.FindAsync(teamId)
            ?? throw new InvalidOperationException("Équipe introuvable");
        var position = await db.PlayerPositions
            .Include(p => p.CompetencesDepart).ThenInclude(pps => pps.Skill)
            .FirstOrDefaultAsync(p => p.Id == positionId)
            ?? throw new InvalidOperationException("Poste introuvable");

        // Saisie libre (#29) : ni contrôle de fonds ni limite de composition ;
        // le débit, lui, reste (la trésorerie se corrige à la main).
        var libre = await db.Leagues.Where(l => l.Id == equipe.LeagueId).Select(l => l.SaisieLibre).FirstAsync();

        if (!libre && !gratuit && equipe.Tresorerie < position.Cout)
            throw new InvalidOperationException("Fonds insuffisants.");

        var nbDejaPoste = await db.TeamPlayers
            .CountAsync(j => j.TeamId == teamId && j.PlayerPositionId == positionId
                          && !j.EstMort && !j.EstRetraite);
        if (!libre && nbDejaPoste >= position.QuantiteMax)
            throw new InvalidOperationException($"Limite atteinte : maximum {position.QuantiteMax} {position.Nom} par équipe.");

        // Limites par mot-clé
        var limites = libre ? new List<TeamTypeKeywordLimit>() : await db.Set<TeamTypeKeywordLimit>()
            .Where(l => l.TeamTypeId == position.TeamTypeId)
            .ToListAsync();

        if (limites.Count > 0)
        {
            var posKeywords = position.MotsCles
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var limite in limites)
            {
                if (!posKeywords.Contains(limite.MotCle)) continue;

                var posIdsAvecMotCle = await db.PlayerPositions
                    .Where(p => p.TeamTypeId == position.TeamTypeId
                             && (p.MotsCles.Contains(limite.MotCle + ",") || p.MotsCles.EndsWith(limite.MotCle) || p.MotsCles == limite.MotCle))
                    .Select(p => p.Id)
                    .ToListAsync();

                var nbDejaMotCle = await db.TeamPlayers
                    .CountAsync(j => j.TeamId == teamId && posIdsAvecMotCle.Contains(j.PlayerPositionId)
                                  && !j.EstMort && !j.EstRetraite);

                if (nbDejaMotCle >= limite.Max)
                    throw new InvalidOperationException(
                        $"Limite « {limite.MotCle} » atteinte : maximum {limite.Max} joueurs avec ce mot-clé.");
            }
        }

        var joueur = new TeamPlayer
        {
            TeamId = teamId,
            PlayerPositionId = positionId,
            Nom = string.IsNullOrWhiteSpace(nom) ? $"#{numero}" : nom,
            Numero = numero,
            // Trace la recrue offerte : c'est elle qui plafonne le droit à une
            // par phase d'après-match, et la supprimer rend ce droit.
            RecrueGratuiteMatchId = gratuit ? matchId : null,
            RecruteLe = DateTime.UtcNow
        };
        db.TeamPlayers.Add(joueur);
        await db.SaveChangesAsync();

        AjouterCompetencesDepart(joueur.Id, position.CompetencesDepart);

        // Gratuit : aucun débit. Le joueur garde en revanche sa valeur (déjà
        // posée ci-dessus) — le LRB précise qu'« il ajoute quand même sa valeur
        // à la Valeur d'Équipe ».
        if (!gratuit)
            equipe.Tresorerie -= position.Cout;

        await db.SaveChangesAsync();
        logger.LogInformation(
            "Joueur recruté : {NomJoueur} (poste={Poste}, coût={Cout}{Gratuit}) pour l'équipe id={TeamId}",
            nom, position.Nom, position.Cout, gratuit ? ", GRATUIT" : "", teamId);
        return joueur;
    }

    // Valeur d'équipe actuelle (VEA)
    //
    // Le calcul lui-même vit dans Helpers/VeaCalculator : c'est la source
    // UNIQUE, partagée avec la feuille d'équipe PDF. Ne pas réimplémenter la
    // somme ailleurs — écran et PDF ont déjà divergé une fois.
    public int CalculerVEA(Team equipe) => VeaCalculator.Calculer(equipe);

    /// <param name="rulesVersionId">
    /// Version de règles (R7) : sans ce filtre la liste mélange les versions, et
    /// les catégories d'une autre version ne correspondent à aucun accès de poste.
    /// </param>
    public async Task<List<Skill>> GetCompetencesAsync(string? categorie = null, int? rulesVersionId = null)
    {
        // R7 : la catégorie est nécessaire pour filtrer selon les accès du poste
        var query = db.Skills.Include(s => s.SkillCategoryDef).AsQueryable();
        if (rulesVersionId is int vid)
            query = query.Where(s => s.RulesVersionId == vid);
        if (!string.IsNullOrEmpty(categorie) && Enum.TryParse<SkillCategory>(categorie, out var cat))
            query = query.Where(s => s.Categorie == cat);
        return await query.OrderBy(s => s.Nom).ToListAsync();
    }

    /// <summary>
    /// Applique une amélioration à un joueur en débitant sa cagnotte d'XP (R4).
    ///
    /// Depuis R4 les paliers LRB (6/16/31…) ne commandent plus les améliorations :
    /// le coach saisit lui-même l'XP qu'il consomme, et peut prendre plusieurs
    /// améliorations tant que sa cagnotte le permet — dans les limites LRB
    /// (<see cref="LimitesAmelioration"/> : 6 au plus, +2 par caractéristique).
    /// </summary>
    /// <param name="pspDepensee">XP retirée de la cagnotte. Doit être &gt; 0 et ≤ XP disponible.</param>
    public async Task AppliquerAmeliorationAsync(
        int joueurId,
        ImprovementType type,
        int? skillId = null,
        AffectedStat? statAmelioree = null,
        int? matchSheetId = null,
        int pspDepensee = 0)
    {
        var joueur = await db.TeamPlayers
            .Include(j => j.Improvements)
            .Include(j => j.PlayerPosition).ThenInclude(p => p.CompetencesDepart)
            .Include(j => j.Competences)
            .FirstOrDefaultAsync(j => j.Id == joueurId)
            ?? throw new InvalidOperationException("Joueur introuvable");

        // Limites LRB (p.58) : vérifiées ICI, l'écran ne fait que griser.
        if (LimitesAmelioration.RefusNombre(joueur) is { } refusNombre)
            throw new InvalidOperationException(refusNombre);
        if (statAmelioree is AffectedStat st && LimitesAmelioration.RefusCarac(joueur, st) is { } refusCarac)
            throw new InvalidOperationException(refusCarac);
        // « Un joueur ne peut pas choisir une Compétence qu'il a déjà. » Garde
        // indispensable depuis que l'écran permet plusieurs lignes par joueur.
        if (skillId is int sid
            && (joueur.Competences.Any(c => c.SkillId == sid)
                || joueur.PlayerPosition.CompetencesDepart.Any(c => c.SkillId == sid)))
            throw new InvalidOperationException($"{joueur.Nom} possède déjà cette compétence.");

        if (pspDepensee <= 0)
            throw new InvalidOperationException("L'XP dépensée doit être supérieure à zéro.");

        if (pspDepensee > joueur.PointsStarPlayer)
            throw new InvalidOperationException(
                $"XP insuffisante : {joueur.Nom} dispose de {joueur.PointsStarPlayer} XP, {pspDepensee} demandés.");

        // Validation du type vs paramètres fournis
        bool requiertSkill = type is ImprovementType.AleaPrimaire or ImprovementType.SelectionPrimaire
                               or ImprovementType.AleaSecondaire or ImprovementType.SelectionSecondaire;
        bool requiertStat = type is ImprovementType.AmeliorationCarac or ImprovementType.AmeliorationForceArmure;

        if (requiertSkill && skillId is null)
            throw new InvalidOperationException("Un skillId est requis pour ce type d'amélioration.");
        if (requiertStat && statAmelioree is null)
            throw new InvalidOperationException("Une stat ciblée est requise pour ce type d'amélioration.");

        var prochainPalier = LimitesAmelioration.NombreProgressions(joueur) + 1;
        var hausse = ImprovementThresholds.HausseValeur(type, statAmelioree);

        // Débit de la cagnotte
        var stockAvant = joueur.PointsStarPlayer;
        joueur.PointsStarPlayer -= pspDepensee;

        var improvement = new PlayerImprovement
        {
            TeamPlayerId = joueurId,
            Palier = prochainPalier,
            Type = type,
            SkillId = skillId,
            StatAmelioree = statAmelioree,
            ValeurHausse = hausse,
            PspDepensee = pspDepensee,
            MatchSheetId = matchSheetId
        };
        db.PlayerImprovements.Add(improvement);

        // Si skill : ajouter à la liste des compétences acquises (non de départ)
        if (skillId.HasValue)
        {
            db.TeamPlayerSkills.Add(new TeamPlayerSkill
            {
                TeamPlayerId = joueurId,
                SkillId = skillId.Value,
                EstCompetenceDepart = false,
                EnAttenteValidation = false
            });
        }

        // Si stat : appliquer le modificateur
        if (statAmelioree.HasValue)
        {
            switch (statAmelioree.Value)
            {
                case AffectedStat.Mouvement: joueur.ModMouvement++; break;
                case AffectedStat.Force: joueur.ModForce++; break;
                case AffectedStat.Agilite: joueur.ModAgilite++; break;
                case AffectedStat.CapacitePasse: joueur.ModCapacitePasse++; break;
                case AffectedStat.Armure: joueur.ModArmure++; break;
            }
        }

        // La valeur n'est plus stockée : l'ajout de l'amélioration ci-dessus
        // suffit, ValeurJoueurCalculator la recalcule depuis le barème courant.
        await db.SaveChangesAsync();

        logger.LogInformation(
            "Joueur {Nom} (id={JoueurId}) : amélioration palier {Palier} (type={Type}, skill={SkillId}, stat={Stat}, hausse={Hausse}), PSP {Avant} − {Xp} → {Apres}, feuille id={FeuilleId}",
            joueur.Nom, joueurId, prochainPalier, type, skillId, statAmelioree, hausse,
            stockAvant, pspDepensee, joueur.PointsStarPlayer, matchSheetId);
    }

    /// <summary>
    /// Corrige manuellement l'XP d'un joueur (R4) — réservé aux commissaires.
    /// La correction est journalisée dans <see cref="PspCorrection"/> pour rester
    /// auditable auprès des coaches.
    /// </summary>
    public async Task CorrigerXpAsync(int joueurId, int nouvelleValeur, string motif, string commissaireId)
    {
        var joueur = await db.TeamPlayers.FirstOrDefaultAsync(j => j.Id == joueurId)
            ?? throw new InvalidOperationException("Joueur introuvable");

        if (nouvelleValeur < 0)
            throw new InvalidOperationException("L'XP ne peut pas être négative.");

        if (string.IsNullOrWhiteSpace(motif))
            throw new InvalidOperationException("Un motif est requis pour corriger l'XP d'un joueur.");

        var ancienne = joueur.PointsStarPlayer;
        if (ancienne == nouvelleValeur) return;

        joueur.PointsStarPlayer = nouvelleValeur;
        db.PspCorrections.Add(new PspCorrection
        {
            TeamPlayerId   = joueurId,
            AncienneValeur = ancienne,
            NouvelleValeur = nouvelleValeur,
            Motif          = motif.Trim(),
            CorrigeParId   = commissaireId
        });
        await db.SaveChangesAsync();

        logger.LogInformation(
            "XP corrigée par commissaire {Commissaire} : joueur id={JoueurId} {Ancienne} → {Nouvelle} ({Motif})",
            commissaireId, joueurId, ancienne, nouvelleValeur, motif);
    }

    /// <summary>Historique des corrections d'XP d'un joueur, plus récente d'abord.</summary>
    public async Task<List<PspCorrection>> GetCorrectionsXpAsync(int joueurId) =>
        await db.PspCorrections
            .Include(c => c.CorrigePar)
            .Where(c => c.TeamPlayerId == joueurId)
            .OrderByDescending(c => c.CorrigeLe)
            .ToListAsync();

    public async Task<List<PlayerPosition>> GetPostesDisponiblesAsync(int teamTypeId) =>
        await db.PlayerPositions
            .Include(p => p.CompetencesDepart).ThenInclude(pps => pps.Skill)
            .Include(p => p.AccesCategories).ThenInclude(a => a.SkillCategoryDef)
            .Where(p => p.TeamTypeId == teamTypeId)
            .OrderBy(p => p.Cout)
            .ToListAsync();

    private void AjouterCompetencesDepart(int joueurId, IEnumerable<PlayerPositionSkill> competences)
    {
        foreach (var comp in competences)
            db.TeamPlayerSkills.Add(new TeamPlayerSkill
            {
                TeamPlayerId = joueurId,
                SkillId = comp.SkillId,
                EstCompetenceDepart = true
            });
    }
}
