using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Données des métiers (métiers, recettes, objets) : données publiques du jeu, téléchargées une fois
/// puis gardées dans un seul fichier sur le PC. L'onglet Outils marche ensuite sans connexion.
public sealed class ToolsStore
{
    const string Api = "https://api.dofusdb.fr";
    static readonly TimeSpan CacheAge = TimeSpan.FromDays(7);
    static readonly HttpClient Http = CreateHttp();

    readonly string _dir;
    readonly SemaphoreSlim _gate = new(1, 1); // un seul téléchargement à la fois (préchargement et onglet)
    string? _json;

    public ToolsStore()
    {
        _dir = Path.Combine(AppPaths.Dir, "outils");
        Directory.CreateDirectory(_dir);
    }

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft/" + Updater.Short);
        h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return h;
    }

    string DataPath => Path.Combine(_dir, "metiers-v1.json");
    string StatePath => Path.Combine(_dir, "mes-outils.json");

    /// Avancement du téléchargement (pages faites, pages prévues) : pour l'écran d'attente.
    public event Action<int, int>? Progress;

    /// Données en texte JSON : le fichier s'il a moins de 7 jours, sinon téléchargées (le vieux fichier sert si le réseau manque).
    public async Task<string> DataJsonAsync(bool force = false)
    {
        if (!force && _json != null) return _json;
        return await LoadAsync(force);
    }

    async Task<string> LoadAsync(bool force)
    {
        await _gate.WaitAsync();
        try
        {
            // un 2e appel attendu ici trouve le fichier juste écrit par le 1er : pas de second téléchargement
            string? cached = ReadCache(out DateTime written);
            if (!force && cached != null && DateTime.UtcNow - written < CacheAge) return _json = cached;
            try
            {
                string json = await Task.Run(DownloadAsync);
                Write(DataPath, json); // seulement une fois TOUTES les pages reçues : jamais de fichier à moitié rempli
                return _json = json;
            }
            catch when (cached != null) { return _json = cached; }
        }
        finally { _gate.Release(); }
    }

    async Task<JsonArray> PageAsync(string query)
    {
        var page = JsonNode.Parse(await Http.GetStringAsync(Api + query)) as JsonObject;
        return page?["data"] as JsonArray ?? throw new InvalidDataException("réponse inattendue");
    }

    static string Fr(JsonNode? name) => GuideStore.Str(name?["fr"]);

    async Task<string> DownloadAsync()
    {
        // métiers
        var jobs = new JsonArray();
        foreach (var j in (await PageAsync("/jobs?$limit=50")).OfType<JsonObject>())
        {
            int id = GuideStore.Int(j["id"]);
            if (id > 1) jobs.Add(new JsonObject { ["id"] = id, ["n"] = Fr(j["name"]), ["img"] = GuideStore.Str(j["img"]) }); // 1 = « Base » : pas un vrai métier
        }

        // recettes : [objet, niveau, métier, type, [ingrédients], [quantités]]
        var recipes = new JsonArray();
        var itemIds = new HashSet<int>();
        int total = 4800, done = 0;
        for (int skip = 0; skip < 20000; skip += 50)
        {
            var data = await PageAsync($"/recipes?$limit=50&$skip={skip}&$populate=false&$select[]=resultId&$select[]=resultLevel&$select[]=jobId" +
                                       "&$select[]=ingredientIds&$select[]=quantities&$select[]=resultTypeId");
            foreach (var r in data.OfType<JsonObject>())
            {
                int res = GuideStore.Int(r["resultId"]);
                var ings = (r["ingredientIds"] as JsonArray ?? new()).Select(GuideStore.Int).ToArray();
                var qts = (r["quantities"] as JsonArray ?? new()).Select(GuideStore.Int).ToArray();
                if (res <= 0 || ings.Length == 0 || ings.Length != qts.Length) continue;
                recipes.Add(new JsonArray(res, GuideStore.Int(r["resultLevel"]), GuideStore.Int(r["jobId"]), GuideStore.Int(r["resultTypeId"]),
                                          Arr(ings), Arr(qts)));
                itemIds.Add(res);
                itemIds.UnionWith(ings);
            }
            Progress?.Invoke(++done, total / 50 + 1);
            if (data.Count < 50) break;
        }
        if (recipes.Count < 1000) throw new InvalidDataException("recettes incomplètes"); // l'API a répondu à moitié : le vieux fichier reste

        // types d'objets : bonus d'XP de craft (craftXpRatio, -1 = aucun)
        var types = new JsonObject();
        for (int skip = 0; skip < 2000; skip += 50)
        {
            var data = await PageAsync($"/item-types?$limit=50&$skip={skip}&$populate=false&$select[]=id&$select[]=craftXpRatio");
            foreach (var t in data.OfType<JsonObject>())
                if (Ratio(t["craftXpRatio"]) is int ratio and > -1) types[GuideStore.Int(t["id"]).ToString()] = ratio;
            if (data.Count < 50) break;
        }

        // objets : {id: [nom, icône, niveau, ratio d'XP propre (-1 = celui du type)]}
        var items = new JsonObject();
        var ids = itemIds.ToArray();
        int batches = (ids.Length + 49) / 50, pages = done;
        for (int b = 0; b < ids.Length; b += 50)
        {
            string q = string.Concat(ids.Skip(b).Take(50).Select(i => $"&id[$in][]={i}"));
            foreach (var it in (await PageAsync($"/items?$limit=50{q}&$select[]=id&$select[]=name&$select[]=iconId&$select[]=level&$select[]=craftXpRatio")).OfType<JsonObject>())
                items[GuideStore.Int(it["id"]).ToString()] = new JsonArray(Fr(it["name"]), GuideStore.Int(it["iconId"]), GuideStore.Int(it["level"]), Ratio(it["craftXpRatio"]));
            Progress?.Invoke(++done, pages + batches);
        }
        if (items.Count < ids.Length * 9 / 10) throw new InvalidDataException("objets incomplets");

        return new JsonObject { ["jobs"] = jobs, ["types"] = types, ["items"] = items, ["recipes"] = recipes }.ToJsonString();
    }

    /// Champ absent : -1 (aucun bonus), et non 0 (qui donnerait 0 XP de craft sans le dire).
    static int Ratio(JsonNode? n) => n is JsonValue ? GuideStore.Int(n) : -1;

    static JsonArray Arr(int[] v) { var a = new JsonArray(); foreach (int i in v) a.Add(i); return a; }

    string? ReadCache(out DateTime written)
    {
        written = default;
        try
        {
            if (!File.Exists(DataPath)) return null;
            written = File.GetLastWriteTimeUtc(DataPath);
            string json = File.ReadAllText(DataPath);
            using var doc = JsonDocument.Parse(json); // fichier abîmé : ignoré
            return doc.RootElement.TryGetProperty("recipes", out var r) && r.GetArrayLength() > 0 ? json : null;
        }
        catch { return null; }
    }

    /// Ce que tu as saisi dans l'onglet (métier, XP, crafts prévus, liste de crafts) : un objet JSON gardé tel quel.
    public string LoadState()
    {
        try { if (File.Exists(StatePath)) { string s = File.ReadAllText(StatePath); using var d = JsonDocument.Parse(s); if (d.RootElement.ValueKind == JsonValueKind.Object) return s; } } catch { }
        return "{}";
    }

    public void SaveState(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object) return;
        string s = state.GetRawText();
        if (s.Length <= 200_000) Write(StatePath, s);
    }

    /// Icônes des objets d'un métier gardées sur le disque, pour les revoir hors ligne.
    public static IEnumerable<string> IconUrls(IEnumerable<int> iconIds) => iconIds.Where(i => i > 0).Distinct().Select(i => $"{Api}/img/items/{i}.png");

    static void Write(string path, string content)
    {
        try { File.WriteAllText(path + ".tmp", content); File.Move(path + ".tmp", path, overwrite: true); } catch { }
    }
}
