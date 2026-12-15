using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DofusTurnFocus.Hub;

/// Données de la quête Metamob (archimonstres et boss de capture, quête Ocre) : page publique de metamob.fr,
/// téléchargée une fois puis gardée dans un seul fichier sur le PC. Sans connexion, l'onglet garde ce fichier.
/// La progression cochée est gardée à part, par profil (comme les succès des boss).
public sealed class MetamobStore
{
    const string Url = "https://www.metamob.fr/discovery";
    static readonly TimeSpan CacheAge = TimeSpan.FromDays(7);
    static readonly HttpClient Http = CreateHttp();

    static readonly Regex StepRx = new(@"<h2 class=""mm-label mb-0"">\s*Étape\s*<span class=""mm-num"">(\d+)</span>", RegexOptions.Compiled);
    static readonly Regex KindRx = new(@">\s*(boss|archimonstre)\s*<", RegexOptions.Compiled);
    static readonly Regex IdRx = new(@"img/monsters/(\d+)\.png", RegexOptions.Compiled);
    static readonly Regex NameRx = new(@"monster-name-compact""\s+title=""([^""]+)""", RegexOptions.Compiled);
    static readonly Regex LvRx = new(@"Niv\.\s*(\d+)-(\d+)", RegexOptions.Compiled);
    static readonly Regex ZoneRx = new(@"mm-discovery-loc-first"">([^<]+)<", RegexOptions.Compiled);
    static readonly Regex MoreRx = new(@"\+(\d+)\s*<", RegexOptions.Compiled);

    readonly string _dir;
    readonly SemaphoreSlim _gate = new(1, 1); // un seul téléchargement à la fois
    string? _json;

    public MetamobStore()
    {
        _dir = Path.Combine(AppPaths.Dir, "metamob");
        Directory.CreateDirectory(_dir);
    }

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft/" + Updater.Short);
        return h;
    }

    string DataPath => Path.Combine(_dir, "quete-ocre-v1.json");

    /// Données en texte JSON : le fichier s'il a moins de 7 jours, sinon téléchargées (le vieux fichier sert si le réseau manque).
    public async Task<string> DataJsonAsync(bool force = false)
    {
        if (!force && _json != null) return _json;
        await _gate.WaitAsync();
        try
        {
            string? cached = ReadCache(out DateTime written);
            if (!force && cached != null && DateTime.UtcNow - written < CacheAge) return _json = cached;
            try
            {
                string json = await DownloadAsync();
                Write(DataPath, json); // seulement après l'analyse complète : jamais de fichier à moitié rempli
                return _json = json;
            }
            catch when (cached != null) { return _json = cached; }
        }
        finally { _gate.Release(); }
    }

    async Task<string> DownloadAsync() => Parse(await Http.GetStringAsync(Url)).ToJsonString();

    /// Une étape = un en-tête « Étape N » suivi de ses fiches monstre. Une mise en page changée fait échouer l'analyse.
    public static JsonObject Parse(string html)
    {
        var heads = StepRx.Matches(html);
        var steps = new JsonArray();
        var ids = new HashSet<int>();
        for (int s = 0; s < heads.Count; s++)
        {
            int from = heads[s].Index;
            int to = s + 1 < heads.Count ? heads[s + 1].Index : html.Length;
            string[] parts = html[from..to].Split("<div class=\"mm-discovery-monster\"");
            var mons = new JsonArray();
            foreach (var p in parts.Skip(1))
            {
                var id = IdRx.Match(p);
                var name = NameRx.Match(p);
                var lv = LvRx.Match(p);
                if (!id.Success || !name.Success || !lv.Success) throw new InvalidDataException("fiche monstre illisible");
                var zone = ZoneRx.Match(p);
                var more = MoreRx.Match(p);
                int mid = int.Parse(id.Groups[1].Value);
                ids.Add(mid);
                mons.Add(new JsonObject
                {
                    ["id"] = mid,
                    ["n"] = WebUtility.HtmlDecode(name.Groups[1].Value),
                    ["a"] = int.Parse(lv.Groups[1].Value),
                    ["b"] = int.Parse(lv.Groups[2].Value),
                    ["z"] = zone.Success ? WebUtility.HtmlDecode(zone.Groups[1].Value.Trim()) : "",
                    ["m"] = more.Success ? int.Parse(more.Groups[1].Value) : 0,
                });
            }
            var kind = parts.Length > 0 ? KindRx.Match(parts[0]) : Match.Empty;
            steps.Add(new JsonObject { ["n"] = int.Parse(heads[s].Groups[1].Value), ["k"] = kind.Success ? kind.Groups[1].Value : "", ["m"] = mons });
        }
        if (steps.Count < 1 || ids.Count < 100) throw new InvalidDataException("quête incomplète"); // page changée ou vide : le vieux fichier reste
        return new JsonObject { ["steps"] = steps, ["total"] = ids.Count };
    }

    string? ReadCache(out DateTime written)
    {
        written = default;
        try
        {
            if (!File.Exists(DataPath)) return null;
            written = File.GetLastWriteTimeUtc(DataPath);
            string json = File.ReadAllText(DataPath);
            using var doc = JsonDocument.Parse(json); // fichier abîmé : ignoré
            return doc.RootElement.TryGetProperty("steps", out var st) && st.GetArrayLength() > 0 ? json : null;
        }
        catch { return null; }
    }

    // ---------- Progression par profil ----------

    string DonePath(string profile) => Path.Combine(_dir, "progres", GuideStore.CleanName(profile) + ".json");
    string BwPath(string profile) => Path.Combine(_dir, "progres", GuideStore.CleanName(profile) + ".bw.json");

    public HashSet<int> LoadDone(string profile)
    {
        try { if (File.Exists(DonePath(profile))) return JsonSerializer.Deserialize<HashSet<int>>(File.ReadAllText(DonePath(profile))) ?? new(); } catch { }
        return new();
    }

    string SyncPath(string profile) => Path.Combine(_dir, "progres", GuideStore.CleanName(profile) + ".sync.json");

    /// Cases cochées à la dernière synchro avec metamob.fr (référence pour savoir quel côté a changé).
    public HashSet<int> LoadSync(string profile)
    {
        try { if (File.Exists(SyncPath(profile))) return JsonSerializer.Deserialize<HashSet<int>>(File.ReadAllText(SyncPath(profile))) ?? new(); } catch { }
        return new();
    }

    public void SaveSync(string profile, HashSet<int> done)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "progres"));
        Write(SyncPath(profile), JsonSerializer.Serialize(done.OrderBy(i => i)));
    }

    /// Ids des monstres de la quête affichée (ceux que la synchro a le droit de toucher).
    public async Task<HashSet<int>> KnownIdsAsync()
    {
        using var doc = JsonDocument.Parse(await DataJsonAsync());
        return doc.RootElement.GetProperty("steps").EnumerateArray().SelectMany(s => s.GetProperty("m").EnumerateArray()).Select(m => m.GetProperty("id").GetInt32()).ToHashSet();
    }

    public void SaveDone(string profile, HashSet<int> done)
    {
        if (GuideStore.CleanName(profile).Length == 0) return;
        Directory.CreateDirectory(Path.Combine(_dir, "progres"));
        Write(DonePath(profile), JsonSerializer.Serialize(done.OrderBy(i => i)));
    }

    /// Tour du Monde et captures (Bworkshop) : cases cochées et pierres possédées, un objet JSON gardé tel quel.
    public string LoadBw(string profile)
    {
        try { if (File.Exists(BwPath(profile))) { string s = File.ReadAllText(BwPath(profile)); using var d = JsonDocument.Parse(s); if (d.RootElement.ValueKind == JsonValueKind.Object) return s; } } catch { }
        return "{}";
    }

    public void SaveBw(string profile, JsonElement state)
    {
        if (GuideStore.CleanName(profile).Length == 0 || state.ValueKind != JsonValueKind.Object) return;
        string s = state.GetRawText();
        if (s.Length > 100_000) return;
        var before = CapturedIds(profile);
        Directory.CreateDirectory(Path.Combine(_dir, "progres"));
        Write(BwPath(profile), s);
        if (!before.OrderBy(x => x).SequenceEqual(CapturedIds(profile).OrderBy(x => x))) CaptureChanged?.Invoke(profile); // captures cochées dans Metamob : guides et Boss suivent
    }

    /// Profil renommé : sa progression (les deux suivis) suit.
    public void RenameDone(string from, string to)
    {
        Move(DonePath(from), DonePath(to));
        Move(SyncPath(from), SyncPath(to));
        Move(BwPath(from), BwPath(to));
    }

    public void DeleteDone(string profile)
    {
        if (GuideStore.CleanName(profile).Length == 0) return;
        try { File.Delete(DonePath(profile)); File.Delete(SyncPath(profile)); } catch { }
        try { File.Delete(BwPath(profile)); } catch { }
    }

    /// Une capture cochée (guide, onglet Boss ou Metamob) : les autres onglets se mettent à jour avec le profil concerné.
    public static event Action<string>? CaptureChanged;

    /// Captures Bworkshop avec un Dofus : nom, id et Dofus (ocre / émeraude). Pour le pictogramme et la coche des guides.
    public static JsonArray CaptureList()
    {
        var list = new JsonArray();
        using var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("bworkshop.json");
        if (s == null || JsonNode.Parse(s)?["items"] is not JsonArray items) return list;
        foreach (var it in items.OfType<JsonObject>())
            if (it["cap"]?.GetValue<bool>() == true && it["dofus"]?.GetValue<string>() is string d)
                list.Add(new JsonObject { ["n"] = it["name"]?.GetValue<string>(), ["id"] = it["id"]?.GetValue<string>(), ["d"] = d, ["z"] = it["zone"]?.GetValue<string>() });
        return list;
    }

    /// Ids des captures cochées pour ce profil.
    public List<string> CapturedIds(string profile) =>
        (JsonNode.Parse(LoadBw(profile))?["done"] as JsonArray)?.Select(x => x?.GetValue<string>()).OfType<string>().ToList() ?? new();

    /// Coche ou décoche une capture pour ce profil ; les pierres et les autres cases sont gardées.
    public void SetCaptured(string profile, string id, bool on)
    {
        if (GuideStore.CleanName(profile).Length == 0 || id.Length == 0) return;
        var node = JsonNode.Parse(LoadBw(profile)) as JsonObject ?? new JsonObject();
        var ids = CapturedIds(profile);
        ids.Remove(id);
        if (on) ids.Add(id);
        node["done"] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        Directory.CreateDirectory(Path.Combine(_dir, "progres"));
        Write(BwPath(profile), node.ToJsonString());
        CaptureChanged?.Invoke(profile);
    }

    static void Move(string from, string to)
    {
        try { if (File.Exists(from) && from != to) File.Move(from, to, overwrite: true); } catch { }
    }

    static void Write(string path, string content)
    {
        try { File.WriteAllText(path + ".tmp", content); File.Move(path + ".tmp", path, overwrite: true); } catch { }
    }
}
