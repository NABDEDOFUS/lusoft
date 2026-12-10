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

    // types d'objets équipables : 1 amulette, 9 anneau, 10 ceinture, 11 bottes, 16 coiffe, 17 cape, 18 familier, 23 dofus ;
    // armes : 2 arc, 3 baguette, 4 bâton, 5 dague, 6 épée, 7 marteau, 8 pelle, 19 hache, 22 faux
    static readonly int[] StuffTypes = { 1, 9, 10, 11, 16, 17, 18, 23, 82, 2, 3, 4, 5, 6, 7, 8, 19, 22 };
    string StuffPath => Path.Combine(_dir, "stuff-v2.json"); // v2 : avec les classes et leurs sorts

    /// Équipements et statistiques (onglet Stuff) : {chars: {id: nom}, items: [[id, nom, icône, niveau, type, [[stat, min, max]...]]]}.
    /// Même principe que les métiers : téléchargé une fois, gardé 7 jours, le vieux fichier sert hors ligne.
    public async Task<string> StuffJsonAsync(bool force = false)
    {
        await _gate.WaitAsync();
        try
        {
            string? cached = File.Exists(StuffPath) ? File.ReadAllText(StuffPath) : null;
            bool fresh = cached != null && DateTime.UtcNow - File.GetLastWriteTimeUtc(StuffPath) < CacheAge;
            if (!force && fresh) return cached!;
            try
            {
                string json = await Task.Run(DownloadStuffAsync);
                Write(StuffPath, json);
                return json;
            }
            catch when (cached != null) { return cached; }
        }
        finally { _gate.Release(); }
    }

    async Task<string> DownloadStuffAsync()
    {
        var chars = new JsonObject();
        for (int skip = 0; skip < 2000; skip += 50)
        {
            var data = await PageAsync($"/characteristics?$limit=50&$skip={skip}&$select[]=id&$select[]=name&$select[]=visible");
            foreach (var c in data.OfType<JsonObject>())
                if (c["visible"]?.GetValue<bool>() == true) chars[GuideStore.Int(c["id"]).ToString()] = Fr(c["name"]);
            if (data.Count < 50) break;
        }

        var items = new JsonArray();
        foreach (int type in StuffTypes)
            for (int skip = 0; skip < 5000; skip += 50)
            {
                var data = await PageAsync($"/items?$limit=50&$skip={skip}&typeId={type}&$select[]=id&$select[]=name&$select[]=iconId&$select[]=level&$select[]=typeId&$select[]=effects");
                foreach (var it in data.OfType<JsonObject>())
                {
                    var eff = new JsonArray();
                    foreach (var e in (it["effects"] as JsonArray ?? new()).OfType<JsonObject>())
                    {
                        int c = GuideStore.Int(e["characteristic"]);
                        if (chars.ContainsKey(c.ToString())) eff.Add(new JsonArray(c, GuideStore.Int(e["from"]), GuideStore.Int(e["to"])));
                    }
                    items.Add(new JsonArray(GuideStore.Int(it["id"]), Fr(it["name"]), GuideStore.Int(it["iconId"]), GuideStore.Int(it["level"]), GuideStore.Int(it["typeId"]), eff));
                }
                if (data.Count < 50) break;
            }
        if (items.Count < 1500) throw new InvalidDataException("équipements incomplets"); // API à moitié répondue : le vieux fichier reste
        return new JsonObject { ["chars"] = chars, ["items"] = items, ["breeds"] = await DownloadBreedsAsync() }.ToJsonString();
    }

    /// Classes et leurs sorts : [id, nom, image, [[id du sort, nom, image, [[niveau du sort, niveau requis, PA]...]]...]].
    async Task<JsonArray> DownloadBreedsAsync()
    {
        var breeds = new List<(int Id, string Name, string Img, int[] Spells)>();
        for (int skip = 0; skip < 200; skip += 50)
        {
            var data = await PageAsync($"/breeds?$limit=50&$skip={skip}&$select[]=id&$select[]=shortName&$select[]=img&$select[]=breedSpellsId");
            foreach (var b in data.OfType<JsonObject>())
                breeds.Add((GuideStore.Int(b["id"]), Fr(b["shortName"]), GuideStore.Str(b["img"]),
                            (b["breedSpellsId"] as JsonArray ?? new()).Select(GuideStore.Int).Distinct().ToArray()));
            if (data.Count < 50) break;
        }
        if (breeds.Count < 10) throw new InvalidDataException("classes incomplètes");

        var spellIds = breeds.SelectMany(b => b.Spells).Distinct().ToArray();
        var spells = new Dictionary<int, (string Name, string Img, int[] Levels)>();
        for (int b0 = 0; b0 < spellIds.Length; b0 += 50)
        {
            string q = string.Concat(spellIds.Skip(b0).Take(50).Select(i => $"&id[$in][]={i}"));
            foreach (var s in (await PageAsync($"/spells?$limit=50{q}&$select[]=id&$select[]=name&$select[]=iconId&$select[]=spellLevels")).OfType<JsonObject>())
                spells[GuideStore.Int(s["id"])] = (Fr(s["name"]), $"{Api}/img/spells/sort_{GuideStore.Int(s["iconId"])}.png", (s["spellLevels"] as JsonArray ?? new()).Select(GuideStore.Int).ToArray());
        }

        var levelIds = spells.Values.SelectMany(s => s.Levels).Distinct().ToArray();
        var levels = new Dictionary<int, (int Grade, int MinLvl, int Ap)>();
        for (int b0 = 0; b0 < levelIds.Length; b0 += 50)
        {
            string q = string.Concat(levelIds.Skip(b0).Take(50).Select(i => $"&id[$in][]={i}"));
            foreach (var l in (await PageAsync($"/spell-levels?$limit=50{q}&$select[]=id&$select[]=grade&$select[]=minPlayerLevel&$select[]=apCost")).OfType<JsonObject>())
                levels[GuideStore.Int(l["id"])] = (GuideStore.Int(l["grade"]), GuideStore.Int(l["minPlayerLevel"]), GuideStore.Int(l["apCost"]));
        }

        var result = new JsonArray();
        foreach (var b in breeds)
        {
            var sp = new JsonArray();
            foreach (int sid in b.Spells)
            {
                if (!spells.TryGetValue(sid, out var s)) continue;
                var lv = new JsonArray();
                foreach (int lid in s.Levels.Where(levels.ContainsKey).OrderBy(lid => levels[lid].Grade))
                    lv.Add(new JsonArray(levels[lid].Grade, levels[lid].MinLvl, levels[lid].Ap));
                sp.Add(new JsonArray(sid, s.Name, s.Img, lv));
            }
            result.Add(new JsonArray(b.Id, b.Name, b.Img, sp));
        }
        return result;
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
