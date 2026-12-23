# Ligues

> Paramètres et verrous, cycle de vie, formats, calendrier libre, barème de points, couleur, brouillard, résurrection.
> Sommaire des sujets : `CLAUDE.md` à la racine. Un nouveau concept ou piège de ce sujet s'ajoute ICI, dans le commit du code.

**Rôles** : `Commissaire` et `Coach` (ASP.NET Identity). Le commissaire crée les ligues et administre ; les coaches créent des équipes, saisissent les feuilles et **font tourner le match de bout en bout sans lui**.

**Cycle de vie d'une ligue** :
`Creation` → `Inscription` → `EnCours` → `PlayOffs` → `Termine`

⚠️ Depuis, les rôles Identity réels sont `Admin`, `GrandCommissaire` et `Coach` : le rôle `Commissaire` n'existe plus (`DbSeeder` le migre vers `Admin`), donc `IsInRole("Commissaire")` est toujours faux. « Commissaire d'une ligue » = son créateur (`League.CommissaireId`) ou un coach promu (`LeagueCommissioner`). Toujours passer par `IAuthorizationService.PeutGererLigueAsync(userId, ligueId)`. ⚠️ `PeutGererLigueAsync` ne regarde PAS `League.CommissaireId` : le créateur passe parce qu'il est Admin ou Grand commissaire. La fiche d'équipe teste donc « créateur OU `PeutGererLigueAsync` » pour le choix de la divinité, la correction des PSP et la levée du brouillard. Ces gestes passent par `CommissaireEquipeService` (`DefinirDiviniteAsync`, `CorrigerPspAsync`), qui vérifie lui-même l'appelant ; l'écran utilise le même prédicat, `EstCommissaireDeAsync`.

**Édition des paramètres d'une ligue** (`LeagueService.ModifierLigueAsync`, écran
`Ligues/Creer.razor` servi aussi sur `/ligues/{id}/modifier`) : **deux verrous distincts**,
centralisés dans `DisplayHelpers.ParametresLigueEditables` / `ParametresStructurantsEditables`.

1. Le **lancement de la saison** (`Statut >= EnCours`) ferme tout : le calendrier généré
   dépend du format, les feuilles de match déjà saisies du barème d'XP. ⚠️ **Exception :
   le barème de points du classement** reste modifiable — il a sa propre commande et
   déclenche un recalcul complet (voir « Barème de points de classement »).
2. La **première équipe inscrite** ferme en plus les paramètres *structurants* — jeu,
   version des règles, budget de départ, staff de ligue — parce que des lignes déjà
   écrites en dépendent :
   - `Team.TeamTypeId` et `TeamPlayer.PlayerPositionId` pointent vers des lignes **propres
     à une `RulesVersion`** ; changer de version rendrait les équipes orphelines (race et
     postes inexistants).
   - `Team.Tresorerie` est calculée **une seule fois** à la création de l'équipe
     (`BudgetDepart − roster − staff`) puis **stockée** : modifier le budget ou un coût de
     staff après coup laisserait des trésoreries fausses et autoriserait des équipes
     hors budget. Le recalcul rétroactif a été explicitement **écarté** (option non retenue).

⚠️ Il n'y a plus d'écran `StaffLigue.razor` : il permettait de changer les coûts de staff
**à tout moment**, y compris ligue lancée, ce qui faussait exactement de la même façon la
trésorerie déjà figée. Le staff se règle depuis le formulaire de ligue, sous le même verrou.

⚠️ `Reglement` et `ModeBrouillard` ne passent **pas** par ce formulaire : ils ont leur
propre commande sur `Ligues/Detail.razor` et restent modifiables en cours de saison.
`ModifierLigueAsync` n'y touche jamais — un test le verrouille. **Le barème de points du
classement suit le même modèle** (`ModifierBaremePointsAsync`), pour la même raison.

⚠️ La route `/ligues/creer` n'a plus l'attribut `[Authorize(Roles = "Admin,GrandCommissaire")]`
(un commissaire doit pouvoir éditer **sa** ligue). La garde de rôle en création est donc
**dans le code** d'`OnInitializedAsync` : ne pas la retirer en croyant l'attribut suffisant.

**Formats de ligue** (`LeagueFormat`) : `RoundRobin`, `RoundRobinAvecPlayoffs`, `Libre`, `LibreAvecPlayoffs`, `Open`. ⚠️ Ces valeurs sont **persistées en int** : ne jamais réordonner l'enum, toute nouvelle entrée s'ajoute **à la fin** (un test le verrouille). Ne pas comparer les formats à la main dans les composants : utiliser `DisplayHelpers.EstFormatLibre(...)` et `DisplayHelpers.AvecPlayoffs(...)`.

Les formats **Libre** délèguent la composition du calendrier au commissaire : `LancerSaisonAsync` crée bien la division par défaut (nécessaire pour rattacher les matchs) mais **n'appelle pas** `GenererPoolMatchsAsync` — la ligue démarre avec un calendrier vide. Le commissaire compose ensuite les rondes depuis `Components/Pages/Ligues/CalendrierLibre.razor` (`/ligues/{id}/calendrier`), qui s'appuie sur `DefinirRondeAsync` (créer/remplacer une ronde) et `SupprimerRondeAsync`. Règles : une équipe ne joue qu'un match par ronde ; une équipe non citée est **au repos** (autorisé) ; une même paire peut se rejouer dans une autre ronde (aller-retour voulu) ; une ronde dont un match est déjà joué est **verrouillée** côté service *et* côté UI. `NbRondes` n'est pas stocké — il se déduit de `max(Ronde)`, d'où **aucune migration** pour cette fonctionnalité.

⚠️ `GetLigueAsync` charge `l.Equipes` **directement**, en plus de `l.Divisions.Equipes` : en format Libre les équipes n'ont pas encore de division au moment de composer le calendrier, et ne passer que par les divisions les rendait invisibles (bug rencontré et corrigé).

**Échéance de ronde** (`EcheanceRonde`, table dédiée, migration `AjoutEcheanceRonde` purement additive) : date **indicative** à laquelle les matchs d'une ronde devraient être joués — rien n'est bloqué ni clôturé automatiquement. Unicité `(LeagueId, Ronde)`, cascade depuis `League`, supprimée avec sa ronde. Table plutôt qu'une colonne sur `Match` : une ronde n'est pas une entité en base (juste un numéro), et dupliquer la date sur chaque match la rendrait incohérente.

⚠️ **Piège de l'écran de composition** : les rondes ajoutées n'existent en base qu'après clic sur « Enregistrer ». `ChargerRondes()` doit donc **préserver les rondes non enregistrées** (`RondeVm.JamaisEnregistree`), et supprimer une telle ronde se fait **localement**, sans appel serveur ni rechargement — sinon enregistrer ou supprimer UNE ronde efface toutes les autres en attente (bug signalé : « supprimer la dernière ronde supprime tout »). Pour la même raison, `ProposerAppariementsAsync` accepte un paramètre `dejaComposees` : sans lui, deux rondes créées d'affilée proposent les mêmes rencontres puisque rien n'est encore en base.

L'appariement de « Compléter » n'est pas un simple parcours dans l'ordre : il choisit, parmi les équipes libres, celles qui se sont le moins souvent affrontées (puis les moins servies), et inverse domicile/extérieur par rapport à la dernière confrontation.

**Mode brouillard — périmètre exact** (`BrouillardHelpers`) : le secret porte sur **l'appariement**, pas sur les effectifs. Les fiches d'équipe sont **publiques par choix** (cf. #5, fermé comme comportement voulu) ; en mode brouillard on masque donc uniquement (a) le calendrier à venir au-delà du prochain match (`FiltrerVisibles` / `EstVisible`, accès direct à une page de match compris) et (b) la **fiche du prochain adversaire** (`PeutVoirFicheEquipe`, contrôle au chargement de `Equipes/Detail.razor`, pas un masquage visuel). Restent visibles : ses propres équipes, les adversaires déjà affrontés, ceux des rondes ultérieures, et tout pour un commissaire.

**Barème de points de classement** (`BaremePoints`, `Team.PointsLigue`) — le *seul* paramètre de ligue modifiable **saison lancée**, avec `Reglement` et `ModeBrouillard`. Deux niveaux, comme le barème d'XP : les valeurs plates (victoire / nul / défaite + 6 bonus par action) appartiennent à la `RulesVersion` et sont **copiées** sur la `League` à sa création ; les **paliers** (`PalierPointsLigue`, 0..N) n'existent qu'au niveau ligue — c'est un choix de format, pas une règle d'édition.

- Un palier se lit « **à partir du tour N inclus**, une victoire vaut V… », et c'est le palier au **plus grand seuil atteint** qui s'applique. Les points de BASE décrivent donc le cas normal (le match se décide tôt) et un palier la dégradation quand la rencontre traîne : base 3000, « à partir du tour 13 » → 2000. ⚠️ Le sens inverse (« jusqu'au tour N ») avait été implémenté d'abord et se lisait à l'envers — corrigé par la migration `RenommerPalierAPartirDuTour` (simple `RenameColumn`). Le seuil se compare à `MatchSheet.NombreDeTours`, **nullable** : non renseigné (feuilles antérieures) ⇒ points de base, jamais une exception ni un zéro. Le champ n'est proposé sur la feuille que si la ligue a des paliers. **Il est alors OBLIGATOIRE** à la saisie comme à la correction (`MatchService.NombreDeToursRequis`, même prédicat écran et service ; le service refuse avant toute écriture ou inversion) : un oubli faisait compter le match avec les points de base, en silence. Les feuilles enregistrées avant l'ajout d'un palier restent sans nombre de tours (points de base) jusqu'à leur correction, d'où l'alerte de rattrapage.
- Les bonus (TD, Élim, Int, Passe, **Déviation**, **Agression**) sont comptés **par équipe** — somme des lignes joueurs de son côté — et **s'additionnent** aux points de match dans le même total. Défaut 0 partout.
- ⚠️ **Ne PAS passer par `ModifierLigueAsync`** : il lève dès `Statut >= EnCours`. La commande dédiée est `LeagueService.ModifierBaremePointsAsync` (garde `PeutGererLigueAsync`), qui enchaîne sur `RecalculerClassementAsync` — bouton « Barème du classement » sur `Ligues/Detail.razor`, `BaremePointsDialog` (mode **détaché** avec `LigueId = 0` pour la création, où il rend le barème sans rien écrire).
- **Le recalcul est ce qui rend l'édition en cours de saison sûre.** `RecalculerClassementAsync` remet à zéro puis rejoue toutes les feuilles ; la mise à jour au fil de l'eau (`MatchService`) et lui appellent la **même fonction pure** `BaremePoints.PointsEquipe`. Un test prouve qu'ils convergent, un autre que le barème par défaut (3/1/0, aucun bonus) laisse les totaux **inchangés** — c'est la garantie de non-régression au déploiement. Contrairement à `Team.Tresorerie`, `PointsLigue` est intégralement reconstructible : d'où l'exception au verrou « valeur dérivée stockée ».
- `CompterMatchsSansNombreDeToursAsync` alimente l'alerte de rattrapage sur la fiche de ligue (0 si la ligue n'a aucun palier). **Pas de départage** à égalité : tri sur les points seuls, l'association tranche à la main.
- Migration `AddBaremePointsLigue`, purement additive. ⚠️ Le scaffolder EF écrit `defaultValue: 0` pour tout `int` non nullable et **ignore les initialiseurs C#** : `PointsVictoire` (3) et `PointsNul` (1) ont été corrigés **à la main** sur `RulesVersions` ET `Leagues`. Sans ça, toutes les ligues existantes passaient à 0 point par victoire, en silence.
- Propagation obligatoire pour toute évolution : clonage de version, `GameDataExportService`, `LeagueExportService` (paliers compris) et `SupprimerLigueAsync` (`ExecuteDeleteAsync` ne cascade pas). Les champs sont **optionnels** dans les DTO et retombent sur `BaremePoints.ParDefaut()`, jamais sur `?? 0`.

**Couleur de ligue** (`League.Couleur`, `#RRGGBB`, nullable) : distingue les ligues sur le calendrier de l'accueil (liseré + fond sur la grille du mois, pastille dans la liste mobile, le détail du jour et le bloc « Ligues en cours » ; nom de la ligue dans l'infobulle — pas de légende, choix produit). Une seule fonction de lecture, `CouleursLigue.Effective(ligue)` : la couleur choisie, sinon une teinte dérivée de l'Id (filet de sécurité seulement). Au démarrage, `DbSeeder.AttribuerCouleursLiguesAsync` colore les ligues **sans couleur** (ligues antérieures), chacune la plus éloignée des couleurs en place, ligues non terminées d'abord ; il ne remplit que les vides, n'écrase jamais un choix et ne trouve plus rien dès le deuxième démarrage. La seule teinte dérivée de l'Id ne suffisait pas : des Id éloignés tombaient sur des teintes voisines (trois jaunes sur la base de dev). À la création, `CouleursLigue.Proposer` enregistre la teinte la plus éloignée de celles des ligues non terminées. Le commissaire la change **à tout moment** (sélecteur libre) via sa propre commande `DefinirCouleurAsync` sur la fiche de ligue — pas via `ModifierLigueAsync`, verrouillé dès `EnCours`. La lisibilité ne dépend pas du choix : fond toujours translucide, texte clair ou foncé selon la luminance. Suit l'export/import de ligue (champ optionnel, absent ⇒ couleur dérivée).

**Mode résurrection** (`League.ModeResurrection`, case du formulaire de ligue à côté de « Saisie libre », figée au lancement de la saison comme tout paramètre de ligue) : l'équipe reste **la même du premier au dernier match** — aucune évolution. Indépendant du format (round robin, libre, open…), d'où un booléen plutôt qu'une valeur de `LeagueFormat`. Concrètement, une feuille de match d'une telle ligue :
- compte toujours pour le **classement** (score, TD, éliminations, victoires, bonus du barème de points) et garde les actions par joueur et le **JPV** (fiche résultat, récompenses) ;
- n'écrit **rien sur l'équipe** : aucun PSP (colonne masquée, `PspGagnes = 0`), aucun gain ni fan (champs masqués, 0 enregistré), blessures **notées pour l'historique sans effet** sur le joueur (pas de `PlayerInjury`, ni RPM, ni BP, ni séquelle, ni mort), et **aucune Haine** (champ masqué, `HaineCible` forcé à null côté service).
- À la confirmation, le match passe **directement à `Termine`** (pas d'après-match, mail « Match confirmé ») ; une correction commissaire le remet à `Termine`, pas en `ValidationCompetences`. Pas de phase de repos avant les playoffs.

⚠️ Pourquoi des ZÉROS enregistrés plutôt qu'un simple « ne pas appliquer » : `ModifierFeuilleAsync` inverse l'ancienne feuille à partir de ce qu'elle porte (PSP, gains, fans, Haines). Une feuille qui ne porte rien n'a rien à inverser, donc une correction ne peut pas abîmer l'équipe. La Haine en est le cas le plus traître : en ligue normale, `TraiterBlessuresAsync` efface `HaineCible` quand le joueur l'avait déjà ; en résurrection ce traitement ne tourne pas, et une `HaineCible` laissée sur la feuille ferait retirer à la correction une Haine que le joueur possédait AVANT.

Se combine avec la **saisie libre** (cas du tournoi : équipe créée librement puis figée) ; le bouton « Modifier » de l'équipe reste disponible pour corriger une erreur, c'est un geste manuel et non une évolution. Colonne additive à `false` par défaut : les ligues existantes ne changent pas. Suit l'export/import de ligue.

**Passer une ligue lancée en résurrection (ou l'en sortir)** : bouton « Résurrection » sur `Ligues/Detail.razor` (commissaires), commande dédiée `LeagueService.DefinirModeResurrectionAsync` — `ModifierLigueAsync` refuse tout dès `EnCours`, même modèle que le brouillard. **Rien de rétroactif** : ce que les équipes ont déjà gagné reste acquis. La règle est mémorisée **sur chaque feuille** au moment de la saisie (`MatchSheet.SansEffetEquipe`), et c'est ce drapeau de FEUILLE — pas celui de la ligue — que lisent la confirmation, la correction, la page d'après-match et l'affichage d'une feuille existante. Sans lui, corriger un match joué AVANT le passage retirerait ses PSP, blessures et Haine sans les remettre, en laissant ses gains : l'équipe serait abîmée. Un match déjà en après-match au moment du passage se termine normalement (les coaches font leur après-match). Le sens inverse (quitter le mode) suit le même mécanisme. Seules la saisie d'une NOUVELLE feuille et la phase de repos lisent le drapeau de la ligue.
