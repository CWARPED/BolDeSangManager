namespace BolDeSangManager.Services;

/// <summary>
/// Résumé d'un match joué pour les cartes « Derniers matchs joués » (accueil,
/// <c>/matchs/joues</c>). Construit par <see cref="MatchService.GetMatchsJouesAsync"/> :
/// l'écran n'agrège rien, il affiche.
/// </summary>
public record ResumeMatch(
    int MatchId,
    int LigueId,
    string Ligue,
    int Ronde,
    bool EstPlayoff,
    DateTime? Date,
    ResumeCote Domicile,
    ResumeCote Exterieur);

/// <summary>
/// Un côté du match. Listes PAR JOUEUR, sans les actions à zéro : un joueur
/// qui n'a ni marqué ni éliminé n'apparaît pas dans ces listes.
/// </summary>
public record ResumeCote(
    int EquipeId,
    string Equipe,
    string Coach,
    int Score,
    IReadOnlyList<ActionJoueur> Marqueurs,
    IReadOnlyList<ActionJoueur> Eliminations,
    IReadOnlyList<BlessureJoueur> Blessures,
    IReadOnlyList<string> Jpv);

public record ActionJoueur(string Joueur, int Nombre);

/// <summary>Blessure SUBIE par un joueur de ce côté pendant ce match.</summary>
public record BlessureJoueur(string Joueur, string Blessure);
