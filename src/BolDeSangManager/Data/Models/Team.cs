using BolDeSangManager.Data.Enums;

namespace BolDeSangManager.Data.Models;

public class Team
{
    public int Id { get; set; }
    public string Nom { get; set; } = string.Empty;
    public string CoachId { get; set; } = string.Empty;
    public ApplicationUser Coach { get; set; } = null!;
    public int LeagueId { get; set; }
    public League League { get; set; } = null!;
    public int? DivisionId { get; set; }
    public Division? Division { get; set; }
    public int TeamTypeId { get; set; }
    public TeamType TeamType { get; set; } = null!;

    // Finances
    public int Tresorerie { get; set; } = 0;

    /// <summary>
    /// Divinité vénérée au titre de la règle spéciale « Favori de… » (LRB p.93).
    /// Vide = équipe non concernée, ou choix pas encore fait.
    ///
    /// Le LRB parle d'un dieu unique, le cas « plusieurs » étant couvert par
    /// l'option « Chaos Universel ». Les divinités permises viennent de la RACE
    /// (<c>TeamTypeSpecialRule.OptionsChoix</c>) : c'est le cadre, défini une
    /// fois en admin. Le choix par équipe est fait par le COMMISSAIRE.
    ///
    /// Choix définitif côté règles (« vous ne pouvez plus en changer ») : c'est
    /// pourquoi le coach ne le saisit pas lui-même.
    /// </summary>
    public string DiviniteChoisie { get; set; } = string.Empty;

    // Staff — colonnes HISTORIQUES.
    // Conservées en base (migration purement additive, principe #1 : aucune
    // équipe live ne doit casser), mais elles ne sont plus la source de vérité :
    // le staff est désormais porté par la collection Staff ci-dessous, qui gère
    // une liste ouverte de types configurés dans les règles.
    // Ne pas lire ces champs dans du code nouveau.
    public int FansDevoues { get; set; } = 0;
    public int NombreRelances { get; set; } = 0;
    public int NombreCoachsAssistants { get; set; } = 0;
    public int NombreCheerleaders { get; set; } = 0;
    public bool Apothicaire { get; set; } = false;

    // Statistiques de ligue
    public int PointsLigue { get; set; } = 0;
    public int TouchdownsMarques { get; set; } = 0;
    public int TouchdownsConcedes { get; set; } = 0;
    public int EliminationsInfligees { get; set; } = 0;
    public int NombreMatchsJoues { get; set; } = 0;
    public int NombreVictoires { get; set; } = 0;
    public int NombreDefaites { get; set; } = 0;
    public int NombreNuls { get; set; } = 0;

    public DateTime CreeLe { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Équipe d'une autre ligue dont celle-ci est la COPIE (import en saisie
    /// libre, <c>SaisieLibreService.ImporterEquipeAsync</c>). Null = équipe
    /// créée normalement. Sans clé étrangère : l'originale peut être supprimée
    /// avec sa ligue sans toucher à la copie.
    ///
    /// Une équipe importée ne passe jamais par la refonte complète
    /// (<c>TeamService.ModifierEquipeAsync</c> recrée le roster et effacerait
    /// l'acquis importé) : elle se modifie en mode tournoi.
    /// </summary>
    public int? ImporteeDeTeamId { get; set; }

    public ICollection<TeamPlayer> Joueurs { get; set; } = [];

    /// <summary>Staff détenu par l'équipe (source de vérité depuis le dev staff).</summary>
    public ICollection<TeamStaff> Staff { get; set; } = [];

    /// <summary>
    /// Star players recrutés — ligues en « Saisie libre » uniquement. Voir
    /// <see cref="TeamStarPlayer"/>.
    /// </summary>
    public ICollection<TeamStarPlayer> StarPlayers { get; set; } = [];

    /// <summary>
    /// Coups de pouce détenus — ligues en « Saisie libre » uniquement. Voir
    /// <see cref="TeamInducement"/>.
    /// </summary>
    public ICollection<TeamInducement> CoupsDePouce { get; set; } = [];
}

/// <summary>
/// Coup de pouce du catalogue détenu par une équipe d'une ligue en « Saisie
/// libre », avec sa quantité (2 Pots-de-vin = une ligne, Quantite 2).
///
/// Même régime que <see cref="TeamStarPlayer"/> : lien vers le catalogue (coût
/// lu en direct), coût × quantité compté dans la VEA (décision produit), rien
/// débité de la trésorerie, imprimé sur le PDF. Liaison vers
/// <see cref="Inducement"/> en Restrict. Une ligne par coup de pouce et par
/// équipe (index unique) ; quantité 0 = pas de ligne.
/// </summary>
public class TeamInducement
{
    public int Id { get; set; }
    public int TeamId { get; set; }
    public Team Team { get; set; } = null!;
    public int InducementId { get; set; }
    public Inducement Inducement { get; set; } = null!;
    public int Quantite { get; set; } = 1;

    /// <summary>
    /// Prix unitaire saisi par le coach quand le catalogue ne le fixe pas
    /// (<c>Inducement.Cout == 0</c> : pots-de-vin, chef cuistot, star…).
    /// Null = prix du catalogue. Voir <c>CoupsDePouceEquipe.PrixUnitaire</c>.
    /// </summary>
    public int? PrixSaisi { get; set; }

    /// <summary>
    /// Star du catalogue choisie sur un coup de pouce « Star player »
    /// (<c>Inducement.EstStarPlayer</c>) : imprimée avec ses caractéristiques
    /// sur le PDF. Une ligne = une star. Liaison en Restrict.
    /// </summary>
    public int? StarPlayerId { get; set; }
    public StarPlayer? StarPlayer { get; set; }
}

/// <summary>
/// Star player du catalogue recruté par une équipe d'une ligue en « Saisie
/// libre » (une équipe qui a déjà vécu arrive parfois avec ses stars).
///
/// C'est une LIGNE DE L'EFFECTIF, pas un <see cref="TeamPlayer"/> : la star
/// s'affiche sur la fiche et le PDF et son coût compte dans la VEA, mais elle
/// ne figure pas sur les feuilles de match (ni PSP, ni blessure). Le coût est
/// lu EN DIRECT dans le catalogue : une correction de l'Admin se propage.
///
/// Liaison vers <see cref="StarPlayer"/> en Restrict : on ne retire pas du
/// catalogue une star qu'une équipe a recrutée. Une même star au plus une fois
/// par équipe (index unique).
/// </summary>
public class TeamStarPlayer
{
    public int Id { get; set; }
    public int TeamId { get; set; }
    public Team Team { get; set; } = null!;
    public int StarPlayerId { get; set; }
    public StarPlayer StarPlayer { get; set; } = null!;
    public DateTime RecruteLe { get; set; } = DateTime.UtcNow;
}

public class TeamPlayer
{
    public int Id { get; set; }
    public int TeamId { get; set; }
    public Team Team { get; set; } = null!;
    public int PlayerPositionId { get; set; }
    public PlayerPosition PlayerPosition { get; set; } = null!;
    public string Nom { get; set; } = string.Empty;
    public int Numero { get; set; }

    // XP et progression
    public int PointsStarPlayer { get; set; } = 0;
    // Collection des améliorations de palier (voir PlayerImprovement).
    // Le nombre de paliers consommés = Improvements.Count.
    public ICollection<PlayerImprovement> Improvements { get; set; } = [];
    // ⚠️ Il n'y a PLUS de colonne ValeurActuelle : la valeur d'un joueur est
    // CALCULÉE (Helpers/ValeurJoueurCalculator) depuis le coût de son poste et
    // ses améliorations, pour qu'une correction du barème ou du prix d'un poste
    // se propage aux joueurs déjà recrutés.

    // Modificateurs de caractéristiques (positif = amélioration, négatif = réduction)
    public int ModMouvement { get; set; } = 0;
    public int ModForce { get; set; } = 0;
    public int ModAgilite { get; set; } = 0;
    public int ModCapacitePasse { get; set; } = 0;
    public int ModArmure { get; set; } = 0;

    // Statut
    public bool ManqueSuivantMatch { get; set; } = false;

    /// <summary>
    /// #28 — Haines gagnées (« Prendre sa revanche », LRB S3 p.42), séparées par
    /// des virgules : « Orque,Nain ». Texte libre, indépendant du catalogue de
    /// règles (Dungeon Bowl compris) ; affichées « Haine (Orque) » à la suite
    /// des compétences. Sans effet sur la valeur. Voir HaineHelpers.
    /// </summary>
    public string Haines { get; set; } = string.Empty;
    public bool EstMort { get; set; } = false;

    /// <summary>
    /// Hors de l'effectif : retraite temporaire (LRB) OU renvoi
    /// (<see cref="RenvoyeLe"/>). Tous les écrans et calculs (VEA, feuilles,
    /// PDF) filtrent déjà sur ce drapeau : un renvoyé en sort donc partout.
    /// </summary>
    public bool EstRetraite { get; set; } = false;

    /// <summary>
    /// Date du renvoi (LRB, après-match « Embauches, Renvois et Retraites
    /// Temporaires »). Renseignée ⇒ <see cref="EstRetraite"/> vaut aussi
    /// <c>true</c>, et rien ne doit la lever : l'inversion d'une retraite
    /// temporaire (correction de feuille, saisie libre) laisse un renvoyé
    /// hors effectif. Le joueur reste en base pour l'historique des matchs.
    /// </summary>
    public DateTime? RenvoyeLe { get; set; }

    /// <summary>
    /// Capitaine de l'équipe (règle spéciale « Capitaine »). Drapeau porté par
    /// le JOUEUR plutôt qu'une clé sur l'équipe : la suppression d'un joueur
    /// emporte alors le titre d'elle-même, sans clé orpheline à nettoyer.
    /// Le service garantit l'unicité au sein d'une équipe.
    /// </summary>
    public bool EstCapitaine { get; set; } = false;

    /// <summary>
    /// Match dont la phase d'après-match a offert ce joueur (règle
    /// « Maîtres de la Non-Vie »). <c>null</c> = recrue payée normalement.
    ///
    /// Marquer le JOUEUR plutôt que tenir une table de suivi : supprimer une
    /// recrue libère automatiquement le droit, sans compteur à corriger.
    /// </summary>
    public int? RecrueGratuiteMatchId { get; set; }

    /// <summary>
    /// Match dont l'APRÈS-MATCH a embauché ce joueur (payant ou offert). C'est
    /// ce qui permet de défaire l'embauche quand un commissaire rouvre cet
    /// après-match ou corrige la feuille. Null = recruté ailleurs (création,
    /// fiche d'équipe, saisie libre) ou avant l'ajout de la colonne : jamais
    /// défait. <c>int?</c> sans FK : une FK reconstruirait la table sous SQLite.
    /// </summary>
    public int? RecruteApresMatchId { get; set; }

    /// <summary>
    /// Or RÉELLEMENT débité à l'embauche d'après-match (0 pour une recrue
    /// offerte). Rendu tel quel si l'embauche est défaite : le prix du poste a
    /// pu être corrigé en Admin entre-temps.
    /// </summary>
    public int? CoutRecrutementPaye { get; set; }

    /// <summary>
    /// Match dont l'APRÈS-MATCH a renvoyé ce joueur : rouvrir cet après-match
    /// (ou corriger la feuille) le réintègre. Null = renvoi fait ailleurs ou
    /// avant l'ajout de la colonne : jamais défait.
    /// </summary>
    public int? RenvoyeApresMatchId { get; set; }

    public DateTime RecruteLe { get; set; } = DateTime.UtcNow;

    public ICollection<TeamPlayerSkill> Competences { get; set; } = [];
    public ICollection<PlayerInjury> Blessures { get; set; } = [];
    public ICollection<MatchPlayerRecord> RecordsMatchs { get; set; } = [];
}

public class TeamPlayerSkill
{
    public int Id { get; set; }
    public int TeamPlayerId { get; set; }
    public TeamPlayer TeamPlayer { get; set; } = null!;
    public int SkillId { get; set; }
    public Skill Skill { get; set; } = null!;
    public bool EstCompetenceDepart { get; set; } = true; // Inherited from position
    public bool EnAttenteValidation { get; set; } = false; // Waiting commissioner validation
}

/// <summary>
/// #29 — Trace d'une modification faite à la main dans une ligue en « Saisie
/// libre » (trésorerie, staff, puis PSP, compétences, blessures…). Le coach
/// modifie librement sa propre équipe : l'historique rend la triche VISIBLE au
/// commissaire au lieu de l'interdire.
///
/// <c>UserId</c> sans clé étrangère : la trace doit survivre à la suppression
/// d'un compte (affichée alors « compte supprimé »). Le sujet (« Équipe »,
/// « #5 Grishnak ») est un texte figé pour la même raison : un joueur supprimé
/// ne doit pas emporter sa ligne d'historique.
/// </summary>
public class ModificationLibre
{
    public int Id { get; set; }
    public int TeamId { get; set; }
    public Team Team { get; set; } = null!;
    public string UserId { get; set; } = string.Empty;
    public DateTime Date { get; set; } = DateTime.UtcNow;
    /// <summary>« Équipe » ou « #5 Grishnak ».</summary>
    public string Sujet { get; set; } = string.Empty;
    /// <summary>« Trésorerie », « Relances », « PSP »…</summary>
    public string Champ { get; set; } = string.Empty;
    public string Avant { get; set; } = string.Empty;
    public string Apres { get; set; } = string.Empty;
}

public class PlayerInjury
{
    public int Id { get; set; }
    public int TeamPlayerId { get; set; }
    public TeamPlayer TeamPlayer { get; set; } = null!;
    public int? MatchId { get; set; }
    public Match? Match { get; set; }
    public InjuryType Type { get; set; }
    public AffectedStat? StatAffectee { get; set; }
    public string Description { get; set; } = string.Empty;
    public DateTime Date { get; set; } = DateTime.UtcNow;
}
