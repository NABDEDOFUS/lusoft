using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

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
        if (!force && ReadCache(out DateTime at) is { } fresh0 && DateTime.UtcNow - at < CacheAge) return _json = fresh0;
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
    static readonly int[] StuffTypes = { 1, 9, 10, 11, 16, 17, 18, 121, 324, 331, 332, 333, 23, 151, 217, 82, 2, 3, 4, 5, 6, 7, 8, 19, 22 };
    string StuffPath => Path.Combine(_dir, "stuff-v12.json"); // v12 : conditions PA / PM ; v11 : conditions de caractéristiques des objets ; v10 : variantes de sorts ; v9 : montures d'apparat ; v8 : portée modifiable des sorts ; v7 : noms des panoplies ; v6 : trophées ; v5 : panoplies ; v4 : montures ; v3 : effets en texte et détail des sorts
    string AllPath => Path.Combine(_dir, "objets-v1.json");
    static readonly TimeSpan AllAge = TimeSpan.FromDays(30); // 21 000 objets : on ne les reprend pas chaque semaine
    static readonly int[] Weapons = { 2, 3, 4, 5, 6, 7, 8, 19, 22 };
    readonly EffectText _texts = new(Http); // toujours appelé sous _gate

    static IEnumerable<JsonObject> Objs(JsonNode? n) => (n as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();

    /// Effets en lignes lisibles (PrepareAsync appelé avant).
    JsonArray Lines(JsonNode? effects) => new(Objs(effects).Select(_texts.Render).Where(t => t.Length > 0 && !t.Contains("#4")).Select(t => (JsonNode)t).ToArray());

    /// Lignes d'un objet ; pour une arme, PA, portée et critique en tête.
    JsonArray ItemLines(JsonObject it)
    {
        var l = Lines(it["possibleEffects"]);
        if (!Weapons.Contains(GuideStore.Int(it["typeId"]))) return l;
        int min = GuideStore.Int(it["minRange"]), max = GuideStore.Int(it["range"]), crit = GuideStore.Int(it["criticalHitProbability"]);
        string head = $"{GuideStore.Int(it["apCost"])} PA · Portée {(min == max ? $"{max}" : $"{min}-{max}")}";
        if (crit > 0) head += $" · Critique {crit} % (+{GuideStore.Int(it["criticalHitBonus"])})";
        l.Insert(0, (JsonNode)head);
        return l;
    }

    const string ItemSelect = "&$select[]=id&$select[]=name&$select[]=iconId&$select[]=level&$select[]=typeId&$select[]=possibleEffects" +
                              "&$select[]=apCost&$select[]=minRange&$select[]=range&$select[]=criticalHitProbability&$select[]=criticalHitBonus&$select[]=itemSetId&$select[]=criterions";

    /// Tous les objets hors équipements : {types: {id: nom}, items: [[id, nom, icône, niveau, type, [lignes]]]}.
    public async Task<string> AllItemsJsonAsync()
    {
        if (Fresh(AllPath, AllAge) is { } ready) return ready;
        await _gate.WaitAsync();
        try
        {
            string? cached = File.Exists(AllPath) ? File.ReadAllText(AllPath) : null;
            if (cached != null && DateTime.UtcNow - File.GetLastWriteTimeUtc(AllPath) < AllAge) return cached;
            try
            {
                string json = await Task.Run(DownloadAllAsync);
                Write(AllPath, json);
                return json;
            }
            catch when (cached != null) { return cached; }
        }
        finally { _gate.Release(); }
    }

    /// Avancement de la liste de tous les objets (faits, total).
    public event Action<int, int>? AllProgress;

    async Task<string> DownloadAllAsync()
    {
        var types = new JsonObject();
        for (int skip = 0; skip < 2000; skip += 50)
        {
            var data = await PageAsync($"/item-types?$limit=50&$skip={skip}&$select[]=id&$select[]=name");
            foreach (var t in data.OfType<JsonObject>()) types[GuideStore.Int(t["id"]).ToString()] = Fr(t["name"]);
            if (data.Count < 50) break;
        }
        var head = JsonNode.Parse(await Http.GetStringAsync(Api + "/items?$limit=0"));
        int total = GuideStore.Int(head?["total"]), seen = 0;
        var items = new JsonArray();
        for (int skip = 0; skip < 100000; skip += 50)
        {
            var data = await PageAsync($"/items?$limit=50&$skip={skip}&$sort[id]=1{ItemSelect}");
            await _texts.PrepareAsync(data.OfType<JsonObject>().SelectMany(it => Objs(it["possibleEffects"])));
            foreach (var it in data.OfType<JsonObject>())
            {
                int type = GuideStore.Int(it["typeId"]);
                string name = Fr(it["name"]);
                if (name.Length > 0 && !StuffTypes.Contains(type))
                    items.Add(new JsonArray(GuideStore.Int(it["id"]), name, GuideStore.Int(it["iconId"]), GuideStore.Int(it["level"]), type, ItemLines(it)));
            }
            seen += data.Count;
            AllProgress?.Invoke(seen, total);
            if (data.Count < 50) break;
        }
        if (total == 0 || seen < total * 9 / 10) throw new InvalidDataException("objets incomplets");
        return new JsonObject { ["types"] = types, ["items"] = items }.ToJsonString();
    }

    /// Équipements et statistiques (onglet Stuff) : {chars: {id: nom}, items: [[id, nom, icône, niveau, type, [[stat, min, max]...]]]}.
    /// Même principe que les métiers : téléchargé une fois, gardé 7 jours, le vieux fichier sert hors ligne.
    public async Task<string> StuffJsonAsync(bool force = false)
    {
        if (!force && Fresh(StuffPath, CacheAge) is { } ready) return ready;
        await _gate.WaitAsync();
        try
        {
            string? cached = File.Exists(StuffPath) ? File.ReadAllText(StuffPath) : null;
            bool fresh = cached != null && DateTime.UtcNow - File.GetLastWriteTimeUtc(StuffPath) < CacheAge;
            if (!force && fresh) return cached!;
            // nouvelle version du fichier (format enrichi) : on sert tout de suite l'ancien et on télécharge le nouveau en arrière-plan (utilisé au prochain affichage)
            if (cached == null && Directory.GetFiles(_dir, "stuff-v*.json").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() is { } old)
            {
                _ = Task.Run(async () => { try { Write(StuffPath, await DownloadStuffAsync()); } catch { } });
                return File.ReadAllText(old);
            }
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
                var data = await PageAsync($"/items?$limit=50&$skip={skip}&typeId={type}&$select[]=effects{ItemSelect}");
                await _texts.PrepareAsync(data.OfType<JsonObject>().SelectMany(it => Objs(it["possibleEffects"])));
                foreach (var it in data.OfType<JsonObject>())
                {
                    var eff = new JsonArray();
                    foreach (var e in (it["effects"] as JsonArray ?? new()).OfType<JsonObject>())
                    {
                        int c = GuideStore.Int(e["characteristic"]);
                        if (chars.ContainsKey(c.ToString())) eff.Add(new JsonArray(c, GuideStore.Int(e["from"]), GuideStore.Int(e["to"])));
                    }
                    items.Add(new JsonArray(GuideStore.Int(it["id"]), Fr(it["name"]), GuideStore.Int(it["iconId"]), GuideStore.Int(it["level"]), GuideStore.Int(it["typeId"]), eff, ItemLines(it), GuideStore.Int(it["itemSetId"]), StatConds(it["criterions"])));
                }
                if (data.Count < 50) break;
            }
        if (items.Count < 1500) throw new InvalidDataException("équipements incomplets"); // API à moitié répondue : le vieux fichier reste
        return new JsonObject { ["chars"] = chars, ["items"] = items, ["breeds"] = await DownloadBreedsAsync(), ["sets"] = await DownloadSetsAsync(chars) }.ToJsonString();
    }

    /// Conditions de caractéristiques d'un objet (« CS>90&CI<40 » : Force, Intelligence, Agilité, Chance, Vitalité, Sagesse, CP = PA, CM = PM) ; les autres conditions
    /// (quête, classe, niveau…) et les « ou » sont ignorés : "" si rien de vérifiable.
    static string StatConds(JsonNode? n)
    {
        if (n is not JsonValue v || !v.TryGetValue<string>(out var s) || s.Length == 0 || s.Contains('|')) return "";
        return string.Join("&", s.Split('&').Where(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^C[SIACVWPM][<>]\d+$")));
    }

    /// Classes et leurs sorts : [id, nom, image, [[id du sort, nom, image, [[niveau du sort, niveau requis, PA]...]]...]].
    /// Bonus de panoplie : {idPanoplie: [nom, [bonus à 1 pièce, à 2 pièces, …]]}, chaque bonus = [[carac, min, max]…] (seulement les caracs visibles).
    async Task<JsonObject> DownloadSetsAsync(JsonObject chars)
    {
        var sets = new JsonObject();
        for (int skip = 0; skip < 5000; skip += 50)
        {
            var data = await PageAsync($"/item-sets?$limit=50&$skip={skip}&$select[]=id&$select[]=name&$select[]=effects&$select[]=isCosmetic");
            foreach (var st in data.OfType<JsonObject>())
            {
                if (st["isCosmetic"]?.GetValue<bool>() == true) continue;
                var byCount = new JsonArray();
                foreach (var lvl in (st["effects"] as JsonArray ?? new()))
                {
                    var one = new JsonArray();
                    foreach (var e in (lvl as JsonArray ?? new()).OfType<JsonObject>())
                    {
                        int c = GuideStore.Int(e["characteristic"]);
                        if (chars.ContainsKey(c.ToString())) one.Add(new JsonArray(c, GuideStore.Int(e["from"]), GuideStore.Int(e["to"])));
                    }
                    byCount.Add(one);
                }
                sets[GuideStore.Int(st["id"]).ToString()] = new JsonArray(Fr(st["name"]), byCount); // [nom, bonus par nombre de pièces]
            }
            if (data.Count < 50) break;
        }
        return sets;
    }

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

        // variantes de sorts (Dofus 3) : chaque sort a un jumeau absent de la liste de la classe
        var partner = new Dictionary<int, int>();
        for (int skip = 0; skip < 2000; skip += 50)
        {
            var vs = await PageAsync($"/spell-variants?$limit=50&$skip={skip}&$select[]=spellIds");
            foreach (var v in vs.OfType<JsonObject>())
            {
                var ids = (v["spellIds"] as JsonArray ?? new()).Select(GuideStore.Int).ToArray();
                if (ids.Length == 2) { partner[ids[0]] = ids[1]; partner[ids[1]] = ids[0]; }
            }
            if (vs.Count < 50) break;
        }
        var baseSpells = breeds.ToDictionary(b => b.Id, b => new HashSet<int>(b.Spells));
        for (int i = 0; i < breeds.Count; i++)
        {
            var b = breeds[i];
            breeds[i] = (b.Id, b.Name, b.Img, b.Spells.Concat(b.Spells.Where(partner.ContainsKey).Select(x => partner[x])).Distinct().ToArray());
        }
        var spellIds = breeds.SelectMany(b => b.Spells).Distinct().ToArray();
        var spells = new Dictionary<int, (string Name, string Img, int[] Levels, string Desc)>();
        for (int b0 = 0; b0 < spellIds.Length; b0 += 50)
        {
            string q = string.Concat(spellIds.Skip(b0).Take(50).Select(i => $"&id[$in][]={i}"));
            foreach (var s in (await PageAsync($"/spells?$limit=50{q}&$select[]=id&$select[]=name&$select[]=iconId&$select[]=spellLevels&$select[]=description")).OfType<JsonObject>())
                spells[GuideStore.Int(s["id"])] = (Fr(s["name"]), $"{Api}/img/spells/sort_{GuideStore.Int(s["iconId"])}.png", (s["spellLevels"] as JsonArray ?? new()).Select(GuideStore.Int).ToArray(),
                    Regex.Replace(Fr(s["description"]), "<[^>]*>", "").Trim());
        }

        var levelIds = spells.Values.SelectMany(s => s.Levels).Distinct().ToArray();
        var levels = new Dictionary<int, JsonObject>();
        for (int b0 = 0; b0 < levelIds.Length; b0 += 50)
        {
            string q = string.Concat(levelIds.Skip(b0).Take(50).Select(i => $"&id[$in][]={i}"));
            foreach (var l in (await PageAsync($"/spell-levels?$limit=50{q}&$select[]=id&$select[]=grade&$select[]=minPlayerLevel&$select[]=apCost&$select[]=minRange&$select[]=range&$select[]=criticalHitProbability" +
                "&$select[]=maxCastPerTurn&$select[]=maxCastPerTarget&$select[]=minCastInterval&$select[]=initialCooldown&$select[]=effects&$select[]=criticalEffect&$select[]=rangeCanBeBoosted")).OfType<JsonObject>())
                levels[GuideStore.Int(l["id"])] = l;
            await _texts.PrepareAsync(levels.Values.SelectMany(l => Objs(l["effects"]).Concat(Objs(l["criticalEffect"]))));
        }

        var result = new JsonArray();
        foreach (var b in breeds)
        {
            var sp = new JsonArray();
            foreach (int sid in b.Spells)
            {
                if (!spells.TryGetValue(sid, out var s)) continue;
                var lv = new JsonArray();
                foreach (int lid in s.Levels.Where(levels.ContainsKey).OrderBy(lid => GuideStore.Int(levels[lid]["grade"])))
                {
                    // [grade, niveau requis, PA, PO min, PO max, critique %, par tour, par cible, relance, relance initiale, [effets], [effets critiques], portée modifiable]
                    var l = levels[lid];
                    int V(string k) => GuideStore.Int(l[k]);
                    lv.Add(new JsonArray(V("grade"), V("minPlayerLevel"), V("apCost"), V("minRange"), V("range"), V("criticalHitProbability"),
                                         V("maxCastPerTurn"), V("maxCastPerTarget"), V("minCastInterval"), V("initialCooldown"),
                                         Lines(l["effects"]), Lines(l["criticalEffect"]), l["rangeCanBeBoosted"]?.GetValue<bool>() == true ? 1 : 0));
                }
                sp.Add(new JsonArray(sid, s.Name, s.Img, lv, s.Desc, partner.TryGetValue(sid, out var pv) ? pv : 0, baseSpells[b.Id].Contains(sid) ? 0 : 1)); // [5] jumeau, [6] 1 = variante absente de la liste d'origine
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

    // les fichiers sont écrits d'un bloc (.tmp puis renommage) : lisibles sans verrou
    static string? Fresh(string path, TimeSpan age)
    {
        try { return File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < age ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    /// Adresses de toutes les images de l'onglet Outils : objets, sorts et pictogrammes nommés dans la page.
    public static List<string> ImageUrls(string jobs, string stuff, string all, string page)
    {
        using var j = JsonDocument.Parse(jobs);
        using var s = JsonDocument.Parse(stuff);
        using var a = JsonDocument.Parse(all);
        var icons = j.RootElement.GetProperty("items").EnumerateObject().Select(p => p.Value[1].GetInt32())
            .Concat(s.RootElement.GetProperty("items").EnumerateArray().Select(i => i[2].GetInt32()))
            .Concat(a.RootElement.GetProperty("items").EnumerateArray().Select(i => i[2].GetInt32()));
        var urls = IconUrls(icons).ToList();
        urls.AddRange(s.RootElement.GetProperty("breeds").EnumerateArray().SelectMany(b => b[3].EnumerateArray()).Select(sp => sp[2].GetString() ?? ""));
        int from = page.IndexOf("const STAT_ICONS", StringComparison.Ordinal), to = page.IndexOf("const statIcon", StringComparison.Ordinal);
        if (from >= 0 && to > from)
            urls.AddRange(Regex.Matches(page[from..to], @"\[\d+,""([A-Za-z]+)""").Select(m => $"https://dofusdb.fr/icons/characteristics/tx_{m.Groups[1].Value}.png"));
        return urls.Where(u => u.Length > 0).Distinct().ToList();
    }

    static void Write(string path, string content)
    {
        try { File.WriteAllText(path + ".tmp", content); File.Move(path + ".tmp", path, overwrite: true); } catch { }
    }
}
