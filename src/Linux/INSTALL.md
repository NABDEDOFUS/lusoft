# Installer LuSoft sur Linux

Pour **KDE Plasma 6 sous Wayland** (testé sur Bazzite). Le binaire est autonome : pas besoin de .NET pour l'utiliser.

## Prérequis
- GTK 4 et WebKitGTK 6 (déjà là sur Bazzite et Fedora KDE récents ; Debian/Ubuntu : `libgtk-4-1`, `libwebkitgtk-6.0-4`).
- `wl-clipboard` (`wl-copy`, `wl-paste`) : copier la position `/travel` d'un guide, copier-coller avec un PC distant.
- `pactl` : seulement pour l'option « Son seulement sur la fenêtre de jeu ».
- `dbus-monitor` et `gdbus` (paquets D-Bus, normalement présents) : raccourcis globaux KDE.

## 1. Récupérer le binaire
**Depuis une release** (dès qu'elle contient `LuSoft-Linux`, ajouté automatiquement par le workflow `linux-asset`) :
```
mkdir -p ~/.local/share/lusoft/bin
curl -L -o ~/.local/share/lusoft/bin/LuSoft-Linux \
  https://github.com/NABDEDOFUS/lusoft/releases/latest/download/LuSoft-Linux
chmod +x ~/.local/share/lusoft/bin/LuSoft-Linux
```
**Ou en le compilant** (SDK .NET 8 nécessaire) :
```
git clone https://github.com/NABDEDOFUS/lusoft.git && cd lusoft
dotnet publish src/Linux -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o out
out/LuSoft-Linux --selftest        # doit afficher « selftest OK »
mkdir -p ~/.local/share/lusoft/bin && cp out/LuSoft-Linux ~/.local/share/lusoft/bin/
```

## 2. Lanceur et icône (menu des applications, barre des tâches)
```
mkdir -p ~/.local/share/applications ~/.local/share/icons/hicolor/256x256/apps
cp src/Linux/web/lusoft.png ~/.local/share/icons/hicolor/256x256/apps/lusoft.png
cat > ~/.local/share/applications/org.lusoft.Hub.desktop <<DESKTOP
[Desktop Entry]
Type=Application
Name=LuSoft
GenericName=Multicompte Dofus
Exec=$HOME/.local/share/lusoft/bin/LuSoft-Linux
Icon=$HOME/.local/share/icons/hicolor/256x256/apps/lusoft.png
Terminal=false
Categories=Game;
StartupWMClass=org.lusoft.Hub
DESKTOP
```
Lance ensuite « LuSoft » depuis le menu (ou `gtk-launch org.lusoft.Hub`).

## 3. Raccourcis
Au premier lancement, LuSoft déclare le composant « LuSoft » à KDE : **Configuration du système → Raccourcis → LuSoft** (précédent Meta+F1, suivant Meta+F2, chef Meta+F3, roue Meta+F4, barre Meta+F5). Ceux des guides (étape précédente / suivante, copier la position) y sont aussi, sans touche : choisis-les. Les boutons de souris ne sont pas acceptés par KDE : passe par input-remapper ou Piper si tu veux.

### Boutons de souris
KDE n'accepte pas les boutons de souris dans ses raccourcis. Deux solutions :
- **Intégré** : **Options → Boutons de souris**, active l'écoute puis clique sur une action et appuie sur le bouton voulu. LuSoft lit alors `/dev/input` (lecture seule, seulement les presses des boutons latéraux ; ni clavier ni mouvements). Il faut être dans le groupe `input` : `sudo usermod -aG input $USER`, puis se reconnecter (sur Bazzite/Fedora Atomic, la commande marche aussi).
- **Sans accès à `/dev/input`** : input-remapper ou Piper associent un bouton à une touche libre (par exemple F13 à F18) ; assigne ensuite cette touche à l'action dans **Configuration du système → Raccourcis → LuSoft**.

Le bouton reste actif dans les autres applications (le « retour » d'un navigateur par exemple).

## 4. Jouer un PC distant (facultatif)
L'autre PC tourne sous Windows avec `LuSoft-Agent.exe` ; ici il faut Moonlight (`flatpak install flathub com.moonlight_stream.Moonlight`).
1. Ouvre le port du hub dans le pare-feu de ce PC (Fedora, Bazzite) : `sudo firewall-cmd --permanent --add-port=47810/udp && sudo firewall-cmd --reload`
2. **Options → PC distants** : nom ou IP du PC, puis « Se connecter ». L'agent apparaît en dessous en quelques secondes.
3. « Appairer » affiche un code de 6 chiffres, à taper sur l'autre PC (une seule fois).

## Mises à jour
Dans le hub : **Options → Mises à jour** (vérification au lancement et bouton). Le binaire est remplacé après vérification de sa somme SHA-256, puis relancé.

## Données et désinstallation
Tout est dans `~/.local/share/lusoft/` (config, guides, cache, clé Metamob si tu l'actives). Désinstaller : supprimer ce dossier, le `.desktop` et l'icône ci-dessus.

LuSoft ne touche jamais au jeu : il ne fait que changer la fenêtre active.
