# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```bash
# Build
dotnet build src/BolDeSangManager/BolDeSangManager.csproj

# Run (dev, port 5129)
cd src/BolDeSangManager && dotnet run

# EF Core migrations
cd src/BolDeSangManager
dotnet ef migrations add <NomMigration>
dotnet ef database update

# Reset DB (dev only — supprime et recrée)
rm Data/boldesang.db && dotnet run   # le DbSeeder repeuple automatiquement

# Tests
dotnet test tests/BolDeSangManager.Tests/BolDeSangManager.Tests.csproj
```

## Architecture

Blazor Server (.NET 9) avec Identity, MudBlazor 8.6.0, EF Core 9 + SQLite, QuestPDF, QRCoder, Markdig.

```
src/BolDeSangManager/
├── Data/
│   ├── Models/         # Entités EF Core (Game, League, Team, Match, Skill, AppConfig…)
│   ├── Enums/          # Enums.cs — tous les enums du domaine
│   ├── Seeding/        # Seed BB + DB, seuils d'XP, catégories standard
│   ├── ApplicationDbContext.cs
│   ├── ApplicationUser.cs   # IdentityUser + PseudoCoach + EstSupprime
│   └── DbSeeder.cs     # Seed idempotent + migrations auto au démarrage
├── Helpers/            # DisplayHelpers (couleurs/labels), BrouillardHelpers, accès compétences
├── Services/           # Logique métier (tous Scoped)
│   ├── LeagueService       # Lifecycle ligue : créer → inscriptions → saison → playoffs → supprimer
│   ├── TeamService         # Roster : créer équipe, recruter, améliorer, VEA, corrections d'XP
│   ├── MatchService        # Saisir/confirmer feuille, après-match, clôture auto, PSP/blessures/gains
│   ├── CalendrierService   # Export iCalendar (.ics) RFC 5545 des matchs programmés
│   ├── StaffService        # Staff d'équipe, prix copiés par ligue (StaffType → LeagueStaffType → TeamStaff)
│   ├── MarkdownService     # Rendu des règlements (Markdig sans HTML brut + filtrage javascript:/data:)
│   ├── AuthorizationService# IAuthorizationService — toutes les vérifs de rôle
│   ├── DataEditService     # CRUD données de jeu + clonage de version + Réserve
│   ├── PdfService          # Export QuestPDF (feuille d'équipe A4 + QR code match)
│   ├── LeagueExportService # Export/import JSON d'une ligue complète
│   ├── GameDataExportService     # Export/import des données d'une RulesVersion
│   ├── PersonalDataExportService # Export RGPD du dossier d'un coach
│   ├── UserAccountService  # Suppression de compte : verdict, suppression dure ou anonymisation
│   ├── GmailEmailSender    # IEmailSender<ApplicationUser> via Gmail SMTP (MailKit)
│   └── SettingsService     # Clés/valeurs persistées en DB (AppConfig)
├── Components/
│   ├── Layout/             # MainLayout (dark MudBlazor), AccountLayout, NavMenu, MudProviders
│   ├── Account/Pages/      # Parcours NON connecté uniquement (Login, Register, mot de passe
│   │                       # oublié, confirmation d'e-mail) + SupprimerCompte — SSR
│   └── Pages/
│       ├── Admin/                  # Index (Utilisateurs, Paramètres), Donnees (CRUD + Réserve)
│       ├── Ligues/                 # Index, Creer (= création ET édition), Detail, CalendrierLibre, PhaseRepos
│       ├── Equipes/                # Index (/equipes, « Mes équipes »), Rejoindre, Detail
│       ├── Matchs/                 # Index, Feuille, Detail, Validation, ApresMatch
│       └── Profil/Index.razor      # /profil — pseudo, e-mail, mot de passe, RGPD, suppression
└── wwwroot/app.css     # Dark mode custom CSS pour pages Account (SSR)
```

⚠️ **Les pages Identity sont en SSR** : aucun composant MudBlazor *interactif* (`MudTextField`, `MudSelect`, `MudCheckBox`…) n'y fonctionne. Utiliser `InputText` + les classes `.account-*` de `app.css`, comme sur `Login.razor`. Les `MudButton` / `MudAlert` non interactifs passent, eux, sans problème. Ne jamais s'appuyer sur des classes **Bootstrap** (`row`, `col-*`, `btn`, `alert`, `form-floating`) : elles n'existent pas dans ce projet et le HTML tombe sans aucun style.

## Points clés du domaine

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

**Page « Règles »** (`/regles`, tickets #20 et #22) : consultation **en lecture seule** du
contenu d'une version de règles, ouverte à **tous les membres connectés** (pas au public :
les textes complets viennent du livre de règles et ne nous appartiennent pas). Sélecteur
de version préréglé sur la version active de chaque jeu ; onglets Présentation, Races
(« Collèges » en Dungeon Bowl), Compétences, Star players. Rien n'y est éditable : la
saisie reste dans « Édition des données ». La **Présentation** est un texte libre mis en
forme (`RulesVersion.Presentation`, même rendu Markdown que `League.Reglement`), saisi par
admin / grand commissaire ; comme tout champ de version, il suit le **clonage** et
l'**export/import de version**.

⚠️ La route `/ligues/creer` n'a plus l'attribut `[Authorize(Roles = "Admin,GrandCommissaire")]`
(un commissaire doit pouvoir éditer **sa** ligue). La garde de rôle en création est donc
**dans le code** d'`OnInitializedAsync` : ne pas la retirer en croyant l'attribut suffisant.

**Sécurité des comptes et des pages** (audit du 25/11/2026) :
- **Toute page exige une connexion**, sauf la liste explicite de `PagesAuthorizeTests` (parcours non connecté, `/a-propos`, `/Error`). Une nouvelle page sans `@attribute [Authorize]` fait échouer ce test : `/ligues`, la fiche de ligue, son calendrier et les fiches d'équipe étaient consultables sans compte. « Fiches d'équipe publiques » (#5) veut dire visibles de tous les **membres**.
- **Aucun mot de passe Admin par défaut** (`DbSeeder.SeedAdminUserAsync`) : le dépôt et l'image Docker sont publics. L'Admin initial n'est créé que si **aucun** Admin n'existe ET que `BolDeSang__AdminPassword` est fourni ; un compte ordinaire portant l'e-mail configuré n'est jamais promu. L'ancien code recréait un Admin au mot de passe public dès que l'e-mail configuré n'existait plus. En dev : `dotnet user-secrets set BolDeSang:AdminPassword …`.
- **Verrouillage** : 5 échecs → 5 minutes (`ConfigurationIdentite`, partagé par `Program.cs` et les tests ; `lockoutOnFailure: true` dans `Login.razor`, message affiché sur place). ⚠️ Un compte avec `LockoutEnabled = 0` n'est jamais verrouillé : les comptes créés par Identity l'ont à 1, seuls des comptes insérés à la main (tests `coach.<race>@test.fr` en dev) y échappent.
- **Redirection après connexion** : `RedirectionLocale.Chemin` (dans `IdentityRedirectManager.cs`) ramène à l'accueil tout `ReturnUrl` qui sort du site — `//evil.com`, antislash, schéma, caractère de contrôle. Le squelette Identity acceptait `//evil.com`.
- **Délai entre deux mails** (`EmailResendCooldownService`, singleton thread-safe) : 5 min par adresse ET par type (`TypeEnvoiMail.Confirmation` / `Reinitialisation`), sur l'inscription, le renvoi de confirmation et « mot de passe oublié ». Refus silencieux (même page) pour ne pas révéler l'existence d'un compte.

**Suppression de compte** (`UserAccountService`) : quatre FK pointent vers `ApplicationUser` en **Restrict** — `Team.CoachId`, `League.CommissaireId`, `MatchSheet.SaisiParId`, `LeagueCommissioner.UserId`. Supprimer la ligne d'un coach ayant joué échouerait, et passer ces FK en `Cascade` détruirait l'historique sportif **d'autres** coaches (une feuille de match est validée par deux personnes). D'où la règle : **suppression dure seulement si le compte n'a aucune trace, anonymisation sinon**. L'anonymisation garde la ligne mais écrase les données personnelles (email en `@local.invalid`, pseudo « Coach supprimé », `PasswordHash = null`, rôles retirés, `LockoutEnd` au maximum) — conforme au droit à l'effacement, sans casser les classements. L'ancienne adresse redevient libre pour une réinscription, qui repart d'un compte neuf.

⚠️ **Consigne pour le futur** : toute **nouvelle FK vers `ApplicationUser`** doit être soit *nullable + SetNull*, soit ajoutée au comptage de `EvaluerSuppressionAsync` — sinon la suppression dure d'un compte considéré comme vierge échouera au `SaveChanges`. **Ajouter aussi le nouveau lien à `PersonalDataExportService`** : ce qui rattache un compte à des données le rend exportable au titre du droit d'accès.

**Espace « Mon compte » : un seul écran, `/profil`.** Les pages générées par le squelette Identity (`/Account/Manage/*`) ont été **supprimées** : elles faisaient doublon avec `/profil` (pseudo, e-mail, mot de passe y sont déjà, en mieux) et étaient rendues en Bootstrap alors que le projet est en MudBlazor. Restent sous `/Account/` les seules pages du parcours *non connecté* (Login, Register, ForgotPassword, ResetPassword, ConfirmEmail…) plus `/compte/supprimer`. La **double authentification a été retirée** (pages de gestion et écrans de connexion `LoginWith2fa` / `LoginWithRecoveryCode`) : aucun compte ne l'utilisait et plus rien ne permettait de l'activer. `PasswordSignInAsync` ne traite donc plus `RequiresTwoFactor` — le réintroduire suppose de restaurer ces écrans.

**Export RGPD** (`PersonalDataExportService`, endpoint `POST /Account/ExporterMesDonnees`, bouton dans `/profil`) : l'export du squelette Identity ne sortait que les propriétés marquées `[PersonalData]`, soit l'e-mail et deux drapeaux techniques — sans le pseudo, les équipes ni les matchs, c'est-à-dire sans ce que l'association détient réellement sur la personne. Le service produit un JSON indenté, en français, accents non échappés : compte (pseudo, rôles, date d'inscription), équipes avec leurs joueurs, matchs **du point de vue du demandeur** (`MonEquipe` / `Adversaire` / `MonScore` sont inversés selon qu'il joue à domicile ou à l'extérieur), ligues gérées, feuilles saisies. Limite volontaire : les autres coaches n'apparaissent que par le **nom public** de leur équipe — leurs données leur appartiennent.

Affichage : utiliser `DisplayHelpers.NomCoach(user)` et **jamais** `PseudoCoach` directement, sinon un identifiant technique (`compte-supprime-a1b2c3d4`) s'affiche aux autres coaches.

**Catégorie d'équipe** (`TeamType.Categorie`, colonne SQL `CategorieLrb`) : catégorie officielle du LRB (p.94), de **1** (équipes les plus performantes, qui pardonnent le mieux les erreurs) à **4** (les plus faibles, souvent les équipes de « Minus »). **0 = non renseignée.** Purement **informative** : elle oriente le choix d'un nouveau coach et s'affiche sur l'écran de choix de race, la feuille d'équipe et le PDF, mais ne déclenche **aucune mécanique**. Dans le LRB elle sert aussi au Jeu Égal (les catégories basses reçoivent plus de points de compétence), que l'application ne gère pas — l'y brancher serait un chantier distinct.

⚠️ Il n'y a **ni valeur de seed ni backfill** : c'est un choix produit, les commissaires font la passe de saisie depuis l'Admin. Une base fraîchement migrée affiche donc « à renseigner » partout, ce qui est l'état attendu et non un bug.

⚠️ **Ne pas confondre avec `TeamType.StyleJeuObsolete`** (enum `TeamCategory` : Bashy/Staller/Agile/Specialist), un « style de jeu » maison absent du livre de règles. Sa colonne SQL garde son nom d'origine `Categorie` — d'où le `[Column]` explicite sur les deux propriétés — pour que la migration reste purement additive. Elle n'est plus ni écrite, ni affichée, ni clonée, ni exportée. Ne jamais la lire, ne jamais réordonner l'enum (EF persiste ces valeurs en `int`).

⚠️ L'export JSON d'une version nomme le champ **`CategorieLrb`**, volontairement différent de l'ancien `Categorie`. Réutiliser le même nom aurait fait relire un vieil export où `Categorie: 2` valait « Agile » comme « catégorie LRB 2 » — une donnée fausse et silencieuse. Un fichier antérieur s'importe donc avec `Categorie = 0`, ce qui est exact.

**Règles spéciales d'équipe** (`SpecialRule` + `TeamTypeSpecialRule`) : catalogue des règles du LRB (p.93-94) porté par la `RulesVersion`, comme les compétences et le staff, avec une liaison N-N vers les fiches d'équipe. **Liste ouverte, éditable depuis l'Admin** (onglet « Règles spéciales » de `/admin/donnees`) ; le rattachement à une race se fait depuis sa fiche.

Principe central : **une règle sans `Code` est purement DESCRIPTIVE** — elle s'affiche sur la feuille d'équipe et le PDF, et se joue à la table. C'est le cas par défaut, et celui de toute règle qu'une future édition apportera : l'association peut donc suivre une nouvelle saison sans développement. Un `Code` (voir `SpecialRuleCodes`) branche un comportement écrit une fois dans le code. **Une seule règle est branchée aujourd'hui** : « Favori de… ». Un test verrouille ce fait pour qu'ajouter un `Code` reste un geste conscient.

⚠️ `TeamType.ReglesSpeciales` (texte libre) reste en base et sert de **repli d'affichage** tant qu'une race n'a aucune règle rattachée. Il n'est plus la source de vérité.

**« Favori de… »** (`Team.DiviniteChoisie`) : les divinités permises sont définies **sur la fiche de race** (`TeamTypeSpecialRule.OptionsChoix`, CSV) ; le **commissaire** choisit celle de chaque équipe dans cette liste depuis la fiche d'équipe. Le coach ne saisit rien — le LRB rend le choix définitif. Une seule option = divinité **imposée**, assignée automatiquement à la création (Pestiférés → Nurgle) ; plusieurs options = l'équipe naît sans divinité plutôt qu'avec un choix arbitraire. `DefinirDiviniteAsync` valide côté service contre les options de la race et enregistre la forme canonique de la liste, pas la saisie brute.

⚠️ Un cas particulier (ex. Nordiques, dont le LRB conditionne Khorne au choix de la ligue thématique — non modélisé) se règle en **élargissant les options de la race**, jamais en rattachant une règle à une équipe isolée : il n'existe pas de règle spéciale par équipe, et en introduire une obligerait à fusionner deux sources partout où les règles sont lues.

**Rôles** : `Commissaire` et `Coach` (ASP.NET Identity). Le commissaire crée les ligues et administre ; les coaches créent des équipes, saisissent les feuilles et **font tourner le match de bout en bout sans lui**.

**Cycle de vie d'une ligue** :
`Creation` → `Inscription` → `EnCours` → `PlayOffs` → `Termine`

**Cycle de vie d'un match** :
`Programme` → `AJouer` → `FeuilleEnSaisie` → `ValidationCompetences` → `Termine`

⚠️ **`ValidationCompetences` est mal nommé** : ce n'est PAS une attente de validation par le commissaire, c'est la **phase d'après-match des deux coaches** (c'est d'ailleurs le libellé affiché par `DisplayHelpers` : « Après-match »). Chaque coach y dépense ses XP, recrute et achète ses relances via `ValiderApresMatchAsync` ; **quand les deux ont validé, le match passe à `Termine` tout seul** (auto-clôture dans `MatchService`). Le commissaire n'est sur le chemin de personne.

**Le commissaire n'est jamais requis pour jouer.** Ses actions sur un match sont toutes *optionnelles et correctives* : éditer une feuille erronée, et « Forcer la clôture » — explicitement décrit dans l'UI comme réservé au cas où un coach ne peut pas faire son après-match. Le bouton « Valider les XP » de `Matchs/Detail.razor` ouvre cette page corrective ; **il ne conditionne aucune progression**. Conséquence vérifiée en conditions réelles : une ligue dont le commissaire supprime son compte **continue normalement** — saisie, confirmation, après-match, classement, tout fonctionne entre coaches.

**PSP (Points Star Player)** : calculés à la saisie de la feuille selon le **barème d'XP de la ligue** (`XpBareme`, défauts LRB : TD×3, Passe×1, Interception×2, Élim×2, MVP+4, **Déviation×0, Agression×0**). Les seuils ouvrent droit à une amélioration que **le coach choisit lui-même** pendant son après-match (`AppliquerAmeliorationAsync`) — aucune approbation d'un tiers n'est requise. ⚠️ Ne jamais réécrire ces valeurs en dur dans un écran : les bandeaux d'aide s'interpolent depuis le barème résolu.

**Dépense des PSP à l'après-match et en phase de repos** (composant partagé `ChoixAmeliorations`, même rendu sur `Matchs/ApresMatch.razor` et `Ligues/PhaseRepos.razor`) :
- **Tout joueur actif de l'effectif ayant des PSP** peut progresser, qu'il ait une ligne sur la feuille de ce match ou non (LRB). L'ancien écran ne proposait que les joueurs de la feuille, qui ne porte que ceux qui ont agi : des PSP accumulés restaient inutilisables.
- **Plusieurs améliorations par joueur** dans le même après-match, tant que la cagnotte le permet : compétences (principale / secondaire déduite des accès) **et augmentations de caractéristique** (M, F, AG, CP, AR — le D8 se lance à la table, le coach saisit la carac obtenue). Chaque ligne a son coût PSP proposé selon son **rang** (la 2e amélioration prise dans le même après-match est au rang suivant), corrigeable à la main ; le « reste » se décompte sur toutes les lignes du joueur.
- **Limites LRB bloquantes, côté service** (`TeamService.AppliquerAmeliorationAsync`, l'écran ne fait que griser) : 6 améliorations au plus par joueur, et +2 au plus sur une même caractéristique.

**Couleur de ligue** (`League.Couleur`, `#RRGGBB`, nullable) : distingue les ligues sur le calendrier de l'accueil (liseré + fond sur la grille du mois, pastille dans la liste mobile, le détail du jour et le bloc « Ligues en cours » ; nom de la ligue dans l'infobulle — pas de légende, choix produit). Une seule fonction de lecture, `CouleursLigue.Effective(ligue)` : la couleur choisie, sinon une teinte dérivée de l'Id (filet de sécurité seulement). Au démarrage, `DbSeeder.AttribuerCouleursLiguesAsync` colore les ligues **sans couleur** (ligues antérieures), chacune la plus éloignée des couleurs en place, ligues non terminées d'abord ; il ne remplit que les vides, n'écrase jamais un choix et ne trouve plus rien dès le deuxième démarrage. La seule teinte dérivée de l'Id ne suffisait pas : des Id éloignés tombaient sur des teintes voisines (trois jaunes sur la base de dev). À la création, `CouleursLigue.Proposer` enregistre la teinte la plus éloignée de celles des ligues non terminées. Le commissaire la change **à tout moment** (sélecteur libre) via sa propre commande `DefinirCouleurAsync` sur la fiche de ligue — pas via `ModifierLigueAsync`, verrouillé dès `EnCours`. La lisibilité ne dépend pas du choix : fond toujours translucide, texte clair ou foncé selon la luminance. Suit l'export/import de ligue (champ optionnel, absent ⇒ couleur dérivée).

**Barème de points de classement** (`BaremePoints`, `Team.PointsLigue`) — le *seul* paramètre de ligue modifiable **saison lancée**, avec `Reglement` et `ModeBrouillard`. Deux niveaux, comme le barème d'XP : les valeurs plates (victoire / nul / défaite + 6 bonus par action) appartiennent à la `RulesVersion` et sont **copiées** sur la `League` à sa création ; les **paliers** (`PalierPointsLigue`, 0..N) n'existent qu'au niveau ligue — c'est un choix de format, pas une règle d'édition.

- Un palier se lit « **à partir du tour N inclus**, une victoire vaut V… », et c'est le palier au **plus grand seuil atteint** qui s'applique. Les points de BASE décrivent donc le cas normal (le match se décide tôt) et un palier la dégradation quand la rencontre traîne : base 3000, « à partir du tour 13 » → 2000. ⚠️ Le sens inverse (« jusqu'au tour N ») avait été implémenté d'abord et se lisait à l'envers — corrigé par la migration `RenommerPalierAPartirDuTour` (simple `RenameColumn`). Le seuil se compare à `MatchSheet.NombreDeTours`, **nullable** : non renseigné (feuilles antérieures) ⇒ points de base, jamais une exception ni un zéro. Le champ n'est proposé sur la feuille que si la ligue a des paliers.
- Les bonus (TD, Élim, Int, Passe, **Déviation**, **Agression**) sont comptés **par équipe** — somme des lignes joueurs de son côté — et **s'additionnent** aux points de match dans le même total. Défaut 0 partout.
- ⚠️ **Ne PAS passer par `ModifierLigueAsync`** : il lève dès `Statut >= EnCours`. La commande dédiée est `LeagueService.ModifierBaremePointsAsync` (garde `PeutGererLigueAsync`), qui enchaîne sur `RecalculerClassementAsync` — bouton « Barème du classement » sur `Ligues/Detail.razor`, `BaremePointsDialog` (mode **détaché** avec `LigueId = 0` pour la création, où il rend le barème sans rien écrire).
- **Le recalcul est ce qui rend l'édition en cours de saison sûre.** `RecalculerClassementAsync` remet à zéro puis rejoue toutes les feuilles ; la mise à jour au fil de l'eau (`MatchService`) et lui appellent la **même fonction pure** `BaremePoints.PointsEquipe`. Un test prouve qu'ils convergent, un autre que le barème par défaut (3/1/0, aucun bonus) laisse les totaux **inchangés** — c'est la garantie de non-régression au déploiement. Contrairement à `Team.Tresorerie`, `PointsLigue` est intégralement reconstructible : d'où l'exception au verrou « valeur dérivée stockée ».
- `CompterMatchsSansNombreDeToursAsync` alimente l'alerte de rattrapage sur la fiche de ligue (0 si la ligue n'a aucun palier). **Pas de départage** à égalité : tri sur les points seuls, l'association tranche à la main.
- Migration `AddBaremePointsLigue`, purement additive. ⚠️ Le scaffolder EF écrit `defaultValue: 0` pour tout `int` non nullable et **ignore les initialiseurs C#** : `PointsVictoire` (3) et `PointsNul` (1) ont été corrigés **à la main** sur `RulesVersions` ET `Leagues`. Sans ça, toutes les ligues existantes passaient à 0 point par victoire, en silence.
- Propagation obligatoire pour toute évolution : clonage de version, `GameDataExportService`, `LeagueExportService` (paliers compris) et `SupprimerLigueAsync` (`ExecuteDeleteAsync` ne cascade pas). Les champs sont **optionnels** dans les DTO et retombent sur `BaremePoints.ParDefaut()`, jamais sur `?? 0`.

**Rappel des accès à l'après-match** (`ChoixAmeliorations`, donc aussi en phase de repos) : chaque carte de joueur affiche ses accès en toutes lettres (« Principale : Agilité, Générale · Secondaire : Force », lus via `AccesCategories`), et la liste des compétences proposées est regroupée sous deux titres, Principale puis Secondaire (les compétences « hors accès » en dernier quand la case est cochée).

**Compétence gagnée en match** (`MatchPlayerRecord.CompetenceGagneeSkillId`) : un joueur peut gagner une compétence PENDANT un match (Solitaire, Navigateur du Warp lors d'un match spécial…). Elle se note sur la feuille, à côté de la Haine (saisie et correction, cartes et tableau), parmi **tout le catalogue de la version**, sans filtre d'accès ; une compétence absente du catalogue s'ajoute dans Admin → Données, sans développement. Saisie par le coach avec le reste de la feuille et appliquée dès la saisie, comme les blessures et les PSP (l'adversaire la voit au moment de confirmer), sous forme d'une `PlayerImprovement` de type `CompetenceGagneeEnMatch` (ajouté en fin d'enum, rattachée à la feuille par `MatchSheetId`) : **0 PSP**, mais la **VEA augmente comme pour une compétence secondaire**. Elle ne compte ni dans les 6 améliorations du LRB ni dans le rang des suivantes (`LimitesAmelioration.NombreProgressions`, aussi utilisé par la colonne « Améliorations » de la fiche d'équipe). Le service refuse une compétence d'une autre version. Comme pour la Haine, la ligne de feuille ne garde que ce qu'elle a réellement ajouté (compétence déjà possédée → rien), et une correction de feuille l'inverse. En mode résurrection, le champ est masqué et rien n'est appliqué.

**Renvoi d'un joueur** (LRB, après-match « Embauches, Renvois et Retraites Temporaires », étape 3) : section « Renvoyer un joueur » de `Matchs/ApresMatch.razor`, appliqué à la validation avec le reste de l'après-match (`ValiderApresMatchCoachAsync`, désormais **en transaction** : tout ou rien). Le joueur reste en base pour l'historique des feuilles : `EstRetraite = true` (il sort donc de tous les filtres d'effectif, VEA, PDF, feuilles) **et** `TeamPlayer.RenvoyeLe` renseigné, qui le distingue d'une retraite temporaire. ⚠️ Rien ne doit lever `EstRetraite` d'un renvoyé : l'inversion d'une retraite temporaire (correction de feuille, saisie libre) écrit `EstRetraite = RenvoyeLe is not null`. Minimum : un renvoi ne doit pas **amener** l'effectif éligible (présent, sans « rate le prochain match », recrues du même après-match comprises) sous `RulesVersion.MinJoueursApresRenvoi` — 11 en Blood Bowl (LRB S3), 0 = aucun minimum en Dungeon Bowl ; réglable dans l'onglet Barèmes, cloné et exporté. Une seule fonction pour l'écran et le service : `TeamService.RefusRenvoi`. Un joueur en retraite temporaire est encore sur la Liste d'Équipe : il peut être renvoyé. En saisie libre, aucun minimum, et la corbeille de « Modifier » supprime un joueur jamais aligné mais **renvoie** un joueur déjà présent sur une feuille. Une correction de feuille n'annule pas un renvoi (pas plus qu'une recrue).

**Derniers matchs joués** (accueil + page `/matchs/joues`) : fil d'actualité de l'association, **toutes ligues confondues**, ouvert à tout membre connecté. Un match compte comme « joué » dès que son score est **confirmé par les deux coachs** (`ValidationCompetences`, `Termine`, `Concede`) — l'après-match peut être en cours ; une feuille seulement saisie (`FeuilleEnSaisie`) n'y figure pas. Tri sur `DateJouee` (heure de saisie de la feuille) décroissante. L'accueil montre les 3 derniers dans une carte dont le titre mène à la page complète (filtre par ligue, « Voir plus »). Chaque carte (`Components/Shared/CarteResultat.razor`) résume **par joueur** et par équipe : marqueurs, éliminations, blessures (toutes, « rate le prochain match » compris) et JPV ; les actions à zéro ne s'affichent pas. Le résumé est construit côté service (`MatchService.GetMatchsJouesAsync` → `ResumeMatch`), jamais dans l'écran. Le mode brouillard ne masque que l'avenir : un résultat passé reste visible.

**Correction d'une feuille par un commissaire** (`Matchs/Detail.razor`) : l'écran reprend **le même rendu que la saisie** (cartes à steppers, composant partagé `SelecteurJoueurMatch`, champ XP manuel, gains saisis) — une table à 11 colonnes était illisible et le commissaire avait deux interfaces à connaître. On peut **ajouter et retirer des joueurs**, pas seulement éditer les lignes existantes : un joueur oublié à la saisie ne recevait sinon jamais son XP et ses actions n'entraient pas au classement. `ModifierFeuilleAsync` **inverse** l'ancienne feuille (points, PSP, gains, fans, blessures, améliorations) puis réécrit tout — l'XP d'un joueur ajouté est donc créditée, un joueur déjà présent n'est pas compté deux fois, et corriger les gains ne reporte que l'**écart** sur la trésorerie.

⚠️ Deux pièges de ce chemin : à l'ouverture on ne « pince » `XpSaisie` que sur les lignes dont la valeur en base **diverge** du barème (sinon aucune ligne ne suivrait plus les steppers), et `PspGagnes` doit partir explicitement au service — son repli `if (PspGagnes <= 0)` recalculerait sinon et ignorerait une saisie manuelle.

**Deux modes de saisie des actions : Cartes et Tableau** (saisie `Matchs/Feuille.razor` ET correction `Matchs/Detail.razor`, même rendu) : une bascule en tête de feuille passe d'un mode à l'autre **sans perte** — les deux modes lisent et écrivent la **même liste de lignes en mémoire**, il n'y a pas d'état propre à un mode. **Cartes** : on ajoute un joueur par le sélecteur, sa carte (steppers +/−) s'insère **en haut** de la liste pour être saisie tout de suite. **Tableau** : une table par équipe listant **tout l'effectif** (morts et retraités exclus), une ligne par joueur, colonnes TD / Passes / Int / Élim / Dév / Agr / JPV / PSP (modifiable, mêmes règles que la carte) / Blessure (séquelle et Haine comprises) ; sur téléphone la table défile horizontalement, colonne du nom figée. Un joueur dont la ligne reçoit une valeur devient une ligne de la feuille (et apparaît donc en mode Cartes) ; une ligne du tableau restée vierge n'est **pas** enregistrée. Aucun changement de service ni de base pour la saisie elle-même : les deux modes envoient le même `MatchPlayerRecord` à `SaisirFeuilleMatchAsync` / `ModifierFeuilleAsync`. Le **dernier mode choisi est mémorisé sur le compte** (`ApplicationUser.ModeSaisieFeuille`, enum `ModeSaisieFeuille` persisté en int, null = cartes ; migration additive `AjoutModeSaisieFeuille`) via `PreferencesMembreService`, lu et écrit par `BasculeModeSaisie` lui-même : il suit le membre d'un appareil à l'autre et vaut pour la saisie comme pour la correction.

**Une correction ANNULE l'après-match des DEUX coaches** (améliorations, XP dépensée restituée, blessures) et rouvre le match en `ValidationCompetences`. Le coach doit le savoir, sinon il retrouve un écran vierge sans comprendre : `MatchSheet.CorrigeeLe` + `ScoreAvantCorrection*` alimentent un **bandeau d'avertissement** sur `Matchs/ApresMatch.razor` (ancien score → nouveau, notes du commissaire) et un **mail dédié** « Votre feuille de match a été corrigée » — surtout pas le mail « Match confirmé », qui laissait croire à une notification déjà reçue.

**Blessures** (ticket #26, Tableau d'Élimination du LRB p.42) : `InjuryType` distingue **Amoché** (`ManqueSuivant` → RPM), **Blessure sérieuse** (`BlessurePersistante` → une BP, sans caractéristique, + RPM), **Séquelle** (`Sequelle` → −1 sur `StatAffectee`, obligatoire, + RPM) et **Mort**. ⚠️ BP ≠ Séquelle : la BP n'a aucun effet immédiat, elle donne +1 au jet d'élimination par BP détenue — c'est un **compteur affiché** (fiche d'équipe, PDF), pas une modification de profil. Avant #26, `BlessurePersistante` appliquait en réalité une séquelle et ne posait aucun RPM ; une migration a reclassé en `Sequelle` les lignes `BlessurePersistante` qui portaient une caractéristique. Enum persisté en int ET exporté par **nom** (`JsonStringEnumConverter`) : ne jamais renommer ni réordonner ses membres. `RetraiteTemporaire` reste non conforme au livre (choix du coach après une Séquelle, joueur compté dans les 16) — sujet séparé.

**Star players en saisie libre : UNIQUEMENT par le coup de pouce « Star player »** (`Inducement.EstStarPlayer`, case réglable en Admin ; décision produit du 24/11/2026, retour de la Coupe GBLR). Une ligne de coup de pouce star porte **une** star du catalogue (`TeamInducement.StarPlayerId`, `Restrict`), cherchée dans un champ texte + `<datalist>` (`Components/Shared/RechercheStar.razor`) parmi les stars **accessibles à la race** (même filtre que `GetStarPlayersAccessiblesAsync` ; une star déjà détenue reste valable si l'accès change). Un nom absent de la liste n'est **pas** retenu (sans fiche, pas de caractéristiques). La fiche s'affiche dès que le nom correspond, le prix de la star est proposé et reste modifiable, la quantité est ramenée à 1. La star est une **ligne de l'effectif** : tableau « Star players » sous l'effectif (lecture seule), ligne ★ avec ses caractéristiques sur le PDF, prix de la ligne dans la VEA ; jamais sur les feuilles de match. La même star sur deux lignes : refusé. ⚠️ L'ancien chemin `TeamStarPlayer` (stars choisies hors coup de pouce) est **retiré des écrans et des services** ; la table reste en base (aucune migration destructive), seulement comptée par `SupprimerStarPlayerAsync` à cause de sa FK.

**Coups de pouce de l'équipe en saisie libre** (`TeamInducement`, même modèle que les star players) : dans une ligue en « Saisie libre » seulement, une équipe détient des coups de pouce du catalogue de sa version, **avec une quantité**. Tout le catalogue est proposé : la `Restriction` est du texte libre, affichée mais jamais vérifiée. Choix à la création, puis par « Modifier » ou par le crayon de la section « Coups de pouce » (onglet Staff de la fiche), via le composant partagé `SelecteurCoupsDePouce` ; chaque changement de quantité est tracé. **Prix unitaire = `CoupsDePouceEquipe.PrixUnitaire`** (prix saisi par le coach, sinon celui du catalogue) **× quantité ajouté à la VEA** (décision produit, alors que le LRB les exclut). Un coup de pouce à prix variable (`Cout = 0` au catalogue) reçoit un **prix saisi par le coach** sur sa ligne (`TeamInducement.PrixSaisi`) ; sur un prix fixe, un prix saisi est refusé. Seul le seed initial des coups de pouce et des stars d'une version VIDE est automatique : comparer par nom à chaque démarrage recréait tout élément renommé en admin. Rien n'est débité de la trésorerie. Quantité au-delà de `QuantiteMax` : simple avertissement. Une ligne « Coups de pouce » s'imprime toujours sur le PDF d'équipe, indépendamment de la case qui imprime le catalogue complet. Liaison vers `Inducement` en `Restrict` : supprimer du catalogue un coup de pouce détenu est refusé.

**« Modifier » pendant le tournoi (saisie libre)** : en ligue classique, `Equipes/Rejoindre.razor?teamId=` n'existe que pendant les inscriptions et passe par `TeamService.ModifierEquipeAsync`, qui **supprime puis recrée tout le roster**. En saisie libre, le bouton reste visible après les inscriptions, pour le coach ET le commissaire de la ligue, mais l'écran bascule en **mode tournoi** : `SaisieLibreService.ModifierEquipeEnCoursAsync`, une transaction qui ne touche **jamais** aux joueurs existants (affichés en lecture seule ; ils se modifient par le crayon de leur ligne), permet d'en **ajouter** (sans débit : la trésorerie saisie fait foi) et réécrit nom, trésorerie, staff, stars et coups de pouce, chaque changement tracé. ⚠️ Ne jamais router ce mode vers `ModifierEquipeAsync` : PSP, compétences et blessures seraient effacés. La refonte complète reste réservée au coach en phase `Inscription` ; le bouton « Supprimer » garde ses règles d'origine.

**Importer une de ses équipes (saisie libre)** (`SaisieLibreService.ImporterEquipeAsync`, bloc « Importer une de mes équipes » au choix de la race sur `Equipes/Rejoindre.razor`) : dans une ligue en saisie libre dont les inscriptions sont ouvertes, un coach **copie** une de SES équipes d'une autre ligue de la **même version de règles** (décisions produit : pas hors saisie libre, pas entre versions, pas pour le compte d'un autre coach). Une équipe ne peut appartenir qu'à une ligue (`Team.LeagueId`) et ses matchs la référencent : on copie, l'originale reste intacte dans sa ligue. Sont repris le nom, la race, la trésorerie, la divinité, les joueurs vivants non retraités (PSP, compétences, améliorations, caractéristiques, blessures, RPM, Haines, capitaine), le staff (apparié à celui de la ligue cible par définition d'origine puis par nom ; absent = signalé, non repris) et les coups de pouce. Repartent à zéro : classement et statistiques. Les liens vers les anciens matchs (`PlayerInjury.MatchId`, `PlayerImprovement.MatchSheetId`, `RecrueGratuiteMatchId`) sont remis à `null` : corriger une feuille de l'ancienne ligue ne doit jamais toucher la copie. `Team.ImporteeDeTeamId` (`int?` sans FK : l'originale peut être supprimée) trace l'origine, interdit d'importer deux fois la même équipe dans une ligue et **interdit la refonte complète** (`ModifierEquipeAsync` supprime puis recrée le roster : il effacerait l'acquis importé) — une équipe importée se modifie en mode tournoi. L'import est tracé dans `ModificationsLibres`.

**Démarrage (`DbSeeder`) : ne jamais réécrire une donnée éditable en admin.** Le seeder tourne à CHAQUE démarrage ; il ne fait que remplir ce qui est vide (catalogue d'une version vierge, ligues thématiques initiales quand la version n'a encore ni coup de pouce ni star). Tout rattrapage de données existantes est une **migration** (jouée une fois grâce à `__EFMigrationsHistory`) : le seeder remettait à 1 le plafond « Maîtres de la Non-Vie » (`LimiteParApresMatch`, 0 = sans limite, choix proposé en admin) et recréait les ligues thématiques supprimées — d'où la migration `PlafondRecruesOffertesUneSeuleFois`. Seul le **branchement** d'une règle (fait une fois, quand son `Code` est vide) pose encore le plafond du livre sur ses liens à 0.

**Gains de match** : saisis manuellement par le coach sur la feuille de match. `MatchService.CalculerGains` fournit une estimation (affluence × 10k × 0,5 + TDs × 10k) affichée en indication, mais la valeur saisie dans les champs `GainsDomicile` / `GainsExterieur` est celle persistée.

**Compétences** : distinguer `EstCompetenceDepart` (liée au poste, chargée via `PlayerPosition.CompetencesDepart`) des compétences acquises (`TeamPlayerSkill.EstCompetenceDepart = false`). `GetEquipeAsync` filtre `Competences.Where(c => !c.EstCompetenceDepart)` — les compétences de départ passent uniquement par `PlayerPosition`.

**Réserve (pool de joueurs socle)** : `PoolPosition` est un poste réutilisable défini au niveau d'une `RulesVersion` (jumeau de `PlayerPosition`, avec ses `PoolPositionSkill` de départ). Design **catalogue/copie**, **bidirectionnel** :
- **Réserve → équipe** : depuis l'édition d'une équipe (race BB / collège DB), le bouton « Importer depuis la Réserve » **copie** les postes choisis en `PlayerPosition` du `TeamType` (`ImporterReserveVersTeamTypeAsync`, sélection multiple).
- **Équipe → Réserve** : dans la colonne *Actions* de la table des postes, l'icône « inventaire » renvoie une **copie** du poste dans la Réserve de sa version (`ExporterPosteVersReserveAsync`, un poste à la fois). Le poste **reste** dans le `TeamType`. Si un poste de réserve porte **déjà le même nom** dans cette version (comparaison insensible à la casse), l'opération est **refusée** avec un message — pas d'écrasement ni de renommage automatique.

Dans les deux sens la copie est **indépendante** (modifier ou supprimer l'un n'affecte pas l'autre) et les compétences de départ suivent. Aucun impact sur le recrutement / la VEA / le PDF : un poste importé est un `PlayerPosition` normal. La Réserve est **par version** : clonée avec la version (`DataEditService.ClonerVersionAsync`) et incluse dans l'export/import complet (`GameDataExportService`, champ `Reserve` optionnel = rétrocompat). En plus, export/import de la **Réserve seule** (`ExportReserveAsync` / `ImportReserveAsync`, import en mode *append*, skills résolus par nom). CRUD via `DataEditService` (`GetReserveAsync`/`AjouterReserveAsync`/`ModifierReserveAsync`/`SupprimerReserveAsync`/`ImporterReserveVersTeamTypeAsync`/`ExporterPosteVersReserveAsync`) et UI dans Admin → Données → onglet **Réserve**. Pool **vide** à l'installation (aucun seed).

**Catégories de compétence** : `SkillCategoryDef` est une **table** portée par une `RulesVersion` (comme la Réserve) — l'ancien enum `SkillCategory` n'est plus la source de vérité. Chaque catégorie a un `Nom` (libellé complet) et un `Code` de **1 à 2 caractères** (étiquette d'affichage uniquement), tous deux **uniques par version** (comparaison insensible à la casse, code normalisé en majuscules). CRUD via `DataEditService` (`GetCategoriesAsync`/`CreerCategorieAsync`/`ModifierCategorieAsync`/`SupprimerCategorieAsync`) et UI dans Admin → Données → onglet **Compétences**, panneau dépliable « Catégories » en tête de l'onglet (replié par défaut ; pas d'onglet dédié). Pas de champ d'ordre : les catégories sont triées **par nom**, les compétences par nom de catégorie puis par nom. Règles : **édition toujours autorisée** (les `Skill` pointent vers `SkillCategoryDefId`, pas vers la lettre) ; **suppression refusée** si au moins une compétence l'utilise (message indiquant le nombre). Les catégories sont clonées avec la version et incluses dans l'export JSON (champ `Categories` optionnel ; `SkillGdDto.CategorieNom` optionnel = rétrocompat, repli sur l'ancien enum via `StandardSkillCategories`). Migration `AddSkillCategories` : matérialise les 6 catégories standard pour chaque version existante et rattache les compétences (backfill SQL).

**Cycle de vie d'une version de règles** (`DataEditService`) — invariants à ne pas casser :
- **Une version active par JEU** (pas une globale). `EstActive` est la version présélectionnée dans l'admin et proposée par défaut à la création d'une ligue (`Ligues/Creer.razor`). `ActiverVersionAsync` bascule le statut en filtrant sur `v.GameId` : désactiver « toutes les autres » sans ce filtre casserait le jeu voisin. Deux versions actives simultanément est donc l'état **normal** avec Blood Bowl + Dungeon Bowl. Bouton dédié (icône ✓) dans Admin → Données → Versions, désactivé sur la version déjà active.
- **Créer une version ne demande que le nom** (+ clonage optionnel). `Ordre` et `EstActive` ne sont plus saisis : l'ordre est calculé automatiquement (max du jeu + 1) et la version n'est active que si c'est la **première du jeu** — sinon on bascule explicitement via le bouton ✓. La colonne `Ordre` reste en base (elle sert au tri de `GetVersionsAsync` / `LeagueService`) mais n'est plus affichée. Le nom est validé à la création comme au renommage (non vide, ≤ 100 caractères, unique par jeu).
- **Renommer est toujours autorisé** (`RenommerVersionAsync`, icône crayon) : tout est lié par id, jamais par libellé — une version active ou utilisée par des ligues se renomme sans risque. Seules contraintes : nom non vide, ≤ 100 caractères, et **unique au sein du même jeu** (insensible à la casse) ; le même nom reste permis dans l'autre jeu. Le nom est `Trim()` avant enregistrement.
- `CreerVersionAsync` ouvre **une seule transaction** englobant la création ET le clonage ; `ClonerVersionAsync` n'ouvre donc **pas** la sienne (transactions imbriquées interdites sur SQLite). Sans cela, un clonage en échec laissait une version vide résiduelle à chaque erreur.
- Le clonage rattache chaque `Skill` à la catégorie clonée ; si la source pointe vers une catégorie d'une **autre version** (donnée incohérente), repli **par nom** sur la catégorie standard homonyme, sinon exception explicite. Recopier l'id étranger provoquait `FOREIGN KEY constraint failed`.
- `CreerSkillAsync` / `ModifierSkillAsync` refusent une catégorie n'appartenant pas à la version de la compétence (`VerifierCategorieDeLaVersionAsync`) — garde-fou qui empêche la corruption de réapparaître.
- `SupprimerVersionAsync` supprime la **Réserve avant** les compétences et les catégories (`PoolPositionSkill → Skill` et `PoolPositionCategoryAccess → SkillCategoryDef` sont en `Restrict`, FK non nullable), et **refuse** la suppression si une `League` référence la version (`League → RulesVersion` est en cascade par convention : sans ce garde-fou, supprimer une version effaçait silencieusement les ligues et leurs matchs).
- Migration `ReparerCategoriesOrphelines` : réparation de **données** uniquement (aucun changement de schéma), idempotente — recrée les catégories standard manquantes par version et réaffecte les seules compétences dont la catégorie est hors de leur version.

✅ **R2b fait** : les accès de compétence d'un poste passent par la table **`PlayerPositionCategoryAccess`** (jumelle `PoolPositionCategoryAccess` pour la Réserve) — un lien vers `SkillCategoryDef` + un booléen principal/secondaire. Les codes de catégorie à 2 lettres sont donc pleinement utilisables. Lire les accès via `CategoryAccessHelpers` / `AccesCompetencesHelpers`, jamais en découpant une chaîne. Les colonnes `CompetencesPrincipales` / `CompetencesSecondaires` (`TeamType`, `PoolPosition`) subsistent en base par compatibilité mais **ne sont plus la source de vérité** : ne pas les réintroduire dans du code neuf.

**Accès aux compétences à l'après-match** (`AccesCompetencesHelpers`, R7) : on ne propose que les catégories accessibles au poste ; principal/secondaire est **déduit** de l'accès (et pilote la hausse de valeur +20k / +40k) au lieu d'être coché à la main ; les compétences Élite sont masquées par défaut ; une case « hors accès » réaffiche tout, garde-fou franchissable en connaissance de cause pour les règles maison.

**Export JSON** (`LeagueExportService`) : résout les références par nom (Game, TeamType, PlayerPosition, Skill) pour être portable entre instances.

**QR code dans le PDF** : `PdfService.GenererFeuilleEquipe` accepte `matchProchain` et `urlExterne`. Si les deux sont fournis, un bloc QR code est inséré dans la feuille d'équipe, pointant vers `{urlExterne}/matchs/{matchId}/feuille`. L'URL externe se configure dans Admin > Paramètres via `SettingsService` (`CleUrlExterne = "UrlExterne"`).

**AppConfig** : table clé/valeur en base pour stocker les paramètres runtime de l'application (ex. URL externe). Gérée via `SettingsService.GetAsync` / `SetAsync`.

## Conventions importantes

**Navigation** (tour d'ergonomie du 23/12/2026) : le menu d'un coach tient en six entrées — Accueil, **Mes équipes** (`/equipes`), Mes matchs, **Résultats** (`/matchs/joues`), Ligues, Règles. « Mes équipes » ouvre directement la fiche quand le coach n'a qu'une équipe (redirection avec `replace`, pour que « retour » ne boucle pas), une courte liste sinon. **Une équipe n'a qu'UN écran, sa fiche `/equipes/{id}`** : l'ancienne page « Ma feuille d'équipe » (`/equipes/ma-feuille`) en était une copie en lecture seule dont le seul apport était l'export PDF ; elle est supprimée, l'export vit dans le bouton « PDF » de la fiche (`ExportPdfDialog`, qui porte les options et le QR code du prochain match), et l'ancienne adresse redirige vers la fiche (favoris). Toute page de détail donne un lien vers son parent : fiche d'équipe → ligue, page de match → ligue et fiches des deux équipes. « Mes matchs » sépare ce qui reste à faire des matchs terminés (repliés). Côté admin : une seule entrée « Administration » ; pas d'entrée de menu qui double un bouton de page (« Créer une ligue » est sur `/ligues`), et le profil ne s'ouvre que par l'icône de la barre du haut.

**Pages InteractiveServer vs SSR** : les pages sous `Components/Account/` sont SSR (`EditForm method="post"` + `[SupplyParameterFromForm]`). `MudTextField` ne génère pas d'attribut `name` → utiliser `InputText` avec CSS custom pour ces pages.

**MudBlazor** : ne pas utiliser `MudTooltip` dans les pages InteractiveServer — casse le circuit Blazor (nécessite `MudPopoverProvider` dans le même arbre interactif). Utiliser l'attribut HTML `title` à la place (ou, pour un usage tactile, un overlay custom au clic — cf. page de création d'équipe).

**Page création d'équipe (`Equipes/Rejoindre.razor`)** : barre de budget **collante** en haut (`.budget-sticky` dans `app.css`, fond en jauge `restant/départ` via les propriétés `_budgetGauge`/`_budgetPct`, `top` calé sur la hauteur de la `MudAppBar`, 64px). Les postes dont un **mot-clé est sous limite** (`TeamType.LimitesMotsCles`) sont regroupés en cadres colorés (un par mot-clé, couleur cyclique) via `RosterDisplayHelpers.GroupePostesParMotCleLimite` ([Helpers/RosterDisplayHelpers.cs](src/BolDeSangManager/Helpers/RosterDisplayHelpers.cs)) ; les autres restent en cartes classiques. Le détail d'une **compétence** s'ouvre en **overlay au clic** (`.skill-overlay-*`) — pas de `title`/hover, pour rester utilisable au doigt. La logique de regroupement est pure et testée ([RosterDisplayHelpersTests.cs](tests/BolDeSangManager.Tests/RosterDisplayHelpersTests.cs)).

**DbSeeder** : s'exécute à chaque démarrage via `DbSeeder.SeedAsync(app.Services)`. Il est idempotent (vérifie `!db.Games.Any()` avant d'insérer). Appelle aussi `db.Database.MigrateAsync()` — les nouvelles migrations sont donc appliquées automatiquement au démarrage.

**DisplayHelpers** : `Helpers/DisplayHelpers.cs` centralise les méthodes `LeagueColor`, `LeagueLabel`, `LeagueFormatLabel`, `EstFormatLibre`, `AvecPlayoffs`, `MatchColor`, `MatchLabel`, `MatchBorderStyle`, ainsi que les constantes `LabelMvp` / `LabelMvpLong`. Importées globalement via `@using static BolDeSangManager.Helpers.DisplayHelpers` dans `Components/_Imports.razor` — appeler directement sans qualificateur dans tous les composants.

⚠️ **Vocabulaire : on dit « JPV » (Joueur le Plus Valeureux), pas « MVP ».** **Plusieurs JPV par match sont permis, y compris dans la même équipe** (demande de l'association) : l'étoile de la feuille bascule UN joueur sans toucher aux autres, chacun reçoit son bonus ; le service n'a jamais imposé de limite, elle n'existait que dans les écrans. Le libellé affiché vient de `DisplayHelpers.LabelMvp` — ne jamais réécrire « MVP » en dur dans une vue. Les identifiants du code (`EstMVP`, `AwardType.MVP`, `BonusMvp`, `XpBonusMvp`) gardent en revanche leur nom : ce sont des noms techniques, persistés en base pour certains. Plus généralement, tout nouveau libellé destiné à être traduit un jour passe par un helper plutôt que par du texte en dur (cf. ticket #7, i18n).

**Mode résurrection** (`League.ModeResurrection`, case du formulaire de ligue à côté de « Saisie libre », figée au lancement de la saison comme tout paramètre de ligue) : l'équipe reste **la même du premier au dernier match** — aucune évolution. Indépendant du format (round robin, libre, open…), d'où un booléen plutôt qu'une valeur de `LeagueFormat`. Concrètement, une feuille de match d'une telle ligue :
- compte toujours pour le **classement** (score, TD, éliminations, victoires, bonus du barème de points) et garde les actions par joueur et le **JPV** (fiche résultat, récompenses) ;
- n'écrit **rien sur l'équipe** : aucun PSP (colonne masquée, `PspGagnes = 0`), aucun gain ni fan (champs masqués, 0 enregistré), blessures **notées pour l'historique sans effet** sur le joueur (pas de `PlayerInjury`, ni RPM, ni BP, ni séquelle, ni mort), et **aucune Haine** (champ masqué, `HaineCible` forcé à null côté service).
- À la confirmation, le match passe **directement à `Termine`** (pas d'après-match, mail « Match confirmé ») ; une correction commissaire le remet à `Termine`, pas en `ValidationCompetences`. Pas de phase de repos avant les playoffs.

⚠️ Pourquoi des ZÉROS enregistrés plutôt qu'un simple « ne pas appliquer » : `ModifierFeuilleAsync` inverse l'ancienne feuille à partir de ce qu'elle porte (PSP, gains, fans, Haines). Une feuille qui ne porte rien n'a rien à inverser, donc une correction ne peut pas abîmer l'équipe. La Haine en est le cas le plus traître : en ligue normale, `TraiterBlessuresAsync` efface `HaineCible` quand le joueur l'avait déjà ; en résurrection ce traitement ne tourne pas, et une `HaineCible` laissée sur la feuille ferait retirer à la correction une Haine que le joueur possédait AVANT.

Se combine avec la **saisie libre** (cas du tournoi : équipe créée librement puis figée) ; le bouton « Modifier » de l'équipe reste disponible pour corriger une erreur, c'est un geste manuel et non une évolution. Colonne additive à `false` par défaut : les ligues existantes ne changent pas. Suit l'export/import de ligue.

**Passer une ligue lancée en résurrection (ou l'en sortir)** : bouton « Résurrection » sur `Ligues/Detail.razor` (commissaires), commande dédiée `LeagueService.DefinirModeResurrectionAsync` — `ModifierLigueAsync` refuse tout dès `EnCours`, même modèle que le brouillard. **Rien de rétroactif** : ce que les équipes ont déjà gagné reste acquis. La règle est mémorisée **sur chaque feuille** au moment de la saisie (`MatchSheet.SansEffetEquipe`), et c'est ce drapeau de FEUILLE — pas celui de la ligue — que lisent la confirmation, la correction, la page d'après-match et l'affichage d'une feuille existante. Sans lui, corriger un match joué AVANT le passage retirerait ses PSP, blessures et Haine sans les remettre, en laissant ses gains : l'équipe serait abîmée. Un match déjà en après-match au moment du passage se termine normalement (les coaches font leur après-match). Le sens inverse (quitter le mode) suit le même mécanisme. Seules la saisie d'une NOUVELLE feuille et la phase de repos lisent le drapeau de la ligue.

**Formats de ligue** (`LeagueFormat`) : `RoundRobin`, `RoundRobinAvecPlayoffs`, `Libre`, `LibreAvecPlayoffs`, `Open`. ⚠️ Ces valeurs sont **persistées en int** : ne jamais réordonner l'enum, toute nouvelle entrée s'ajoute **à la fin** (un test le verrouille). Ne pas comparer les formats à la main dans les composants : utiliser `DisplayHelpers.EstFormatLibre(...)` et `DisplayHelpers.AvecPlayoffs(...)`.

Les formats **Libre** délèguent la composition du calendrier au commissaire : `LancerSaisonAsync` crée bien la division par défaut (nécessaire pour rattacher les matchs) mais **n'appelle pas** `GenererPoolMatchsAsync` — la ligue démarre avec un calendrier vide. Le commissaire compose ensuite les rondes depuis `Components/Pages/Ligues/CalendrierLibre.razor` (`/ligues/{id}/calendrier`), qui s'appuie sur `DefinirRondeAsync` (créer/remplacer une ronde) et `SupprimerRondeAsync`. Règles : une équipe ne joue qu'un match par ronde ; une équipe non citée est **au repos** (autorisé) ; une même paire peut se rejouer dans une autre ronde (aller-retour voulu) ; une ronde dont un match est déjà joué est **verrouillée** côté service *et* côté UI. `NbRondes` n'est pas stocké — il se déduit de `max(Ronde)`, d'où **aucune migration** pour cette fonctionnalité.

⚠️ `GetLigueAsync` charge `l.Equipes` **directement**, en plus de `l.Divisions.Equipes` : en format Libre les équipes n'ont pas encore de division au moment de composer le calendrier, et ne passer que par les divisions les rendait invisibles (bug rencontré et corrigé).

**Échéance de ronde** (`EcheanceRonde`, table dédiée, migration `AjoutEcheanceRonde` purement additive) : date **indicative** à laquelle les matchs d'une ronde devraient être joués — rien n'est bloqué ni clôturé automatiquement. Unicité `(LeagueId, Ronde)`, cascade depuis `League`, supprimée avec sa ronde. Table plutôt qu'une colonne sur `Match` : une ronde n'est pas une entité en base (juste un numéro), et dupliquer la date sur chaque match la rendrait incohérente.

⚠️ **Piège de l'écran de composition** : les rondes ajoutées n'existent en base qu'après clic sur « Enregistrer ». `ChargerRondes()` doit donc **préserver les rondes non enregistrées** (`RondeVm.JamaisEnregistree`), et supprimer une telle ronde se fait **localement**, sans appel serveur ni rechargement — sinon enregistrer ou supprimer UNE ronde efface toutes les autres en attente (bug signalé : « supprimer la dernière ronde supprime tout »). Pour la même raison, `ProposerAppariementsAsync` accepte un paramètre `dejaComposees` : sans lui, deux rondes créées d'affilée proposent les mêmes rencontres puisque rien n'est encore en base.

L'appariement de « Compléter » n'est pas un simple parcours dans l'ordre : il choisit, parmi les équipes libres, celles qui se sont le moins souvent affrontées (puis les moins servies), et inverse domicile/extérieur par rapport à la dernière confrontation.

**Mode brouillard — périmètre exact** (`BrouillardHelpers`) : le secret porte sur **l'appariement**, pas sur les effectifs. Les fiches d'équipe sont **publiques par choix** (cf. #5, fermé comme comportement voulu) ; en mode brouillard on masque donc uniquement (a) le calendrier à venir au-delà du prochain match (`FiltrerVisibles` / `EstVisible`, accès direct à une page de match compris) et (b) la **fiche du prochain adversaire** (`PeutVoirFicheEquipe`, contrôle au chargement de `Equipes/Detail.razor`, pas un masquage visuel). Restent visibles : ses propres équipes, les adversaires déjà affrontés, ceux des rondes ultérieures, et tout pour un commissaire.

**GmailEmailSender** : implémente `IEmailSender<ApplicationUser>` (Scoped). Lit les credentials à chaque envoi depuis `SettingsService` — pas besoin de redémarrer après modification en admin. Si `EmailExpediteur` ou `EmailMotDePasse` manque, log un warning et ignore silencieusement. Nécessite un **Mot de passe d'application** Gmail (16 chars, généré sur myaccount.google.com) — pas le mot de passe du compte. SMTP : `smtp.gmail.com:587 StartTls`. Clés `SettingsService` :
- `SettingsService.CleEmailExpediteur`    → adresse Gmail de l'expéditeur
- `SettingsService.CleEmailNomExpediteur` → nom affiché dans la boîte de réception
- `SettingsService.CleEmailMotDePasse`    → mot de passe d'application Gmail
- `SettingsService.CleUrlExterne`         → URL publique de l'app (QR codes PDF)

Configuration via **Admin → Paramètres → Email**. Un bouton "Tester" envoie un email de test à l'adresse saisie.

**JS helpers** (dans `App.razor` inline script) :
- `blazorDownloadBase64File(filename, mimeType, base64)` — téléchargement navigateur
- `clickElement(id)` — déclenche `.click()` sur un élément (utilisé pour `InputFile` caché)

**Jeton antiforgery périmé** (`Program.cs`, middleware placé **après** `UseAntiforgery`) : un POST au jeton absent ou expiré produisait un 400 en texte brut anglais (« A valid antiforgery token was not provided… ») — page blanche pour le coach. Cas typique : onglet mobile laissé ouvert, purgé par le système, formulaire restauré depuis le cache avec un jeton orphelin. Le middleware redirige désormais vers `/Account/Login?expire=1` (`Login.razor` affiche « Votre session a expiré »).

⚠️ L'ordre est essentiel : `UseAntiforgery` **ne coupe pas** le pipeline, il range son verdict dans `IAntiforgeryValidationFeature` et c'est l'endpoint, plus bas, qui renvoie le 400. Un middleware placé **avant** ne voit donc jamais rien. Le `catch` complémentaire couvre les endpoints Identity (`Logout`, `LinkExternalLogin`) qui lient le formulaire eux-mêmes et lèvent `AntiforgeryValidationException`.

**Clés DataProtection** : `DataProtection__KeysPath` (défini dans le `Dockerfile` sur `/data/DataProtection-Keys`) doit rester **dans le volume persistant**. Hors volume, les clés sont régénérées à chaque redémarrage : tous les utilisateurs sont déconnectés et les formulaires ouverts échouent — même symptôme que ci-dessus, mais généralisé.
