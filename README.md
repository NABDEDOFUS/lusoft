# LuSoft

Outil multicompte pour Dofus Unity : met au premier plan la bonne fenêtre au début du tour,
même quand un compte tourne sur un autre PC streamé via Moonlight / Vibeshine.

LuSoft change uniquement la fenêtre active. Il n'envoie jamais de touches ni de clics au jeu.

Ce dépôt contient le code source et les versions publiées (onglet **Releases**). Le hub et l'agent s'y mettent à jour automatiquement.

## Fichiers

| Fichier | Où | Remarque |
|---|---|---|
| `LuSoft-Hub.exe` | PC principal (celui où tu joues) | nécessite le [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |
| `LuSoft-Agent.exe` | PC distant (streamé par Moonlight) | nécessite le .NET 8 Desktop Runtime |
| `LuSoft-Hub-autonome.exe` / `LuSoft-Agent-autonome.exe` | | sans rien à installer (~69 Mo) |
| `LuSoft-Linux` | PC Linux (KDE Plasma 6 / Wayland) | voir [Version Linux](#version-linux) |

Place les exe dans un dossier modifiable (ex. `C:\LuSoft\`) pour que la mise à jour automatique fonctionne.

## Installation

1. Dans Dofus, active l'**autofocus en début de tour** sur chaque compte.
2. Lance `LuSoft-Agent.exe` sur le PC distant (icône dans la barre système, pas de fenêtre).
   Si les deux PC ne sont pas sur le même réseau local (ex. VPN) : clic droit sur l'icône → **IP du hub...**
3. Lance `LuSoft-Hub.exe` sur le PC principal. Si Windows demande l'accès réseau, autorise les **réseaux privés**.
4. Onglet **PC distants** : l'agent doit apparaître « Connecté ». Clique **Appairer** sur sa carte (ou connecte-toi par Moonlight : la fenêtre s'ouvre seule) et tape le code dans la case qui s'ouvre sur le PC distant.
5. Onglets **Comptes** et **Options** : choisis l'ordre, le chef de groupe, tes raccourcis et le thème.

## Profils

En haut de l'onglet **Comptes**, le bandeau **Profil** gère les profils : le bouton du profil ouvre la liste des profils (clic pour activer, crayon pour renommer, croix pour supprimer), « Nouveau » en crée un.
Le bouton **Persos** déplie la liste des persos déjà vus : coche ceux rattachés au profil. Seuls eux apparaissent dans l'ordre d'initiative, le passage d'un compte à l'autre, la roue et le chef de groupe (aucun coché = tous les persos).
La croix à droite d'un perso hors ligne l'oublie (il revient s'il se reconnecte).
La pastille ♂ / ♀ d'un perso choisit son sexe : sa tête de classe (cartes, roue) suit ce choix.
Le profil actif est partagé avec les onglets Guides (progression), Route (étapes cochées), Metamob (quête et captures cochées) et Boss (succès).

Réseau : UDP 47810 (hub) et 47811 (agent).

## Son

Case **Son sur la fenêtre active seulement** en haut de l'onglet **Options** (cochée par défaut) : seule la fenêtre de jeu devant toi garde le son, les autres clients Dofus sont coupés dans le mélangeur de volume de Windows. Le passage d’une fenêtre à l’autre se fait en fondu.
Quand la fenêtre Moonlight est devant, c'est le son du PC distant qui passe et tes Dofus locaux sont coupés ; quand un Dofus local est devant, Moonlight est coupé. L'agent fait de même entre les Dofus du PC distant.
Si une autre fenêtre passe devant (hub, navigateur, Discord...), le dernier jeu garde le son. Décocher la case ou fermer LuSoft rend le son à tous les jeux. LuSoft n'envoie rien au jeu : c'est Windows qui coupe le son de chaque programme.

## Affichage

Section **Interface** de l'onglet **Options** : taille de la police des pages, taille du texte des guides, relief et ombres, barre toujours au premier plan. La croix quitte LuSoft ; pour le garder ouvert, réduis la fenêtre (il reste dans la barre des tâches).

## Thèmes et barre flottante

Dans **Options → Thème**, choisis l'apparence du hub : **Calm** (clair, par défaut), **Gold** (sombre et doré) ou **Galaxy** (bleu nuit et or).
Le thème s'applique partout : fenêtre, menu radial, infobulles, onglets Guides, Route, Metamob, Outils et Boss.

Avec la barre flottante, un clic sur un pictogramme ouvre le hub collé à côté de la barre ; re-cliquer sur le même pictogramme le referme. Tant que la barre flottante est active, le hub reste au-dessus du jeu : tu peux lire un guide et jouer en même temps.
La fenêtre se redimensionne par ses bords ou par le point en bas à droite.

## Connexion Moonlight et lancement de Dofus

Onglet **PC distants** → carte « Connexion Moonlight » :

- **Se connecter** : ouvre le stream Moonlight vers le PC distant (application choisie).
- **Lancer Dofus** : demande à l'agent de lancer Dofus (Ankama Launcher par défaut ;
  autre programme : clic droit sur l'icône de l'agent → **Programme Dofus...**).

### Démarrer l'agent avec le stream (Vibeshine / Sunshine)

Dans l'interface web de Vibeshine du PC distant → **Applications** → ajoute une application (ex. « LuSoft ») :
- **Command** : vide (affiche le bureau)
- **Detached Commands** : le chemin de `LuSoft-Agent.exe`, entre guillemets
- **Elevated** : décoché

Dans le hub, mets cette application dans le champ **Application**.

**Son** : « Se connecter » demande à Moonlight de ne pas jouer le son sur le PC distant : il sort seulement sur le PC principal. Pour que les haut-parleurs du PC distant restent vraiment muets, il lui faut une sortie audio virtuelle (Steam Streaming Speakers, installée avec Steam, ou VB-CABLE) choisie dans Vibeshine → **Configuration** → **Audio/Video** → **Virtual Sink**.

### Appairage

Le bouton **Appairer** d'une carte de PC distant affiche un code à 6 chiffres, valable 2 minutes. La case pour le taper s'ouvre seule sur le PC distant (sinon : clic droit sur l'icône de l'agent → **Appairer avec le hub...**). À la connexion Moonlight, si le PC n'est pas appairé, tout s'ouvre seul. À faire une seule fois.
Le code ne circule jamais sur le réseau : il sert seulement à prouver que les deux PC le connaissent, puis ils créent ensemble une clé secrète gardée chez eux.
Une fois appairés, chaque message entre le hub et l'agent est signé (un autre appareil du réseau ne peut ni se faire passer pour l'un d'eux, ni rejouer un ancien message), et le copier-coller et les interfaces sont chiffrés.
Le copier-coller et « Copier interfaces » ne marchent qu'entre PC appairés. Les deux PC doivent être à l'heure (heure automatique de Windows).

### Copier les interfaces Dofus

Le bouton **Copier interfaces** d'une carte de PC distant copie les dispositions d'interface Dofus du PC du hub sur ce PC distant.
Dofus doit être fermé sur le PC distant ; l'ancien fichier y est gardé à côté (`preset.json.avant-lusoft-<date>`).

### Copier-coller à travers Moonlight

Moonlight ne transmet pas le presse-papiers : le hub et l'agent le partagent eux-mêmes (texte seulement). Ctrl+C / Ctrl+V marchent alors normalement dans le stream, dans les deux sens : ce que tu copies sur le PC principal se colle sur le PC distant, et inversement.
Les touches ne sont pas interceptées. Le texte marqué privé par un gestionnaire de mots de passe n'est jamais envoyé, et le texte voyage chiffré entre PC appairés. Case **Copier-coller partagé** en haut de l'onglet **Options** pour le couper.
Solution de secours : clic droit sur l'icône de l'agent → **Démarrer avec Windows**.

## Onglet Guides

L'onglet **Guides** du hub (icône livre) affiche les guides en français de la communauté Ganymède :
guides officiels (GP) et certifiés. Télécharge un guide pour le garder sur le PC, puis suis-le étape par étape :
un clic sur une position [x,y] copie « /travel x,y » (ou « /zaap X Y; /travel x y » quand le guide indique un zaap pour y aller), un clic sur une quête ouvre sa page sur Dofus pour les Noobs, les cases cochées et l'étape en cours sont sauvegardées
automatiquement. Dans **Options → Guides**, tu peux choisir des touches pour l'étape précédente,
l'étape suivante et copier la position (/travel), utilisables en jeu.
Chaque profil a sa propre liste « Mes guides » (les guides qu'il a ouverts) et sa propre progression : le profil actif est affiché à droite du bandeau, et se change dans l'onglet **Comptes**. Retirer un guide le sort de la liste de ce profil seulement.

Pour chaque étape, le lecteur affiche la ou les quêtes concernées (à lancer, en cours, à rendre, préparation) : un clic sur leur nom ouvre la page de la quête sur Dofus pour les Noobs.
Les guides terminés sont rangés dans une section repliable « Guides terminés » en bas de « Mes guides ».
Les guides officiels (GP) sont préchargés en arrière-plan à chaque ouverture du hub : ils s'ouvrent tout de suite, même hors ligne, et n'arrivent dans « Mes guides » qu'une fois ouverts.
Nécessite le composant Microsoft Edge WebView2 (présent sur Windows 10/11 à jour).

## Onglet Route

L'onglet **Route** (icône chemin et drapeau, sous Guides) contient une route de progression vers le Dofus Sylvestre, intégrée au hub : 58 étapes à suivre dans l'ordre, sans connexion.
Chaque étape indique sa catégorie, ses consignes, ses quêtes (à cocher une à une, un clic sur le nom ouvre la quête sur Dofus pour les Noobs), ses succès et ses donjons.
Le bouton doré d'une étape ouvre le **guide GP concerné** dans l'onglet Guides, à l'endroit où en est le profil.
En haut : la progression, la prochaine étape (« Aller à l'étape »), la recherche et les filtres par catégorie ou par état. Chaque profil garde ses propres étapes cochées.
Le suivi se fait aussi par les guides : une étape se coche toute seule quand tous ses guides GP sont terminés, et une quête se coche quand son guide a dépassé l'étape où elle se termine (ex. « Il faut battre le lait quand il est chaud » validée à l'étape 24 de GP28). Ces coches ne se décochent pas automatiquement ; elles se recalculent à l'ouverture de l'onglet Route et à chaque changement de profil. Les titres de quête sont comparés sans point final ni différence d'apostrophe (la route écrit « Ça sent le gaz. », le guide « Ça sent le gaz »).
La taille du texte des guides (Options) s'applique aussi à la Route.

## Onglet Metamob

L'onglet **Metamob** (icône cible, sous Route) affiche une seule liste, sans compte, rangée comme Bworkshop : les donjons Tour du Monde par palier, avec leurs captures et les pierres d'âme nécessaires.
Les archimonstres de la **quête Ocre** qui ne sont pas dans ces paliers sont ajoutés en bas, par étape. Un boss présent dans les deux est coché une seule fois.
Chaque profil garde sa propre progression. Les données sont téléchargées une fois, puis l'onglet marche sans internet.

**Synchronisation avec metamob.fr (optionnelle, désactivée par défaut)** : avec ta clé API (metamob.fr → Paramètres → Clé API), LuSoft garde tes cases cochées identiques à celles de ta quête Metamob, dans les deux sens. Cocher ou décocher d'un côté se répercute de l'autre (décocher remet la quantité à 0 sur Metamob, même si elle était plus haute). Elle se lance à l'ouverture de l'onglet et peu après une case cochée. Réglages : **Options → Metamob** (version Linux ; pas encore d'interface côté Windows). La clé est gardée dans un fichier à part de ton dossier de données, jamais affichée ni écrite dans les journaux.

## Onglet Outils

L'onglet **Outils** (icône marteau, sous Metamob) contient deux outils :
**XP de métier** (XP qui manque jusqu'au niveau visé et nombre de crafts de chaque recette pour y arriver) et **liste de crafts** (objets à fabriquer avec leur quantité, total des ingrédients à réunir).
Les données des métiers sont téléchargées une fois, puis l'onglet marche sans internet. Ce qui est saisi est gardé.

**Stuff** (même onglet) : liste de stuffs et fenêtre de création, personnage de la classe en pied, équipement, les caractéristiques totales, le capital utilisé et les sorts de la classe, une recherche dans tous les objets du jeu par nom, niveau, stat et catégorie, les statistiques de base du personnage. Les stuffs sont gardés sur le PC. Un stuff s'importe depuis une page DofusBook ouverte dans LuSoft, ou depuis son texte copié. Les données et les images des outils se téléchargent au lancement (environ 250 Mo la première fois).

**Chasse** (même onglet) : entre ta position, choisis la direction, puis l'indice dans la liste : tu vois sa position et sa distance, et la commande d'auto-pilote (/travel X Y) est copiée. La liste des indices est intégrée et marche hors ligne ; ceux marqués « probable » sont incertains, et un bouton lance la recherche en ligne si un indice manque.
## Onglet Boss

L'onglet **Boss** (icône crâne) liste les boss du jeu avec recherche et tri. Les versions « Expédition » sont derrière le bouton **Expéditions**. Chaque fiche affiche le boss à son grade le plus haut :
PV, PA, PM, tacle, fuite et résistances en tête de fiche avec les pictogrammes du jeu (la plus faible est soulignée), les sorts du boss avec leurs effets principaux,
et une zone de notes personnelles. La partie **Avec tes stats** estime tes chances de retirer PA/PM et les pertes
au tacle à partir de tes propres stats. Les données viennent de DofusDB et sont gardées sur le PC (liste 3 jours, fiches 14 jours).

La section **Astuces** dit si le boss a une invulnérabilité et comment le délocker, ses attaques dangereuses (one-shot),
les points bon à savoir et le mode expédition, complétés par les données du jeu quand elles apportent quelque chose.
Survoler un sort affiche sa définition complète. **Succès** liste les succès du donjon avec une case à cocher (enregistrée par profil) et un bouton « Tout cocher » ; dans la liste des boss, le petit bouton ✓ à côté du trophée coche (ou décoche) tous les succès d'un boss d'un coup, puis les invocations et les particularités du boss.
Le **Butin** liste les objets avec leur taux selon ta prospection (multiplicateur du jeu : 0,74 + 1,755 / (1 + e^((250 − PP) / 85)), ×1 à 100 PP, ×2,5 au maximum), et un clic sur un objet ouvre le calcul prospection
(combats pour 50 % / 90 %, prospection pour 100 %). Chaque section se replie d'un clic sur son titre.

## Hors ligne

Tout ce qui a déjà été chargé reste consultable sans internet : listes de guides, guides téléchargés et leurs images, route, fiches de boss (sorts, butin, infos, astuces) et images.
À chaque ouverture avec internet, le hub précharge en arrière-plan les guides GP, toutes les fiches de boss et leurs images.

## Mises à jour

Le hub et l'agent vérifient ce dépôt **à chaque lancement**. S'il y a une nouvelle version, une fenêtre
avec une barre de progression la télécharge, puis le logiciel redémarre tout seul.
En haut à droite, le hub affiche sa version et celle de l'agent, l'une sous l'autre
(« HUB v1.0.29 · à jour » / « AGENT v1.0.29 · à jour »). Le bouton ⟳ juste à côté relance la recherche
sur le hub et sur l'agent connecté. Côté agent : clic droit sur son icône → **Rechercher les mises à jour**.

## Version Linux

Une version native pour **Linux (KDE Plasma 6 / Wayland)** existe dans `src/Linux` : même hub, mêmes pages (Guides, Route, Metamob, Outils, Boss), interface GTK4 + WebKitGTK. Elle ne touche jamais au jeu non plus : elle ne fait que changer la fenêtre active.

- **Installation** : fichier `LuSoft-Linux` de la release (binaire autonome, `chmod +x`), lanceur et icône : voir [`src/Linux/INSTALL.md`](src/Linux/INSTALL.md). Prérequis : GTK 4, WebKitGTK 6, `wl-clipboard`.
- **Mises à jour** : au lancement et dans **Options → Mises à jour** ; le binaire est vérifié (SHA-256) avant d'être remplacé. Elle suit les releases de ce dépôt (l'asset `LuSoft-Linux` est ajouté par le workflow `linux-asset`).
- **Raccourcis** : raccourcis globaux KDE, composant « LuSoft » (Configuration du système → Raccourcis) ; Meta+F1 précédent, F2 suivant, F3 chef, F4 roue, F5 barre.
- **Fenêtres Dofus** : repérées par KWin, comptes rangés dans l'ordre d'ouverture des fenêtres (flèches ◀ ▶ pour le changer).
- **Interface** : onglets de guides ouverts façon Ganymède, notes d'étape, mise en page compacte en petite fenêtre et agrandissement automatique sur grand écran, tailles de police réglables, thème qui peut suivre KDE, onglets détachables dans leur fenêtre.
- Données dans `~/.local/share/lusoft/`. Détails techniques et compilation : [`src/Linux/README.md`](src/Linux/README.md).

## Pour développer

### Structure

| Dossier | Contenu |
|---|---|
| `src/Hub` | Le hub Windows (WinForms + WebView2). `MainForm.cs` : fenêtre et onglets. Chaque onglet a sa page `*.html` et son code C# (`*Panel.cs`, `*Store.cs`) dans son dossier (Guides, Route, Boss, Metamob, Tools). |
| `src/Agent` | L'agent du PC distant (icône de barre système). |
| `src/Shared` | Code partagé par le hub et l'agent : protocole, sécurité (`Secure`), mise à jour, audio, fenêtres Dofus. |
| `src/Linux` | La version Linux (GTK4 + WebKitGTK). Elle compile `GuidesPanel.cs` et `GuideStore.cs` de `src/Hub` et embarque les pages des autres onglets. Voir [`src/Linux/README.md`](src/Linux/README.md). |
| `TurnProbe` | Projet à part (voir son dossier). |

### Compiler le hub (Windows)

```powershell
dotnet build src/Hub/Hub.csproj -c Release
```

L'exe sort dans `src\Hub\bin\Release\net8.0-windows\LuSoft-Hub.exe`. Les pages `*.html` et les `*.json` sont embarquées dans l'exe : après une modification de page, il faut recompiler. Arrête d'abord le hub qui tourne, sinon Windows verrouille l'exe et la compilation échoue.

### Pages embarquées

Les pages (`guides.html`, `route.html`, `boss.html`, `metamob.html`, `tools.html`) sont des fichiers HTML/JS chargés dans WebView2 et communiquent avec le C# par messages JSON (`ev.data.t` côté page, `OnMessage` côté panel).

Attention : `src/Linux/web/guides-tabs.js` appelle des fonctions de `guides.html` (`openGuide`, `showList`, `goStep`, `webRow`, `mineRow`, `doneRow`, `state`, `send`). Si tu les renommes, la version Linux perd ses onglets de guides sans erreur de compilation.

### Progression de la route

`RoutePanel.SyncFromGuides` (`src/Hub/Route/RoutePanel.cs`) coche les étapes et quêtes de la route à partir de la progression des guides du profil actif. Le fichier de progression de la route est `route\<profil>.json` ; la progression des guides est dans `guides\profils\<profil>.json`.

### Données sur le PC

Tout est dans `%APPDATA%\DofusTurnFocus\` : `hub.json` (réglages, profil actif), `hub.log` (journal), `guides\` (cache, guides officiels, profils), `route\`, `boss\`, `metamob\`, `outils\`, `images\`, `webview\` (données du navigateur intégré).

## Crédits

Icône d'après « Egg » d'[Icons8](https://icons8.com), recolorée. Têtes de classe : Dofus Unity © Ankama.

Guides écrits par la communauté Ganymède ([ganymede-app.com](https://ganymede-app.com)). LuSoft n'est pas affilié à l'équipe Ganymède.

Données des onglets Boss et Outils : [DofusDB](https://dofusdb.fr). Quête Ocre : [Metamob](https://www.metamob.fr). Checklist Tour du Monde et captures : [Bworkshop](https://bworkshop.app). Liste de crafts inspirée de la Craftroom de [DofusRoom](https://www.dofusroom.com). LuSoft n'est affilié ni à DofusDB, ni à Metamob, ni à Bworkshop, ni à DofusRoom.

LuSoft n'est affilié ni à DofusDB, ni à l'équipe Ganymède, ni à Ankama.

