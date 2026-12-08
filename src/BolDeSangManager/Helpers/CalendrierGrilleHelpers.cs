namespace BolDeSangManager.Helpers;

/// <summary>
/// Construction de la grille d'un calendrier mensuel (#1).
///
/// Logique courte mais piégeuse : <see cref="System.DayOfWeek"/> place dimanche
/// à 0 alors que la semaine française commence le lundi. Une erreur d'un jour
/// décalerait tout le mois sans rien faire planter — d'où un helper unique,
/// partagé par la fiche de ligue et l'accueil, et couvert par des tests.
/// </summary>
public static class CalendrierGrilleHelpers
{
    /// <summary>
    /// Les 42 cases de la grille (6 semaines pleines) : le mois demandé, complété
    /// par les jours débordant du mois précédent et du suivant pour que chaque
    /// ligne forme une semaine entière, lundi en premier.
    /// </summary>
    /// <param name="mois">N'importe quelle date du mois à afficher.</param>
    public static List<DateTime> JoursAffiches(DateTime mois)
    {
        var premier = new DateTime(mois.Year, mois.Month, 1);
        // DayOfWeek met dimanche à 0 ; on décale pour commencer le lundi.
        var decalage = ((int)premier.DayOfWeek + 6) % 7;
        var debut = premier.AddDays(-decalage);
        return Enumerable.Range(0, 42).Select(i => debut.AddDays(i)).ToList();
    }
}
