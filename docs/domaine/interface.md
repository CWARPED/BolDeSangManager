# Interface

> Navigation, conventions MudBlazor et SSR, tables compactes, helpers d'affichage, PDF et QR code, helpers JS.
> Sommaire des sujets : `CLAUDE.md` à la racine. Un nouveau concept ou piège de ce sujet s'ajoute ICI, dans le commit du code.

**Navigation** (tour d'ergonomie du 23/12/2026) : le menu d'un coach tient en six entrées — Accueil, **Mes équipes** (`/equipes`), Mes matchs, **Résultats** (`/matchs/joues`), Ligues, Règles. « Mes équipes » ouvre directement la fiche quand le coach n'a qu'une équipe (redirection avec `replace`, pour que « retour » ne boucle pas), une courte liste sinon. **Une équipe n'a qu'UN écran, sa fiche `/equipes/{id}`** : l'ancienne page « Ma feuille d'équipe » (`/equipes/ma-feuille`) en était une copie en lecture seule dont le seul apport était l'export PDF ; elle est supprimée, l'export vit dans le bouton « PDF » de la fiche (`ExportPdfDialog`, qui porte les options et le QR code du prochain match), et l'ancienne adresse redirige vers la fiche (favoris). Toute page de détail donne un lien vers son parent : fiche d'équipe → ligue, page de match → ligue et fiches des deux équipes. « Mes matchs » sépare ce qui reste à faire des matchs terminés (repliés). Côté admin : une seule entrée « Administration » ; pas d'entrée de menu qui double un bouton de page (« Créer une ligue » est sur `/ligues`). « Mon profil » reste au menu ET en icône (demande explicite). La barre du haut affiche le **pseudo**, pas l'e-mail : `MainLayout` le lit dans un **scope à part** (`IServiceScopeFactory`), car le layout et la page se rendent en même temps et deux lectures simultanées sur le `DbContext` de la requête lèvent une exception.

**Tables compactes sur téléphone** (classe `table-compacte` dans `app.css`, sous 600px seulement) : par défaut `MudTable` empile une ligne par colonne — un joueur prenait une douzaine de lignes, une équipe de 13 joueurs huit écrans. Avec `Class="table-compacte"` sur la table et une classe par cellule (`c-num`, `c-nom`, `c-action`, `c-titre`, `c-sous`, `c-s5` / `c-s6` / `c-s3` pour 5, 6 ou 3 chiffres côte à côte, `c-pts`, `c-ligne`, `c-vide`), chaque ligne devient une petite carte ; le libellé court affiché au-dessus d'un chiffre est le `DataLabel` de la cellule. Utilisé par l'effectif de la fiche d'équipe (actifs, stars, absents) et le classement d'une ligue ; toute nouvelle table à plus de 5 colonnes devrait le reprendre plutôt que laisser l'empilement par défaut.

**Pages InteractiveServer vs SSR** : les pages sous `Components/Account/` sont SSR (`EditForm method="post"` + `[SupplyParameterFromForm]`). `MudTextField` ne génère pas d'attribut `name` → utiliser `InputText` avec CSS custom pour ces pages.

**MudBlazor** : ne pas utiliser `MudTooltip` dans les pages InteractiveServer — casse le circuit Blazor (nécessite `MudPopoverProvider` dans le même arbre interactif). Utiliser l'attribut HTML `title` à la place (ou, pour un usage tactile, un overlay custom au clic — cf. page de création d'équipe).

⚠️ **Les pages Identity sont en SSR** : aucun composant MudBlazor *interactif* (`MudTextField`, `MudSelect`, `MudCheckBox`…) n'y fonctionne. Utiliser `InputText` + les classes `.account-*` de `app.css`, comme sur `Login.razor`. Les `MudButton` / `MudAlert` non interactifs passent, eux, sans problème. Ne jamais s'appuyer sur des classes **Bootstrap** (`row`, `col-*`, `btn`, `alert`, `form-floating`) : elles n'existent pas dans ce projet et le HTML tombe sans aucun style.

**DisplayHelpers** : `Helpers/DisplayHelpers.cs` centralise les méthodes `LeagueColor`, `LeagueLabel`, `LeagueFormatLabel`, `EstFormatLibre`, `AvecPlayoffs`, `MatchColor`, `MatchLabel`, `MatchBorderStyle`, ainsi que les constantes `LabelMvp` / `LabelMvpLong`. Importées globalement via `@using static BolDeSangManager.Helpers.DisplayHelpers` dans `Components/_Imports.razor` — appeler directement sans qualificateur dans tous les composants.

**QR code dans le PDF** : `PdfService.GenererFeuilleEquipe` accepte `matchProchain` et `urlExterne`. Si les deux sont fournis, un bloc QR code est inséré dans la feuille d'équipe, pointant vers `{urlExterne}/matchs/{matchId}/feuille`. L'URL externe se configure dans Admin > Paramètres via `SettingsService` (`CleUrlExterne = "UrlExterne"`).

**AppConfig** : table clé/valeur en base pour stocker les paramètres runtime de l'application (ex. URL externe). Gérée via `SettingsService.GetAsync` / `SetAsync`.

**JS helpers** (dans `App.razor` inline script) :
- `blazorDownloadBase64File(filename, mimeType, base64)` — téléchargement navigateur
- `clickElement(id)` — déclenche `.click()` sur un élément (utilisé pour `InputFile` caché)
