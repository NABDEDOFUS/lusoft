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
- **Raccourcis** : ce sont des raccourcis globaux KDE (Wayland ne laisse pas une appli lire le clavier). LuSoft enregistre un composant « LuSoft » dans *Configuration du système → Raccourcis* : compte précédent / suivant (Meta+F1 / F2), chef (F3), roue (F4), barre (F5). Les boutons de souris ne sont pas acceptés par KDE : lie-les à une touche avec input-remapper ou Piper.
- **Barre flottante et roue** : fenêtres à part, gardées au-dessus par un script KWin.
- **Fenêtres détachées** : double-clic (ou clic droit) sur un onglet de la barre latérale. Fermer la fenêtre remet l'onglet dans le hub.
- **Barre latérale** réduite ou agrandie en cliquant sur le logo.
- **Guides** : onglets de guides ouverts (réorganisables, icônes de l'arbre Ganymède), notes d'étape, barre de progression cliquable, import des guides, de la progression et des notes de Ganymède s'il est installé (lecture seule).
- **Options** : thème (dont « Suivre le thème de KDE »), tailles de police en px, relief (Aucun / Breeze / Complet), boutons Précédente / Suivante, barre flottante.
- **Pas encore** : Moonlight / agent distant (fondations dans `Remote.cs`), son par fenêtre.

## Principe : ne rien dupliquer
- `Linux.csproj` **lie** les fichiers de `src/Hub` et `src/Shared` qui ne dépendent pas de Windows ; rien n'est copié.
- Les seuls changements dans le code existant : deux blocs `#if LINUX` (`Hub/Boss/BossStore.cs` : rognage d'image avec SkiaSharp ; `Shared/Protocol.cs` : dossier de données). Le build Windows est inchangé.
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
- **Une fonction JS de `guides.html` utilisée par `web/guides-tabs.js`** (`openGuide`, `showList`, `goStep`, `webRow`, `mineRow`, `doneRow`, `state`, `send`) est renommée : le build passe mais les onglets de guides sont dégradés. À vérifier à la main.
- `--selftest` couvre les parties sans interface (titres, mises à jour, import).

## Versions et releases
`Linux.csproj` porte la même version que `Hub.csproj`. Le workflow `.github/workflows/linux-asset.yml` ajoute `LuSoft-Linux` à chaque release publiée (jamais sur une pull request) ; on peut le lancer à la main pour une release existante.
