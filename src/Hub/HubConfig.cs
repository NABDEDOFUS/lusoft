using System.Text.Json;

namespace DofusTurnFocus.Hub;

public class Bind
{
    public int Vk { get; set; }
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }

    public bool IsEmpty => Vk == 0;
    public bool IsMouse => Vk is 0x04 or 0x05 or 0x06;

    public bool Matches(int vk, bool ctrl, bool alt, bool shift) =>
        !IsEmpty && Vk == vk && Ctrl == ctrl && Alt == alt && Shift == shift;

    public override string ToString()
    {
        if (IsEmpty) return "Aucun";
        var parts = new List<string>();
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Maj");
        parts.Add(Vk switch
        {
            0x04 => "Clic molette",
            0x05 => "Souris 4",
            0x06 => "Souris 5",
            _ => Native.KeyName(Vk)
        });
        return string.Join(" + ", parts);
    }
}

public static class BindNames
{
    public const string Prev = "prev", Next = "next", Leader = "leader", Radial = "radial", ToggleAuto = "toggleAuto";
    public const string GuidePrev = "guidePrev", GuideNext = "guideNext", GuideTravel = "guideTravel";

    /// Raccourcis par section (onglet Raccourcis).
    public static readonly (string title, (string key, string label)[] items)[] Groups =
    {
        ("Raccourcis", new[]
        {
            (Prev, "Compte précédent"),
            (Next, "Compte suivant"),
            (Leader, "Chef de groupe"),
            (Radial, "Roue (maintenir)"),
        }),
        ("Guides", new[]
        {
            (GuidePrev, "Étape précédente"),
            (GuideNext, "Étape suivante"),
            (GuideTravel, "Copier la position (/travel)"),
        }),
    };

    public static readonly (string key, string label)[] All = Groups.SelectMany(g => g.items).ToArray();
}

public class HubConfig
{
    public List<string> Order { get; set; } = new();
    public string Leader { get; set; } = "";
    public bool AutoFocus { get; set; } = true;
    public bool ShareClipboard { get; set; } = true; // texte copié partagé avec les agents (Moonlight ne le fait pas)
    public bool SoundFocus { get; set; } = true;     // son seulement pour la fenêtre de jeu au premier plan (ici et sur les PC distants)
    public Dictionary<string, string> AgentKeys { get; set; } = new(); // clé d'appairage de chaque PC distant (base64)
    public string Token { get; set; } = "";
    public Dictionary<string, string> MoonlightTitleByPc { get; set; } = new();
    public string MoonlightExe { get; set; } = "";     // vide = recherche automatique
    public string GuideProfile { get; set; } = "";     // profil actif (Comptes, Guides, Boss)
    public Dictionary<string, List<string>> ProfileChars { get; set; } = new(); // persos rattachés à chaque profil (aucun = tous)
    public List<string> FemaleChars { get; set; } = new(); // persos joués en femme (tête de classe féminine)
    public string RemoteHost { get; set; } = "";       // dernier PC distant utilisé (nom ou IP connu de Moonlight)
    public string RemoteApp { get; set; } = "Desktop"; // ancien champ, repris dans Remotes
    public List<RemoteTarget> Remotes { get; set; } = new();
    public bool FloatBar { get; set; }                 // barre flottante affichée
    public bool FloatBarWindows { get; set; } = true;  // barre flottante : chaque onglet (Guides, Route, Metamob, Boss) s'ouvre dans sa propre fenêtre, re-clic = la ferme
    public bool FloatBarTopMost { get; set; } = true;  // barre flottante au-dessus des autres fenêtres
    public int PageZoom { get; set; } = 100;           // taille des pages web du hub, en %
    public int GuideZoom { get; set; } = 100;          // taille du texte des guides, en %
    public bool GuideFooter { get; set; } = true;      // boutons Précédente / Suivante sous le texte des guides
    public int Relief { get; set; } = 2;               // ombres : 0 aucune, 1 légères, 2 complètes
    public int? FloatBarX { get; set; }                // position mémorisée (null = bord droit de l'écran)
    public int? FloatBarY { get; set; }
    public string Theme { get; set; } = "calm";      // thème de l'interface : calm (clair) ou gold (sombre)
    public Dictionary<string, Bind> Binds { get; set; } = new()
    {
        [BindNames.Prev] = new Bind { Vk = 0x70 },    // F1
        [BindNames.Next] = new Bind { Vk = 0x71 },    // F2
        [BindNames.Leader] = new Bind { Vk = 0x72 },  // F3
        [BindNames.Radial] = new Bind { Vk = 0x05 },  // bouton souris 4
    };

    static string FilePath => Path.Combine(AppPaths.Dir, "hub.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static HubConfig Load()
    {
        HubConfig? cfg = null;
        try
        {
            if (File.Exists(FilePath)) cfg = JsonSerializer.Deserialize<HubConfig>(File.ReadAllText(FilePath));
        }
        catch { }
        cfg ??= new HubConfig();
        // Chaque raccourci a une entrée, même sur une première installation (sinon l'onglet Raccourcis plante).
        foreach (var (key, _) in BindNames.All)
            cfg.Binds.TryAdd(key, new Bind());
        // Retire les raccourcis qui n'existent plus (ex : ancien "toggleAuto").
        foreach (var key in cfg.Binds.Keys.Where(k => BindNames.All.All(b => b.key != k)).ToList())
            cfg.Binds.Remove(key);
        return cfg.SeedRemotes();
    }

    /// Reprend l'ancien champ RemoteHost dans la liste des PC distants.
    /// (Si la liste est vide, le hub y ajoute le premier agent qui se connecte.)
    HubConfig SeedRemotes()
    {
        if (Remotes.Count == 0 && RemoteHost.Length > 0)
        {
            Remotes.Add(new RemoteTarget { Host = RemoteHost, App = RemoteApp.Length > 0 ? RemoteApp : "Desktop" });
            Save();
        }
        if (RemoteHost.Length == 0 && Remotes.Count > 0) RemoteHost = Remotes[0].Host;
        return this;
    }

    public void Save()
    {
        try
        {
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { }
    }
}

public class RemoteTarget
{
    public string Host { get; set; } = "";
    public string App { get; set; } = "Desktop";
    public override string ToString() => Host;
}
