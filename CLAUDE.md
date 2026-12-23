# CLAUDE.md

Guide d'entrée pour un agent qui travaille sur ce dépôt. **Ce fichier reste court et change rarement** : le détail du domaine vit dans `docs/domaine/`, un fichier par sujet, à lire selon la tâche (table plus bas).

## Commands

```bash
# Build
dotnet build src/BolDeSangManager/BolDeSangManager.csproj

# Run (dev, port 5129)
cd src/BolDeSangManager && dotnet run

# EF Core migrations (dossier : src/BolDeSangManager/Data/Migrations/)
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
│   ├── Shared/             # Composants partagés (CarteMatch, CarteResultat, ChoixAmeliorations…)
│   └── Pages/
│       ├── Admin/                  # Index (Utilisateurs, Paramètres, Email), Donnees (CRUD + Réserve)
│       ├── Ligues/                 # Index, Creer (= création ET édition), Detail, CalendrierLibre, PhaseRepos
│       ├── Equipes/                # Index (« Mes équipes »), Rejoindre, Detail (la fiche, export PDF compris)
│       ├── Matchs/                 # Index, Joues, Feuille, Detail, ApresMatch
│       ├── Regles.razor            # /regles — consultation d'une version de règles
│       └── Profil/Index.razor      # /profil — pseudo, e-mail, mot de passe, RGPD, suppression
└── wwwroot/app.css     # Styles maison (pages Account en SSR, tables compactes, calendrier…)
```

## Règles non négociables

1. **La base ne casse jamais.** Migrations **purement additives** (nouvelles tables / colonnes ; ni `DropColumn`, ni `AlterColumn`, ni `DropTable` sur une table vivante). `DbSeeder` joue `MigrateAsync()` à chaque démarrage. Relire le `Up()` après chaque `migrations add`. Seul David peut lever cette règle.
2. **L'association maintient ses règles sans développeur.** Versions, races, postes, compétences, barèmes : tout s'édite dans l'Admin. Toute nouvelle entité rattachée à une `RulesVersion` suit le **clonage**, la **suppression** et l'**export/import** de version.
3. **Ne jamais réordonner ni renommer un enum persisté** (`LeagueFormat`, `MatchStatus`, `InjuryType`…) : ajouter à la fin.
4. **Toute page exige une connexion** (`@attribute [Authorize]`), sauf la liste explicite de `PagesAuthorizeTests`. Tout service qui écrit vérifie lui-même les droits de l'appelant.
5. **Le serveur recalcule, il n'enregistre pas ce que le navigateur envoie** (trésorerie, coûts, droits).
6. **Vocabulaire** : « JPV », jamais « MVP » à l'écran (`DisplayHelpers.LabelMvp`) ; « PSP », pas « XP ».
7. **Interface** : pas de `MudTooltip` en page interactive (attribut `title`) ; pages `/Account/*` en SSR (`InputText`, pas de composant MudBlazor interactif, pas de classes Bootstrap) ; textes courts, peu de gestes, téléphone d'abord.

## Avant de toucher à… lire

| Sujet | Fichier |
|---|---|
| Ligue : paramètres et verrous, formats, calendrier libre, barème de points, couleur, brouillard, résurrection | `docs/domaine/ligues.md` |
| Match : cycle de vie, feuille (saisie et correction), après-match, PSP, blessures, renvoi, résultats | `docs/domaine/matchs.md` |
| Équipe : création, saisie libre, star players, coups de pouce, import d'équipe | `docs/domaine/equipes.md` |
| Données de jeu : versions de règles, Réserve, catégories et accès de compétence, règles spéciales, seeder, exports | `docs/domaine/regles-et-donnees.md` |
| Comptes : sécurité, suppression, RGPD, profil, mails, antiforgery, clés DataProtection | `docs/domaine/comptes-et-securite.md` |
| Interface : navigation, conventions MudBlazor, tables compactes, helpers d'affichage, PDF et QR code | `docs/domaine/interface.md` |

## Tenir la doc à jour

Un nouveau concept de domaine, une décision produit ou un piège découvert s'écrit **dans le fichier `docs/domaine/` du sujet**, dans le même commit que le code. Ce fichier-ci ne change que si une commande, l'architecture, une règle non négociable ou la table ci-dessus change.
