using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Fiches de boss : données publiques du jeu, gardées en cache sur le PC.
/// Tacle, fuite et esquives sont calculés comme dans le jeu : agilité/10 (tacle, fuite) ou sagesse/10 (esquives) + bonus.
public sealed class BossStore
{
    const string Api = "https://api.dofusdb.fr";
    static readonly TimeSpan CacheAge = TimeSpan.FromDays(3);
    static readonly HttpClient Http = CreateHttp();
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    readonly string _dir;
    readonly Dictionary<int, string> _spells = new(); // sorts par boss, en texte JSON prêt à envoyer
    readonly Dictionary<int, string> _drops = new();  // butin par boss, en texte JSON prêt à envoyer
    string? _listJson;                                 // liste en mémoire (évite de relire le fichier à chaque ouverture)
    DateTime _listAt;

    public BossStore()
    {
        _dir = Path.Combine(AppPaths.Dir, "boss");
        Directory.CreateDirectory(_dir);
    }

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft/" + Updater.Short);
        h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return h;
    }

    /// Pictogrammes du jeu (PV, PA, PM, tacle, fuite, éléments) : téléchargés une seule fois
    /// puis lus sur le disque (affichage immédiat, même hors ligne). Rien n'est embarqué dans l'exe.
    static readonly string[] Pictos = { "tx_vitality", "tx_actionPoints", "tx_movementPoints", "tx_tackle", "tx_escape",
                                        "tx_neutral", "tx_strength", "tx_intelligence", "tx_chance", "tx_agility" };
    string PictoPath(string k) => Path.Combine(_dir, "pictos2", k + ".png"); // pictos2 : images recadrées

    /// Rogne les marges transparentes puis centre l'image dans un carré : toutes les icônes ont ainsi
    /// la même taille visuelle et le même centre, quelle que soit la marge d'origine.
#if LINUX
    // System.Drawing n'existe plus hors Windows : même rognage avec SkiaSharp.
    static byte[] TrimPicto(byte[] png)
    {
        using var src = SkiaSharp.SKBitmap.Decode(png);
        if (src == null) return png;
        int minX = src.Width, minY = src.Height, maxX = -1, maxY = -1;
        for (int y = 0; y < src.Height; y++)
            for (int x = 0; x < src.Width; x++)
                if (src.GetPixel(x, y).Alpha > 24) { minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }
        if (maxX < 0) return png;
        int w = maxX - minX + 1, h = maxY - minY + 1, side = Math.Max(w, h);
        using var dst = new SkiaSharp.SKBitmap(side, side, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
        using (var c = new SkiaSharp.SKCanvas(dst))
        {
            c.Clear(SkiaSharp.SKColors.Transparent);
            float dx = (side - w) / 2, dy = (side - h) / 2;
            c.DrawBitmap(src, new SkiaSharp.SKRect(minX, minY, minX + w, minY + h), new SkiaSharp.SKRect(dx, dy, dx + w, dy + h));
        }
        using var img = SkiaSharp.SKImage.FromBitmap(dst);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
#else
    static byte[] TrimPicto(byte[] png)
    {
        using var src = new System.Drawing.Bitmap(new MemoryStream(png));
        int minX = src.Width, minY = src.Height, maxX = -1, maxY = -1;
        for (int y = 0; y < src.Height; y++)
            for (int x = 0; x < src.Width; x++)
                if (src.GetPixel(x, y).A > 24) { minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }
        if (maxX < 0) return png;
        int w = maxX - minX + 1, h = maxY - minY + 1, side = Math.Max(w, h);
        using var dst = new System.Drawing.Bitmap(side, side, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(dst))
        {
            g.Clear(System.Drawing.Color.Transparent);
            g.DrawImage(src, new System.Drawing.Rectangle((side - w) / 2, (side - h) / 2, w, h), new System.Drawing.Rectangle(minX, minY, w, h), System.Drawing.GraphicsUnit.Pixel);
        }
        using var ms = new MemoryStream();
        dst.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }
#endif

    /// Pictogrammes déjà sur le disque, en data: URI (lecture locale, instantanée).
    public JsonObject CachedPictos(out bool complete)
    {
        var o = new JsonObject(); complete = true;
        foreach (var k in Pictos)
        {
            try { o[k] = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(PictoPath(k))); }
            catch { complete = false; }
        }
        return o;
    }

    /// Télécharge les pictogrammes manquants (en parallèle, 8 s max), puis renvoie tout ce qui est disponible.
    public async Task<JsonObject> DownloadPictosAsync()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "pictos2"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await Task.WhenAll(Pictos.Where(k => !File.Exists(PictoPath(k))).Select(async k =>
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync($"https://dofusdb.fr/icons/characteristics/{k}.png", cts.Token);
                if (bytes.Length > 8 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G') // vrai PNG seulement
                {
                    byte[] trimmed; try { trimmed = TrimPicto(bytes); } catch { trimmed = bytes; }
                    await File.WriteAllBytesAsync(PictoPath(k), trimmed);
                }
            }
            catch { /* hors ligne : les pictogrammes dessinés servent */ }
        }));
        return CachedPictos(out _);
    }

    string ListPath => Path.Combine(_dir, "boss-v2.json"); // v2 : avec les succès de chaque boss
    public string? LastError { get; private set; }

    static string SpellImg(JsonNode sp)
    {
        string img = GuideStore.Str(sp["img"]);
        return img.StartsWith("https://") ? img : $"{Api}/img/spells/sort_{GuideStore.Int(sp["iconId"])}.png";
    }

    /// Image du boss : champ img, sinon reconstruite depuis gfxId.
    static string Img(JsonObject m, int id)
    {
        string img = GuideStore.Str(m["img"]);
        if (img.StartsWith("https://")) return img;
        int gfx = GuideStore.Int(m["gfxId"]);
        return $"{Api}/img/monsters/{(gfx > 0 ? gfx : id)}.png";
    }

    /// Liste des boss (fiches compactes) en texte JSON. Cache de 3 jours en mémoire et sur le disque ;
    /// en cas d'échec réseau, le dernier cache sert (nouvel essai 10 min plus tard).
    public async Task<string> ListJsonAsync(bool force)
    {
        if (!force && _listJson != null && DateTime.UtcNow - _listAt < CacheAge) return _listJson;
        string? cached = ReadCache(out DateTime written);
        if (!force && cached != null && DateTime.UtcNow - written < CacheAge) return Keep(cached, written);
        try
        {
            var list = new JsonArray();
            for (int skip = 0; skip < 2000; skip += 50)
            {
                string q = $"{Api}/monsters?isBoss=true&$limit=50&$skip={skip}" +
                           "&$select[]=id&$select[]=name&$select[]=img&$select[]=gfxId&$select[]=grades&$select[]=spells&$select[]=spellGrades&$select[]=achievements";
                var page = JsonNode.Parse(await Http.GetStringAsync(q)) as JsonObject;
                var data = page?["data"] as JsonArray;
                if (data == null) break;
                foreach (var m in data.OfType<JsonObject>()) if (Compact(m) is { } b) list.Add(b);
                if (data.Count < 50) break;
            }
            if (list.Count == 0) throw new InvalidDataException("liste vide");
            string json = list.ToJsonString();
            try { File.WriteAllText(ListPath, json); } catch (Exception ex) { LastError = ex.Message; }
            return Keep(json, DateTime.UtcNow);
        }
        catch when (cached != null) { return Keep(cached, DateTime.UtcNow - CacheAge + TimeSpan.FromMinutes(10)); }
    }

    /// Même liste, sous forme d'objets (aperçus et tests).
    public async Task<JsonArray> ListAsync(bool force) => JsonNode.Parse(await ListJsonAsync(force)) as JsonArray ?? new JsonArray();

    string Keep(string json, DateTime at) { _listJson = json; _listAt = at; return json; }

    string? ReadCache(out DateTime written)
    {
        written = default;
        try
        {
            if (!File.Exists(ListPath)) return null;
            written = File.GetLastWriteTimeUtc(ListPath);
            string json = File.ReadAllText(ListPath);
            using var doc = JsonDocument.Parse(json); // fichier abîmé : ignoré
            return doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0 ? json : null;
        }
        catch { return null; }
    }

    static JsonObject? Compact(JsonObject m)
    {
        int id = GuideStore.Int(m["id"]);
        string name = GuideStore.Str(m["name"]?["fr"]);
        if (id <= 0 || name.Length == 0) return null;
        var grades = new JsonArray();
        foreach (var g in (m["grades"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            int V(string k) => GuideStore.Int(g[k]);
            int agi = V("agility") / 10, sag = V("wisdom") / 10;
            grades.Add(new JsonObject
            {
                ["g"] = V("grade"), ["lvl"] = V("level"), ["hp"] = V("lifePoints"), ["pa"] = V("actionPoints"), ["pm"] = V("movementPoints"),
                ["tac"] = agi + V("tackleBonus"), ["fui"] = agi + V("tackleEvade"),
                ["epa"] = sag + V("paLostDodge"), ["epm"] = sag + V("mpLostDodge"),
                // résistances : neutre, terre, feu, eau, air (en % puis fixes)
                ["res"] = new JsonArray(V("reductionNeutral"), V("reductionEarth"), V("reductionFire"), V("reductionWater"), V("reductionAir")),
                ["fix"] = new JsonArray(V("reductionNeutralFlat"), V("reductionEarthFlat"), V("reductionFireFlat"), V("reductionWaterFlat"), V("reductionAirFlat")),
                ["crit"] = V("criticalDamageReduction"), ["push"] = V("pushDamageReduction"),
            });
        }
        if (grades.Count == 0) return null;
        var spells = new JsonArray();
        foreach (var s in (m["spells"] as JsonArray ?? new JsonArray())) { int sid = GuideStore.Int(s); if (sid > 0) spells.Add(sid); }
        // niveau de chaque sort selon le grade du boss : « 1,60;2,60;… » → [1,2,…]
        var sg = new JsonArray();
        foreach (var s in (m["spellGrades"] as JsonArray ?? new JsonArray()))
        {
            var lv = new JsonArray();
            foreach (var part in GuideStore.Str(s).Split(';', StringSplitOptions.RemoveEmptyEntries))
                lv.Add(int.TryParse(part.Split(',')[0], out int n) ? n : 1);
            sg.Add(lv);
        }
        var ach = new JsonArray();
        foreach (var a in (m["achievements"] as JsonArray ?? new JsonArray()).Select(GuideStore.Int).Where(i => i > 0).Distinct().Take(12)) ach.Add(a);
        return new JsonObject { ["id"] = id, ["name"] = name, ["img"] = Img(m, id), ["grades"] = grades, ["spells"] = spells, ["sg"] = sg, ["ach"] = ach };
    }

    // ---------- Succès ----------

    string AchNamesPath => Path.Combine(_dir, "succes-noms.json");
    Dictionary<int, string>? _achNames;

    /// Noms des succès (pour le survol de la liste), gardés sur le disque ; seuls les manquants sont demandés.
    public async Task<JsonObject> AchNamesAsync(IEnumerable<int> ids)
    {
        if (_achNames == null)
        {
            try { _achNames = File.Exists(AchNamesPath) ? JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(AchNamesPath)) : null; } catch { }
            _achNames ??= new();
        }
        var want = ids.Where(i => i > 0).Distinct().ToList();
        var missing = want.Where(i => !_achNames.ContainsKey(i)).ToList();
        bool added = false;
        for (int i = 0; i < missing.Count; i += 40)
        {
            try
            {
                string q = $"{Api}/achievements?" + string.Join("&", missing.Skip(i).Take(40).Select(x => $"id[$in][]={x}")) + "&$select[]=id&$select[]=name&$limit=50";
                var data = (JsonNode.Parse(await Http.GetStringAsync(q)) as JsonObject)?["data"] as JsonArray;
                foreach (var a in data?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                {
                    int id = GuideStore.Int(a["id"]); string n = GuideStore.Str(a["name"]?["fr"]);
                    if (id > 0 && n.Length > 0) { _achNames[id] = n; added = true; }
                }
            }
            catch { break; } // hors ligne : les noms déjà connus servent
        }
        if (added) Write(AchNamesPath, JsonSerializer.Serialize(_achNames));
        var o = new JsonObject();
        foreach (var id in want) if (_achNames.TryGetValue(id, out var n)) o[id.ToString()] = n;
        return o;
    }

    /// Succès accomplis, un fichier par profil (le profil actif du hub, comme pour les guides).
    string DonePath(string profile) => Path.Combine(_dir, "succes", GuideStore.CleanName(profile) + ".json");

    public HashSet<int> LoadDone(string profile)
    {
        try { if (File.Exists(DonePath(profile))) return JsonSerializer.Deserialize<HashSet<int>>(File.ReadAllText(DonePath(profile))) ?? new(); } catch { }
        return new();
    }

    /// Profil renommé : ses succès cochés le suivent.
    public void RenameDone(string from, string to)
    {
        try { if (File.Exists(DonePath(from)) && DonePath(from) != DonePath(to)) File.Move(DonePath(from), DonePath(to), overwrite: true); } catch { }
    }

    public void DeleteDone(string profile)
    {
        if (GuideStore.CleanName(profile).Length == 0) return;
        try { File.Delete(DonePath(profile)); } catch { }
    }

    public void SaveDone(string profile, HashSet<int> done)
    {
        if (GuideStore.CleanName(profile).Length == 0) return;
        Directory.CreateDirectory(Path.Combine(_dir, "succes"));
        Write(DonePath(profile), JsonSerializer.Serialize(done.OrderBy(i => i)));
    }

    // ---------- Fiches détaillées gardées sur le disque (consultables hors ligne) ----------

    static readonly TimeSpan DetailAge = TimeSpan.FromDays(14);
    string DetailPath(string kind, string key) => Path.Combine(_dir, "fiches", kind + "-" + key + ".json");
    public bool HasDetail(string kind, string key) => File.Exists(DetailPath(kind, key));

    /// Partie de fiche : lue sur le disque si elle a moins de 14 jours, sinon redemandée au site puis gardée.
    /// Sans connexion, la dernière version gardée sert, quel que soit son âge.
    async Task<string> Detail(string kind, string key, Func<Task<string>> fetch)
    {
        string path = DetailPath(kind, key);
        string? disk = null; DateTime at = default;
        try { if (File.Exists(path)) { disk = File.ReadAllText(path); at = File.GetLastWriteTimeUtc(path); } } catch { }
        if (disk != null && DateTime.UtcNow - at < DetailAge) return disk;
        try
        {
            string json = await fetch();
            Directory.CreateDirectory(Path.Combine(_dir, "fiches"));
            Write(path, json);
            return json;
        }
        catch when (disk != null) { return disk; }
    }

    static string Key(string name) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(name.Trim().ToLowerInvariant())))[..16].ToLowerInvariant();

    /// Sorts d'un boss : nom, icône et, pour chaque niveau, coût, portée, relance et effets principaux.
    public async Task<string> SpellsJsonAsync(int bossId, int[] ids)
    {
        if (_spells.TryGetValue(bossId, out var cached)) return cached;
        return _spells[bossId] = await Detail("sorts", bossId.ToString(), () => FetchSpellsAsync(ids));
    }

    async Task<string> FetchSpellsAsync(int[] ids)
    {
        ids = ids.Where(i => i > 0).Distinct().Take(30).ToArray();
        var result = new JsonArray();
        if (ids.Length == 0) return "[]";
        string inIds(string field) => string.Join("&", ids.Select(i => $"{field}[$in][]={i}"));

        var spells = JsonNode.Parse(await Http.GetStringAsync($"{Api}/spells?{inIds("id")}&$limit=50&$select[]=id&$select[]=name&$select[]=description&$select[]=img&$select[]=iconId"))?["data"] as JsonArray ?? new JsonArray();
        var levels = new JsonArray();
        for (int skip = 0; skip < 1000; skip += 50) // l'API plafonne à 50 résultats par page
        {
            var page = JsonNode.Parse(await Http.GetStringAsync($"{Api}/spell-levels?{inIds("spellId")}&$limit=50&$skip={skip}" +
                "&$select[]=spellId&$select[]=grade&$select[]=apCost&$select[]=minRange&$select[]=range&$select[]=effects" +
                "&$select[]=maxCastPerTurn&$select[]=maxCastPerTarget&$select[]=minCastInterval&$select[]=initialCooldown&$select[]=criticalHitProbability"))?["data"] as JsonArray ?? new JsonArray();
            int got = page.Count;
            foreach (var l in page.ToArray()) { page.Remove(l); levels.Add(l); }
            if (got < 50) break;
        }
        // texte complet des effets (survol d'un sort) : modèles du jeu + noms d'états, d'invocations et de sorts
        try { await Texts.PrepareAsync(levels.OfType<JsonObject>().SelectMany(l => (l["effects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())); } catch { }

        foreach (int sid in ids)
        {
            var sp = spells.OfType<JsonObject>().FirstOrDefault(s => GuideStore.Int(s["id"]) == sid);
            if (sp == null) continue;
            var lv = new JsonArray();
            foreach (var l in levels.OfType<JsonObject>().Where(l => GuideStore.Int(l["spellId"]) == sid).OrderBy(l => GuideStore.Int(l["grade"])))
            {
                var eff = new JsonArray();
                var txt = new JsonArray();
                foreach (var e in (l["effects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    string line = Texts.Render(e);
                    if (line.Length > 0 && txt.Count < 40) txt.Add(line);
                    int eid = GuideStore.Int(e["effectId"]);
                    if (!KnownEffect(eid)) continue;
                    eff.Add(new JsonObject { ["e"] = eid, ["min"] = GuideStore.Int(e["diceNum"]), ["max"] = GuideStore.Int(e["diceSide"]) });
                }
                lv.Add(new JsonObject
                {
                    ["g"] = GuideStore.Int(l["grade"]), ["pa"] = GuideStore.Int(l["apCost"]),
                    ["po"] = new JsonArray(GuideStore.Int(l["minRange"]), GuideStore.Int(l["range"])),
                    ["cd"] = GuideStore.Int(l["minCastInterval"]), ["cdi"] = GuideStore.Int(l["initialCooldown"]),
                    ["tour"] = GuideStore.Int(l["maxCastPerTurn"]), ["cible"] = GuideStore.Int(l["maxCastPerTarget"]),
                    ["eff"] = eff, ["txt"] = txt,
                });
            }
            string desc = System.Text.RegularExpressions.Regex.Replace(GuideStore.Str(sp["description"]?["fr"]), "<[^>]*>", "").Trim();
            result.Add(new JsonObject { ["id"] = sid, ["name"] = GuideStore.Str(sp["name"]?["fr"]), ["desc"] = desc, ["img"] = SpellImg(sp), ["levels"] = lv });
        }
        return result.ToJsonString();
    }

    /// Butin d'un boss : objet (nom, icône, niveau), taux de base par grade (sans prospection) et
    /// « sous condition » (quête, événement, niveau…) quand le drop dépend de critères.
    public async Task<string> DropsJsonAsync(int bossId)
    {
        if (_drops.TryGetValue(bossId, out var cached)) return cached;
        return _drops[bossId] = await Detail("butin", bossId.ToString(), () => FetchDropsAsync(bossId));
    }

    async Task<string> FetchDropsAsync(int bossId)
    {
        var page = JsonNode.Parse(await Http.GetStringAsync($"{Api}/monsters?id={bossId}&$select[]=id&$select[]=drops"));
        var drops = (page?["data"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["drops"] as JsonArray ?? new JsonArray();
        var ids = drops.OfType<JsonObject>().Select(d => GuideStore.Int(d["objectId"])).Where(i => i > 0).Distinct().Take(150).ToArray();

        var items = new Dictionary<int, JsonObject>();
        foreach (var chunk in ids.Chunk(40))
        {
            string q = string.Join("&", chunk.Select(i => $"id[$in][]={i}"));
            var res = JsonNode.Parse(await Http.GetStringAsync($"{Api}/items?{q}&$limit=50&$select[]=id&$select[]=name&$select[]=img&$select[]=iconId&$select[]=level"));
            foreach (var it in (res?["data"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                items[GuideStore.Int(it["id"])] = it;
        }

        var result = new JsonArray();
        var seen = new HashSet<int>();
        foreach (var d in drops.OfType<JsonObject>())
        {
            int oid = GuideStore.Int(d["objectId"]);
            if (!seen.Add(oid) || !items.TryGetValue(oid, out var it)) continue;
            string name = GuideStore.Str(it["name"]?["fr"]);
            if (name.Length == 0) continue;
            var p = new JsonArray();
            for (int g = 1; g <= 5; g++) p.Add(Math.Round(Num(d[$"percentDropForGrade{g}"]), 2));
            string img = GuideStore.Str(it["img"]);
            if (!img.StartsWith("https://")) img = $"{Api}/img/items/{GuideStore.Int(it["iconId"])}.png";
            result.Add(new JsonObject
            {
                ["id"] = oid, ["name"] = name, ["img"] = img, ["lvl"] = GuideStore.Int(it["level"]), ["p"] = p,
                ["c"] = GuideStore.Str(d["criterions"]).Length > 0,
            });
        }
        return result.ToJsonString();
    }

    BossMechanics? _mech;
    EffectText? _effText;
    EffectText Texts => _effText ??= new EffectText(Http);

    /// Infos (famille, zone, particularités, succès) et mécaniques d'états (invulnérabilité… et leur délock).
    public Task<string> InfoJsonAsync(int bossId) => Detail("infos", bossId.ToString(), () => (_mech ??= new BossMechanics(Http, Texts)).JsonAsync(bossId));

    BossTips? _tips;

    /// Astuces de donjon du boss (JSON), ou "null" si aucun guide ne correspond.
    public Task<string> TipsJsonAsync(string bossName) =>
        Detail("astuces", Key(bossName), async () => (await (_tips ??= new BossTips(Http, _dir)).FindAsync(bossName))?.ToJsonString() ?? "null");

    /// Préchargement (onglet Boss, en arrière-plan) : sorts, butin, infos et astuces de chaque boss absents du disque,
    /// puis toutes les images de ces fiches. Un boss à la fois, sans se presser. Rend le nombre de fiches ajoutées.
    public async Task<int> PrefetchAllAsync(CancellationToken ct = default)
    {
        var list = JsonNode.Parse(await ListJsonAsync(false)) as JsonArray ?? new JsonArray();
        int added = 0, failed = 0;
        var images = new List<string>();
        foreach (var b in list.OfType<JsonObject>())
        {
            ct.ThrowIfCancellationRequested();
            int id = GuideStore.Int(b["id"]);
            string name = GuideStore.Str(b["name"]);
            images.Add(GuideStore.Str(b["img"]));
            var ids = (b["spells"] as JsonArray ?? new JsonArray()).Select(GuideStore.Int).ToArray();
            var parts = new (string kind, string key, Func<Task<string>> get)[]
            {
                ("sorts", id.ToString(), () => SpellsJsonAsync(id, ids)),
                ("butin", id.ToString(), () => DropsJsonAsync(id)),
                ("infos", id.ToString(), () => InfoJsonAsync(id)),
                ("astuces", Key(name), () => TipsJsonAsync(name)),
            };
            foreach (var (kind, key, get) in parts)
            {
                bool had = HasDetail(kind, key);
                try
                {
                    string json = await get();
                    images.AddRange(ImageCache.FindUrls(json));
                    if (!had) { added++; await Task.Delay(400, ct); }
                }
                catch (OperationCanceledException) { throw; }
                catch { if (++failed >= 8 && added == 0) return 0; } // pas de connexion : on réessaiera au prochain lancement
            }
        }
        await ImageCache.PrefetchAsync(images.Where(u => u.StartsWith("https://")), ct);
        return added;
    }

    static double Num(JsonNode? n)
    {
        try { return n is JsonValue v && v.TryGetValue(out double d) ? d : 0; } catch { return 0; }
    }

    /// Effets affichés : dégâts et vols élémentaires, soins, retraits et vols de PA/PM, poussée, attirance.
    static bool KnownEffect(int e) => e is >= 91 and <= 100 or 108 or 101 or 168 or 127 or 169 or 84 or 77 or 5 or 6;

    // ---------- Notes personnelles et stats du joueur ----------

    string NotesPath => Path.Combine(_dir, "notes.json");
    string StatsPath => Path.Combine(_dir, "mes-stats.json");

    public Dictionary<int, string> LoadNotes()
    {
        try { if (File.Exists(NotesPath)) return JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(NotesPath)) ?? new(); } catch { }
        return new();
    }

    public void SaveNotes(Dictionary<int, string> notes) => Write(NotesPath, JsonSerializer.Serialize(notes, Opts));

    public Dictionary<string, int> LoadStats()
    {
        try { if (File.Exists(StatsPath)) return JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(StatsPath)) ?? new(); } catch { }
        return new();
    }

    public void SaveStats(Dictionary<string, int> stats) => Write(StatsPath, JsonSerializer.Serialize(stats, Opts));

    string SectionsPath => Path.Combine(_dir, "sections.json");
    static readonly string[] SectionKeys = { "carac", "res", "calc", "sorts", "butin", "infos", "meca", "astuces", "notes" };

    /// Sections de la fiche que tu as repliées.
    public List<string> LoadClosedSections()
    {
        try { if (File.Exists(SectionsPath)) return (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(SectionsPath)) ?? new()).Where(SectionKeys.Contains).Distinct().ToList(); } catch { }
        return new();
    }

    public void SaveClosedSections(IEnumerable<string> keys) => Write(SectionsPath, JsonSerializer.Serialize(keys.Where(SectionKeys.Contains).Distinct().ToList(), Opts));

    static void Write(string path, string content)
    {
        try { File.WriteAllText(path + ".tmp", content); File.Move(path + ".tmp", path, overwrite: true); } catch { }
    }
}
