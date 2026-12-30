# LuSoft Linux

Version native Linux du hub (KDE Plasma 6 / Wayland) : interface GTK4 + WebKitGTK qui **réutilise les pages HTML et les classes C# du hub Windows** (guides, boss, route, Metamob, outils). Seule la couche Windows (WinForms, Win32, hooks) est remplacée ici.

LuSoft ne touche jamais au jeu : il ne fait que changer la fenêtre active (KWin). Il n'envoie ni touche ni clic à Dofus.

## Installer
1. Télécharge `LuSoft-Linux` depuis la dernière release, puis `chmod +x LuSoft-Linux` et lance-le.
2. Dépendances système : GTK 4 et WebKitGTK 6 (présents sur Fedora KDE / Bazzite récents). Les commandes `gdbus`, `dbus-monitor`, `wl-copy` (presse-papiers) et `xdg-open` doivent exister.
3. Pour avoir une entrée dans le menu et l'icône dans la barre des tâches, crée `~/.local/share/applications/org.lusoft.Hub.desktop` (`Exec=` vers le binaire, `StartupWMClass=org.lusoft.Hub`).
4. Mise à jour : automatique depuis les releases de ce dépôt (vérification SHA-256), bouton dans **Options → Mises à jour**.

Données : `~/.local/share/lusoft/` (guides, profils, notes, préférences). Rien n'est écrit ailleurs.

## Différences avec la version Windows
- **Comptes** : Dofus s'appelle « Dofus » sur toutes les fenêtres sous Linux. Les comptes sont donc identifiés par leur processus ; le nom et la classe se règlent à la main (crayon sur la carte), et le sexe dans la même fenêtre.
- **Raccourcis** : ce sont des raccourcis globaux KDE (Wayland ne laisse pas une appli lire le clavier). LuSoft enregistre un composant « LuSoft » dans *Configuration du système → Raccourcis* : compte précédent / suivant (Meta+F1 / F2), chef (F3), roue (F4), barre (F5). Trois autres, sans touche au départ, servent aux guides (étape précédente / suivante, copier la position) ; ils ne prennent leur touche que quand les Guides sont affichés, sinon elle reste au jeu. KDE n'accepte pas les boutons de souris : **Options → Boutons de souris** les écoute directement (voir [INSTALL.md](INSTALL.md)).
- **Barre flottante et roue** : fenêtres à part, gardées au-dessus par un script KWin. Option « Cacher la barre » : une fine ligne reste, le survol la fait revenir. Les fenêtres collées à elle se décalent alors jusqu’au bord (« Les fenêtres suivent la barre »). Au lancement, seule la barre s’affiche : ses boutons, ou relancer LuSoft, ouvrent la fenêtre principale.
- **Fenêtres détachées** : double-clic (ou clic droit) sur un onglet de la barre latérale. Fermer la fenêtre remet l'onglet dans le hub.
- **Barre latérale** réduite ou agrandie en cliquant sur le logo.
- **Guides** : onglets de guides ouverts (réorganisables, icônes de l'arbre Ganymède), notes d'étape, barre de progression cliquable, import des guides, de la progression et des notes de Ganymède s'il est installé (lecture seule).
- **Options** : thème (dont « Suivre le thème de KDE »), tailles de police en px, relief (Aucun / Breeze / Complet), boutons Précédente / Suivante, barre flottante.
- **Avis de recherche** : un onglet à part (sous Windows, un sous-onglet de Metamob). **Stuff** reste dans Outils.
- **PC distants (Moonlight)** : dans **Options**. Même protocole que le hub Windows (`Remote.cs`) : appairage par code, focus auto au début du tour, copier-coller, interfaces Dofus. L'autre PC doit être sous Windows avec LuSoft-Agent : il n'y a pas d'agent Linux.
- **Son par fenêtre** (`SoundFocus.cs`, via `pactl`) : dans **Options**, décoché au départ, sans fondu.

## Principe : ne rien dupliquer
- `Linux.csproj` **lie** les fichiers de `src/Hub` et `src/Shared` qui ne dépendent pas de Windows ; rien n'est copié.
- Les seuls changements dans le code existant : quelques blocs `#if LINUX` / `#if !LINUX` (`Hub/Boss/BossStore.cs`, `Hub/Route/RoutePanel.cs`, `Hub/Tools/ToolsPanel.cs`, `Shared/Protocol.cs`). Le build Windows est inchangé.
- Les ajouts Linux sur les pages du hub (onglets de guides, notes, icônes…) sont des scripts injectés au chargement (`web/guides-tabs.js`) : les pages Windows ne sont pas modifiées.

Installation : voir [INSTALL.md](INSTALL.md).

## Compiler
```
dotnet publish src/Linux -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o out
out/LuSoft-Linux --selftest
```

## Quand on modifie le hub Windows
- **Une page HTML ou une classe de `src/Hub`** : rien à faire, la version Linux la reprend telle quelle.
- **Une API que `src/Linux` utilise est renommée** (`WebTabPanel`, `GuideStore`, `HubConfig`, `Updater`…) : le build Linux échoue, ce qui prévient.
- **Une fonction JS de `guides.html` utilisée par `web/guides-tabs.js`** (`openGuide`, `showList`, `goStep`, `drawTabs`, `webRow`, `mineRow`, `doneRow`, `toast`, `state`, `send`) est renommée : le build passe mais les onglets de guides sont dégradés. À vérifier à la main : lancer avec `LUSOFT_DEBUG=1`, ouvrir un guide et changer d'étape, aucune ligne `CONSOLE JS ERROR` ne doit sortir.
- **`Hub/HubCore.cs`** (réseau, appairage) : `Remote.cs` en reprend les règles sans pouvoir le lier (WinForms). Un changement du protocole est à y reporter.
- `--selftest` couvre les parties sans interface (titres, mises à jour, import, appairage, son).

## Versions et releases
`Linux.csproj` porte la même version que `Hub.csproj`. Le workflow `.github/workflows/linux-asset.yml` ajoute `LuSoft-Linux` à chaque release publiée (jamais sur une pull request) ; on peut le lancer à la main pour une release existante.
