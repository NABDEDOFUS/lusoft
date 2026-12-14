using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Réglages de la synchro metamob.fr (clé API, quête choisie), dans un fichier à part, jamais dans hub.json ni dans les journaux.
public sealed class MetamobSyncConfig
{
    public bool Enabled { get; set; }
    public string Key { get; set; } = "";
    public string Slug { get; set; } = "";
    public string User { get; set; } = "";
    public long LastUtc { get; set; }      // dernière synchro réussie (secondes Unix)

    static string FilePath => Path.Combine(AppPaths.Dir, "metamob", "api.json");

    public static MetamobSyncConfig Load()
    {
        try { return JsonSerializer.Deserialize<MetamobSyncConfig>(File.ReadAllText(FilePath)) ?? new(); } catch { return new(); }
    }

    // shortcut: clé en clair, protégée seulement par les droits du fichier (0600 sous Linux) ; chiffrer (DPAPI) si le PC est partagé.
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, "");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { }
    }
}

/// Client de l'API metamob.fr (https://www.metamob.fr/help/api) : clé en en-tête Bearer, 60 requêtes par minute.
public sealed class MetamobApi
{
    const int Batch = 200;
    static readonly HttpClient Http = CreateHttp();
    readonly string _key;
    readonly string _base;

    // LUSOFT_METAMOB_API : adresse de test (serveur factice), sinon le vrai site.
    public MetamobApi(string key) { _key = key; _base = (Environment.GetEnvironmentVariable("LUSOFT_METAMOB_API") ?? "https://www.metamob.fr/api/").TrimEnd('/') + "/"; }

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft/" + Updater.Short);
        return h;
    }

    async Task<JsonNode> Call(HttpMethod method, string path, JsonNode? body = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, _base + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
            if (body != null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var res = await Http.SendAsync(req);
            string text = await res.Content.ReadAsStringAsync();
            if ((int)res.StatusCode == 429 && attempt < 2)
            {
                double wait = res.Headers.RetryAfter?.Delta?.TotalSeconds ?? 5;
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 1, 65)));
                continue;
            }
            if (!res.IsSuccessStatusCode)
            {
                string msg = "";
                try { msg = JsonNode.Parse(text)?["messages"]?["error"]?.GetValue<string>() ?? JsonNode.Parse(text)?["error"]?.ToString() ?? ""; } catch { }
                if (res.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidOperationException("clé API refusée");
                throw new InvalidOperationException("metamob.fr : " + (int)res.StatusCode + (msg.Length > 0 ? " " + msg : ""));
            }
            return JsonNode.Parse(text) ?? throw new InvalidDataException("réponse vide");
        }
    }

    public async Task<string> Me() => (await Call(HttpMethod.Get, "v1/me"))["data"]?["username"]?.GetValue<string>() ?? "";

    /// Quêtes du compte : (slug, texte à afficher, type). Le type "ocre" est choisi d'office.
    public async Task<List<(string slug, string label, string type)>> Quests()
    {
        var root = (await Call(HttpMethod.Get, "v1/quests"))["data"];
        var arr = root as JsonArray ?? root?["quests"] as JsonArray ?? new JsonArray();
        var list = new List<(string, string, string)>();
        foreach (var q in arr)
        {
            string slug = q?["slug"]?.GetValue<string>() ?? "";
            if (slug.Length == 0) continue;
            string type = q!["quest_template"]?["quest_type"]?["slug"]?.GetValue<string>() ?? "";
            string name = q["quest_template"]?["quest_type"]?["name"]?["fr"]?.GetValue<string>() ?? type;
            string who = q["character_name"]?.GetValue<string>() ?? "";
            string srv = q["server"]?["name"]?.GetValue<string>() ?? "";
            list.Add((slug, string.Join(" · ", new[] { name, who, srv }.Where(s => s.Length > 0)), type));
        }
        return list;
    }

    /// Quantités possédées de la quête (id Metamob → quantité), toutes pages.
    public async Task<Dictionary<int, int>> Monsters(string slug)
    {
        var res = new Dictionary<int, int>();
        for (int offset = 0; ; offset += Batch)
        {
            var page = (await Call(HttpMethod.Get, $"v1/quests/{Uri.EscapeDataString(slug)}/monsters?limit={Batch}&offset={offset}"))["data"];
            var mons = page?["monsters"] as JsonArray ?? new JsonArray();
            foreach (var m in mons)
                if (m?["id"] != null) res[m["id"]!.GetValue<int>()] = m["quantity"]?.GetValue<int>() ?? 0;
            int total = page?["pagination"]?["total"]?.GetValue<int>() ?? 0;
            if (mons.Count == 0 || offset + Batch >= total) return res;
        }
    }

    public async Task SetQuantities(string slug, IEnumerable<KeyValuePair<int, int>> changes)
    {
        foreach (var chunk in changes.Chunk(Batch))
        {
            var arr = new JsonArray();
            foreach (var (id, q) in chunk) arr.Add(new JsonObject { ["monster_id"] = id, ["quantity"] = q });
            await Call(HttpMethod.Patch, $"v1/quests/{Uri.EscapeDataString(slug)}/monsters", new JsonObject { ["monsters"] = arr });
        }
    }

    /// Miroir : un monstre reste coché s'il l'est des deux côtés ; sinon il suit le côté qui l'a changé depuis la dernière synchro
    /// (snapshot ; sans snapshot = première synchro = union). Un décochage d'un côté se propage donc à l'autre.
    public static HashSet<int> Merge(HashSet<int> snapshot, HashSet<int> local, HashSet<int> remote)
    {
        var r = new HashSet<int>(local); r.IntersectWith(remote);
        r.UnionWith(local.Where(i => !snapshot.Contains(i)));
        r.UnionWith(remote.Where(i => !snapshot.Contains(i)));
        return r;
    }

    /// Une synchro complète pour une quête. Renvoie la nouvelle liste cochée ; known = ids de la quête affichée dans LuSoft.
    public async Task<HashSet<int>> Sync(string slug, HashSet<int> known, HashSet<int> snapshot, HashSet<int> local)
    {
        var remoteQty = await Monsters(slug);
        known = known.Where(remoteQty.ContainsKey).ToHashSet(); // seuls les monstres que les deux côtés connaissent
        var remote = remoteQty.Where(kv => kv.Value > 0 && known.Contains(kv.Key)).Select(kv => kv.Key).ToHashSet();
        var merged = Merge(snapshot.Where(known.Contains).ToHashSet(), local.Where(known.Contains).ToHashSet(), remote);
        var changes = merged.Where(i => !remote.Contains(i)).Select(i => KeyValuePair.Create(i, 1))
            .Concat(remote.Where(i => !merged.Contains(i)).Select(i => KeyValuePair.Create(i, 0))).ToList();
        if (changes.Count > 0) await SetQuantities(slug, changes);
        merged.UnionWith(local.Where(i => !known.Contains(i))); // cases hors quête : jamais touchées
        return merged;
    }
}
