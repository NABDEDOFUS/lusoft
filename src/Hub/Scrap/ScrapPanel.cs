using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Onglet « Avis de recherche » : liste des avis de recherche de duffus.fr (données embarquées dans la page, avis-scrap.html).
/// Les cases « capturé » sont gardées par profil, comme Metamob et les guides. L'onglet s'agrandit comme Stuff.
public sealed class ScrapPanel : WebTabPanel
{
    static readonly string[] Hosts = { "duffus.fr" };
    protected override string[] LinkHosts => Hosts;

    readonly HubConfig _cfg;
    string _profile = "";                 // profil actif (le même que pour les guides)
    List<string> _captured = new();       // avis cochés par ce profil

    public ScrapPanel(HubConfig cfg, FileLog log) : base(log, "avis-scrap.html", "Avis de recherche", "Chargement de l’onglet…")
    {
        _cfg = cfg;
        _ = Task.Run(SeedImages);
    }

    /// Portraits et icônes embarqués à l'exe : rangés dans le cache d'images, donc la page n'a pas besoin du site.
    static void SeedImages()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var idx = asm.GetManifestResourceStream("avis-index.tsv");
            if (idx == null) return;
            using var r = new StreamReader(idx);
            string? line;
            while ((line = r.ReadLine()) != null)
            {
                var p = line.Split('\t');
                if (p.Length != 2 || ImageCache.Has(p[0])) continue;
                using var s = asm.GetManifestResourceStream("avis-img/" + p[1]);
                if (s == null) continue;
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                ImageCache.Store(p[0], ms.ToArray());
            }
        }
        catch { }
    }

    /// Agrandissement comme l'onglet Stuff (true) ou taille normale (false).
    public event Action<bool>? BigChanged;
    bool _big;

    /// Fichier source de la page dans le dépôt (src\Hub\Scrap\avis-scrap.html), trouvé en remontant depuis l'exe.
    /// Quand il existe, la page est relue à chaque ouverture : une modif du fichier apparaît sans recompiler.
    static readonly string? DevSource = FindDevSource();
    DateTime _devStamp; // date du fichier source à la dernière lecture

    static string? FindDevSource()
    {
        // seulement un exe compilé dans le dépôt (…\src\Hub\bin\…) : un exe publié n'injecte jamais un fichier trouvé sur le disque
        var hubDir = new DirectoryInfo(AppContext.BaseDirectory);
        while (hubDir != null && !hubDir.Name.Equals("bin", StringComparison.OrdinalIgnoreCase)) hubDir = hubDir.Parent;
        hubDir = hubDir?.Parent;
        if (hubDir == null || !File.Exists(Path.Combine(hubDir.FullName, "Hub.csproj"))) return null;
        string f = Path.Combine(hubDir.FullName, "Scrap", "avis-scrap.html");
        return File.Exists(f) ? f : null;
    }

    protected override string PageHtml(string page) =>
        DevSource != null && page == "avis-scrap.html" ? File.ReadAllText(DevSource) : base.PageHtml(page);

    /// L'onglet vient d'être affiché : fenêtre agrandie, page relue si on modifie le fichier.
    public void Activated()
    {
        // relire la page seulement si le fichier a changé : sinon chaque clic recharge le WebView (saccade)
        if (DevSource != null && File.GetLastWriteTimeUtc(DevSource) != _devStamp)
        {
            _devStamp = File.GetLastWriteTimeUtc(DevSource);
            Reload();
        }
        _big = true;
        BigChanged?.Invoke(true);
    }

    /// Un autre onglet est affiché : la fenêtre reprend sa taille normale.
    public void Deactivated()
    {
        if (!_big) return;
        _big = false;
        BigChanged?.Invoke(false);
    }

    /// Le profil actif a changé : les cases affichées sont celles de ce profil.
    public void ProfileChanged()
    {
        if (_profile == GuideStore.ActiveProfile(_cfg)) return;
        LoadProfile();
        PostCaps();
    }

    void LoadProfile()
    {
        _profile = GuideStore.ActiveProfile(_cfg);
        _captured = LoadCaptures(_profile);
    }

    void PostCaps() => PostRaw(new JsonObject
    {
        ["t"] = "caps",
        ["profile"] = _profile,
        ["list"] = new JsonArray(_captured.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
    }.ToJsonString());

    protected override async Task OnMessage(string t, JsonElement m)
    {
        switch (t)
        {
            case "ready":
                LoadProfile();
                PostCaps();
                break;
            case "save":
                if (m.TryGetProperty("list", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    _captured = arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)
                                   .Where(s => s.Length <= 300).Distinct().Take(500).ToList();
                    SaveCaptures(_profile, _captured);
                }
                break;
        }
        await Task.CompletedTask;
    }

    static string CapturesFile(string profile)
    {
        string name = GuideStore.CleanName(profile);
        return Path.Combine(AppPaths.Dir, "avis-captures", (name.Length > 0 ? name : "sans-profil") + ".json");
    }

    static List<string> LoadCaptures(string profile)
    {
        try
        {
            string f = CapturesFile(profile);
            return File.Exists(f) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(f)) ?? new() : new();
        }
        catch { return new(); }
    }

    static void SaveCaptures(string profile, List<string> list)
    {
        try
        {
            string f = CapturesFile(profile);
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, JsonSerializer.Serialize(list));
        }
        catch { }
    }
}
