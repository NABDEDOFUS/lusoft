using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Guides communautaires : téléchargement depuis l'API publique,
/// copie locale (lecture hors ligne) et progression par profil (étape courante + cases cochées).
public sealed class GuideStore
{
    public const string ApiBase = "https://ganymede-app.com/api/guides";
    public static readonly string[] Sections = { "certified", "gp" };

    static readonly HttpClient Http = CreateHttp();
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    readonly string _root, _cache, _saves, _stock;

    /// Résumé d'un guide téléchargé, gardé tant que son fichier ne change pas (la liste « Mes guides »
    /// ne relit plus chaque guide complet à chaque ouverture de l'onglet).
    sealed record Summary(DateTime Written, string Name, string Author, bool Certified, string Status, string Lang, int Steps);
    readonly Dictionary<int, Summary> _summaries = new();

    /// Réponses de l'API par section, gardées une minute (changer d'onglet plusieurs fois ne refait pas la requête).
    readonly Dictionary<string, (DateTime at, string json)> _lists = new();

    public GuideStore()
    {
        _root = Path.Combine(AppPaths.Dir, "guides");
        _cache = Path.Combine(_root, "cache");
        _saves = Path.Combine(_root, "profils");
        _stock = Path.Combine(_root, "officiel");
        Directory.CreateDirectory(_cache);
        Directory.CreateDirectory(_saves);
        Directory.CreateDirectory(_stock);
    }

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft/" + Updater.Short);
        h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return h;
    }

    // ---------- API ----------

    /// Liste d'une section (guides officiels GP ou certifiés), guides en français seulement : résumé de chaque guide.
    public async Task<JsonArray> ListAsync(string section)
    {
        if (!Sections.Contains(section)) throw new ArgumentException("section inconnue");
        string json;
        if (_lists.TryGetValue(section, out var hit) && DateTime.UtcNow - hit.at < TimeSpan.FromMinutes(1)) json = hit.json;
        else
        {
            // liste gardée sur le disque : sans connexion, la dernière liste reçue s'affiche
            string disk = Path.Combine(_root, "liste-" + section + ".json");
            try
            {
                json = await Http.GetStringAsync($"{ApiBase}?status={section}");
                WriteAtomic(disk, json);
            }
            catch when (File.Exists(disk)) { json = File.ReadAllText(disk); }
            _lists[section] = (DateTime.UtcNow, json);
        }
        var src = JsonNode.Parse(json) as JsonArray ?? new JsonArray();
        var mine = LocalIds();
        var list = new JsonArray();
        foreach (var g in src.OfType<JsonObject>())
        {
            int id = Int(g["id"]);
            if (id <= 0 || !Str(g["lang"]).Equals("fr", StringComparison.OrdinalIgnoreCase)) continue;
            var user = g["user"] as JsonObject;
            list.Add(new JsonObject
            {
                ["id"] = id,
                ["name"] = Str(g["name"]),
                ["author"] = Str(user?["name"]),
                ["certified"] = Int(user?["is_certified"]) == 1 || Int(user?["is_admin"]) == 1,
                ["lang"] = Str(g["lang"]),
                ["game"] = Str(g["game_type"]),
                ["downloads"] = Int(g["downloads"]),
                ["likes"] = Int(g["likes"]),
                ["updated"] = Str(g["updated_at"]),
                ["local"] = mine.Contains(id),
            });
        }
        return list;
    }

    /// Télécharge (ou met à jour) un guide et le garde sur le PC.
    public async Task<JsonObject> DownloadAsync(int id)
    {
        var json = await Http.GetStringAsync($"{ApiBase}/{id}");
        var g = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("guide illisible");
        if (Int(g["id"]) != id || g["steps"] is not JsonArray) throw new InvalidDataException("guide illisible");
        g["_downloaded"] = DateTime.UtcNow.ToString("o");
        WriteAtomic(GuidePath(id), g.ToJsonString());
        try { File.Delete(StockPath(id)); } catch { }
        _ = Task.Run(() => ImageCache.PrefetchAsync(ImageCache.FindUrls(json))); // ses images aussi, pour le hors ligne
        return g;
    }

    // ---------- Guides officiels GP préchargés ----------
    // Gardés à part (dossier « officiel ») : ils n'apparaissent pas dans « Mes guides » tant qu'on ne les a pas
    // ouverts depuis la section Officiel GP, mais s'ouvrent alors tout de suite, même hors ligne.

    string StockPath(int id) => Path.Combine(_stock, id + ".json");

    /// Guide préchargé : passe dans « Mes guides ». Faux s'il n'a pas été préchargé.
    public bool TakeFromStock(int id)
    {
        try
        {
            if (!File.Exists(StockPath(id))) return false;
            File.Move(StockPath(id), GuidePath(id), overwrite: true);
            return true;
        }
        catch { return false; }
    }

    static int _prefetching; // un seul préchargement à la fois pour tout le hub

    /// Télécharge les guides officiels GP (français) absents du PC, un par un et sans se presser
    /// (le site limite le nombre de requêtes). Rend le nombre de guides ajoutés.
    public async Task<int> PrefetchOfficialAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _prefetching, 1) == 1) return 0;
        int added = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(_stock, "*.json")) // déjà dans « Mes guides » : copie en trop
                if (File.Exists(Path.Combine(_cache, Path.GetFileName(f)))) try { File.Delete(f); } catch { }

            var list = JsonNode.Parse(await Http.GetStringAsync($"{ApiBase}?status=gp", ct)) as JsonArray ?? new JsonArray();
            var ids = list.OfType<JsonObject>()
                .Where(g => Str(g["lang"]).Equals("fr", StringComparison.OrdinalIgnoreCase))
                .Select(g => Int(g["id"])).Where(id => id > 0).Distinct().ToList();
            foreach (int id in ids)
            {
                if (File.Exists(GuidePath(id)) || File.Exists(StockPath(id))) continue;
                for (int attempt = 1; attempt <= 5; attempt++)
                {
                    using var resp = await Http.GetAsync($"{ApiBase}/{id}", ct);
                    if ((int)resp.StatusCode == 429)
                    {
                        var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60);
                        await Task.Delay(wait + TimeSpan.FromSeconds(2), ct);
                        continue;
                    }
                    if (!resp.IsSuccessStatusCode) break;
                    var g = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct)) as JsonObject;
                    if (g == null || Int(g["id"]) != id || g["steps"] is not JsonArray) break;
                    g["_downloaded"] = DateTime.UtcNow.ToString("o");
                    if (!File.Exists(GuidePath(id))) { WriteAtomic(StockPath(id), g.ToJsonString()); added++; }
                    break;
                }
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
        finally { Interlocked.Exchange(ref _prefetching, 0); }
        // images de tous les guides présents sur le PC (Mes guides et GP préchargés) : lisibles hors ligne
        try
        {
            var urls = Directory.EnumerateFiles(_cache, "*.json").Concat(Directory.EnumerateFiles(_stock, "*.json"))
                .SelectMany(f => { try { return ImageCache.FindUrls(File.ReadAllText(f)).ToList(); } catch { return new List<string>(); } });
            await ImageCache.PrefetchAsync(urls, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return added;
    }

    // ---------- Guides sur le PC ----------

    string GuidePath(int id) => Path.Combine(_cache, id + ".json");

    HashSet<int> LocalIds() => Directory.EnumerateFiles(_cache, "*.json")
        .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f), out int i) ? i : 0).Where(i => i > 0).ToHashSet();

    public JsonObject? Load(int id)
    {
        try { return File.Exists(GuidePath(id)) ? JsonNode.Parse(File.ReadAllText(GuidePath(id))) as JsonObject : null; }
        catch { return null; }
    }

    public void Delete(int id)
    {
        try { File.Delete(GuidePath(id)); } catch { }
    }

    /// Guides ouverts par ce profil (chaque profil a sa propre liste), avec sa progression, du plus récemment ouvert au plus ancien.
    public JsonArray Mine(string profile) => Mine(LoadProfile(profile));

    /// Même chose avec le profil déjà en mémoire (pas de relecture du fichier à chaque rafraîchissement).
    public JsonArray Mine(Profile p)
    {
        var rows = new List<(long seen, JsonObject row)>();
        var ids = LocalIds();
        foreach (int gone in _summaries.Keys.Where(k => !ids.Contains(k)).ToList()) _summaries.Remove(gone);
        foreach (int id in ids)
        {
            if (!p.Has(id)) continue; // guide sur le PC mais jamais ouvert (ou retiré) par ce profil
            var s = GetSummary(id);
            if (s == null) continue;
            p.Progress.TryGetValue(id, out int cur);
            p.Seen.TryGetValue(id, out long seen);
            rows.Add((seen, new JsonObject
            {
                ["id"] = id,
                ["name"] = s.Name,
                ["author"] = s.Author,
                ["certified"] = s.Certified,
                ["status"] = s.Status,
                ["lang"] = s.Lang,
                ["steps"] = s.Steps,
                ["current"] = Math.Clamp(cur, 0, s.Steps),
            }));
        }
        var arr = new JsonArray();
        foreach (var r in rows.OrderByDescending(r => r.seen).ThenBy(r => Str(r.row["name"])))
            arr.Add(r.row);
        return arr;
    }

    /// Progression des guides d'un profil (id → étape courante, nombre d'étapes), lue sur le disque : appeler FlushProfile avant.
    public static Dictionary<int, (int cur, int steps)> ProgressOf(string profile) =>
        (_shared ??= new GuideStore()).Mine(profile)
            .ToDictionary(g => Int(g?["id"]), g => (cur: Int(g?["current"]), steps: Int(g?["steps"])));

    /// Quêtes d'un guide (titre → numéro de l'étape où elle se termine, status="end").
    public static Dictionary<string, int> QuestEnds(int id)
    {
        var ends = new Dictionary<string, int>();
        if ((_shared ??= new GuideStore()).Load(id)?["steps"] is not JsonArray steps) return ends;
        for (int i = 0; i < steps.Count; i++)
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(Str(steps[i]?["text"]), "<div[^>]*quest-block[^>]*>"))
            {
                var title = System.Text.RegularExpressions.Regex.Match(m.Value, "\\btitle=\"([^\"]*)\"");
                if (title.Success && m.Value.Contains("status=\"end\"")) ends.TryAdd(title.Groups[1].Value, i + 1);
            }
        return ends;
    }

    Summary? GetSummary(int id)
    {
        DateTime written;
        try { written = File.GetLastWriteTimeUtc(GuidePath(id)); } catch { return null; }
        if (_summaries.TryGetValue(id, out var s) && s.Written == written) return s;
        var g = Load(id);
        if (g == null) return null;
        var user = g["user"] as JsonObject;
        s = new Summary(written, Str(g["name"]), Str(user?["name"]),
                        Int(user?["is_certified"]) == 1 || Int(user?["is_admin"]) == 1,
                        Str(g["status"]), Str(g["lang"]), (g["steps"] as JsonArray)?.Count ?? 0);
        return _summaries[id] = s;
    }

    // ---------- Profils (un par perso) ----------

    public sealed class Profile
    {
        public Dictionary<int, int> Progress { get; set; } = new();              // guide → étape courante (1..n)
        public Dictionary<string, List<int>> Checks { get; set; } = new();       // "guide:étape" → cases cochées
        public Dictionary<int, long> Seen { get; set; } = new();                 // guide → dernière ouverture
        public HashSet<int> Hidden { get; set; } = new();                        // guides retirés de la liste du profil (progression gardée)

        /// Guide dans « Mes guides » de ce profil : ouvert au moins une fois, et pas retiré depuis.
        public bool Has(int id) => (Seen.ContainsKey(id) || Progress.ContainsKey(id)) && !Hidden.Contains(id);
    }

    /// Un autre profil que celui-ci a encore ce guide dans sa liste (le fichier doit alors rester sur le PC).
    public bool UsedByOther(string profile, int id) =>
        Profiles().Any(n => !n.Equals(CleanName(profile), StringComparison.OrdinalIgnoreCase) && LoadProfile(n).Has(id));

    public static string CleanName(string? name)
    {
        var s = new string((name ?? "").Trim().Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray());
        if (s.Length > 32) s = s[..32];
        s = s.Trim('.', ' ');
        // noms réservés par Windows (CON, NUL, COM1…) : le fichier ne pourrait pas être créé
        return System.Text.RegularExpressions.Regex.IsMatch(s, @"^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³])(\..*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "_" + s : s;
    }

    string ProfilePath(string name) => Path.Combine(_saves, CleanName(name) + ".json");

    static GuideStore? _shared;

    /// Profil actif du hub (Comptes, Guides et Boss) : celui des réglages s'il existe encore, sinon le premier.
    public static string ActiveProfile(HubConfig cfg)
    {
        var all = (_shared ??= new GuideStore()).Profiles();
        if (!all.Contains(cfg.GuideProfile)) { cfg.GuideProfile = all[0]; cfg.Save(); }
        return cfg.GuideProfile;
    }

    /// Tous les profils (lecture du dossier).
    public static List<string> AllProfiles() => (_shared ??= new GuideStore()).Profiles();

    public List<string> Profiles()
    {
        var list = Directory.EnumerateFiles(_saves, "*.json").Select(Path.GetFileNameWithoutExtension)
            .Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (list.Count == 0) { SaveProfile("Principal", new Profile()); list.Add("Principal"); }
        return list;
    }

    public Profile LoadProfile(string name)
    {
        try
        {
            var path = ProfilePath(name);
            if (File.Exists(path)) return JsonSerializer.Deserialize<Profile>(File.ReadAllText(path)) ?? new();
        }
        catch { }
        return new Profile();
    }

    public void SaveProfile(string name, Profile p)
    {
        if (CleanName(name).Length == 0) return;
        WriteAtomic(ProfilePath(name), JsonSerializer.Serialize(p, Opts));
    }

    public bool AddProfile(string name)
    {
        name = CleanName(name);
        if (name.Length == 0 || File.Exists(ProfilePath(name))) return false;
        SaveProfile(name, new Profile());
        return true;
    }

    /// Renomme le fichier d'un profil (sa progression le suit). Renvoie un message d'erreur, ou null si c'est fait.
    public string? RenameProfile(string from, string to)
    {
        to = CleanName(to);
        if (to.Length == 0) return "Donne un nom au profil.";
        if (to == from) return null;
        bool caseOnly = string.Equals(to, from, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && File.Exists(ProfilePath(to))) return $"Le profil « {to} » existe déjà.";
        try
        {
            if (File.Exists(ProfilePath(from))) File.Move(ProfilePath(from), ProfilePath(to));
            else SaveProfile(to, new Profile());
        }
        catch (Exception ex) { return "Renommage impossible : " + ex.Message; }
        return null;
    }

    public void DeleteProfile(string name)
    {
        try { File.Delete(ProfilePath(name)); } catch { }
    }

    // ---------- Réglages de lecture ----------

    public sealed class Prefs
    {
        public bool Travel { get; set; } = true;   // clic sur [x,y] : copie « /travel x,y » (sinon « [x,y] »)
        public int FontSize { get; set; } = 14;
    }

    string PrefsPath => Path.Combine(_root, "reglages.json");

    public Prefs LoadPrefs()
    {
        try { if (File.Exists(PrefsPath)) return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(PrefsPath)) ?? new(); } catch { }
        return new Prefs();
    }

    public void SavePrefs(Prefs p) => WriteAtomic(PrefsPath, JsonSerializer.Serialize(p, Opts));

    // ---------- Outils ----------

    static void WriteAtomic(string path, string content)
    {
        try
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, content);
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    public static int Int(JsonNode? n)
    {
        try
        {
            if (n is JsonValue v)
            {
                if (v.TryGetValue(out int i)) return i;
                if (v.TryGetValue(out long l)) return (int)l;
                if (v.TryGetValue(out bool b)) return b ? 1 : 0;
                if (v.TryGetValue(out string? s) && int.TryParse(s, out int p)) return p;
            }
        }
        catch { }
        return 0;
    }

    public static string Str(JsonNode? n)
    {
        try { return n is JsonValue v && v.TryGetValue(out string? s) ? s ?? "" : n?.ToString() ?? ""; }
        catch { return ""; }
    }
}
