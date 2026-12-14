# LuSoft Linux

Version native Linux du hub (KDE Plasma 6 / Wayland) : interface GTK4 + WebKitGTK qui **réutilise les pages HTML et les classes C# du hub Windows** (guides, boss, route, Metamob, outils). Seule la couche Windows (WinForms, Win32, hooks) est remplacée ici.

## Principe : ne rien dupliquer
- `Linux.csproj` **lie** les fichiers de `src/Hub` et `src/Shared` qui ne dépendent pas de Windows ; rien n'est copié.
- Les seuls changements dans le code existant : deux blocs `#if LINUX` (`Hub/Boss/BossStore.cs` : rognage d'image avec SkiaSharp ; `Shared/Protocol.cs` : dossier de données `~/.local/share/lusoft`). Le build Windows est inchangé.
- Les ajouts Linux sur les pages du hub (onglets de guides, notes, icônes…) sont des scripts injectés au chargement (`web/guides-tabs.js`) : les pages Windows ne sont pas modifiées.

Installation : voir [INSTALL.md](INSTALL.md).

## Compiler
```
dotnet publish src/Linux -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o out
out/LuSoft-Linux --selftest
```
Dépendances système : GTK 4, WebKitGTK 6 (déjà présents sur Bazzite/Fedora KDE récents).

## Ce qui change quand on modifie le hub Windows
- **Une page HTML ou une classe de `src/Hub` modifiée** : rien à faire, la version Linux la reprend telle quelle.
- **Une API que `src/Linux` utilise est renommée** (`WebTabPanel`, `GuideStore`, `HubConfig`, `Updater`…) : le build Linux échoue, ce qui prévient. Garder ces signatures stables évite d'y toucher.
- **Une fonction JS de `guides.html` utilisée par `web/guides-tabs.js`** (`openGuide`, `showList`, `goStep`, `webRow`, `mineRow`, `doneRow`, `state`) est renommée : le build passe mais les onglets de guides sont dégradés (à vérifier à la main).
- `--selftest` vérifie les parties sans interface (titres, mises à jour, import).

## Versions
`Linux.csproj` porte la même version que `Hub.csproj`. Le workflow `linux-asset` (release publiée) ajoute `LuSoft-Linux` à la release ; l'auto-mise à jour Linux la télécharge (somme SHA-256 vérifiée).

## Limites connues
Moonlight / agent distant : fondations seulement (`Remote.cs`). Le son par fenêtre n'est pas géré ici. Les raccourcis sont des raccourcis globaux KDE (composant « LuSoft »).
