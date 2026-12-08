using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DofusTurnFocus.Hub;

/// Infos et mécaniques d'un boss, déduites des données publiques du jeu :
///   - infos : famille, zone, particularités (ne bouge pas, inébranlable…), succès du donjon et leurs challenges ;
///   - mécaniques : états que le boss (ou ses invocations) peut prendre — invulnérabilité, indéplaçable… —
///     avec leur description du jeu, ce qui les déclenche et ce qui les retire (le « délock »).
/// Le graphe suivi : sorts du boss → sorts lancés en cascade (effets « lance le sort ») → sorts de ses invocations.
public sealed class BossMechanics
{
    const string Api = "https://api.dofusdb.fr";
    static readonly int[] ChainEffects = { 792, 1160, 2160, 1017, 1018, 1019, 2792, 2794, 400, 401, 402, 1091, 1165, 2022 }; // « lance le sort X (grade Y) », pièges, glyphes, runes
    static readonly int[] SummonEffects = { 181, 405, 1008, 1011 };                           // « invoque le monstre X (grade Y) »
    const int MaxSpells = 160;

    readonly HttpClient _http;
    readonly Dictionary<int, string> _cache = new();
    readonly Dictionary<int, List<JsonObject>> _levels = new();   // sort → ses niveaux
    readonly Dictionary<int, (string name, string desc)> _spellText = new();

    readonly EffectText _text;

    public BossMechanics(HttpClient http, EffectText text) { _http = http; _text = text; }

    async Task<JsonArray> Data(string query)
    {
        var node = JsonNode.Parse(await _http.GetStringAsync($"{Api}/{query}"));
        return node?["data"] as JsonArray ?? new JsonArray();
    }

    static string Ids(string field, IEnumerable<int> ids) => string.Join("&", ids.Select(i => $"{field}[$in][]={i}"));
    static int I(JsonNode? n) => GuideStore.Int(n);
    static string S(JsonNode? n) => GuideStore.Str(n);
    static string Fr(JsonNode? n) => S(n?["fr"]);

    /// Niveaux de sorts manquants, par paquets de 40 sorts (pagination de l'API à 50).
    async Task LoadLevels(IEnumerable<int> spellIds)
    {
        var need = spellIds.Where(i => i > 0 && !_levels.ContainsKey(i)).Distinct().ToList();
        foreach (var chunk in need.Chunk(40))
        {
            foreach (int id in chunk) _levels[id] = new List<JsonObject>();
            for (int skip = 0; skip < 400; skip += 50)
            {
                var page = await Data($"spell-levels?{Ids("spellId", chunk)}&$select[]=spellId&$select[]=grade&$select[]=effects&$limit=50&$skip={skip}");
                foreach (var l in page.OfType<JsonObject>())
                    if (_levels.TryGetValue(I(l["spellId"]), out var list)) list.Add(l);
                if (page.Count < 50) break;
            }
        }
    }

    async Task LoadSpellText(IEnumerable<int> spellIds)
    {
        var need = spellIds.Where(i => i > 0 && !_spellText.ContainsKey(i)).Distinct().ToList();
        foreach (var chunk in need.Chunk(45))
            foreach (var s in (await Data($"spells?{Ids("id", chunk)}&$limit=50&$select[]=id&$select[]=name&$select[]=description")).OfType<JsonObject>())
                _spellText[I(s["id"])] = (Fr(s["name"]), Fr(s["description"]));
    }

    JsonObject? Level(int spellId, int grade)
    {
        if (!_levels.TryGetValue(spellId, out var list) || list.Count == 0) return null;
        return list.FirstOrDefault(l => I(l["grade"]) == grade) ?? list.OrderByDescending(l => I(l["grade"])).First();
    }

    /// Niveau de chaque sort d'un monstre pour un grade donné (« 1,60;2,60;… » → niveau du sort au grade g).
    static int SpellGrade(JsonArray? spellGrades, int index, int monsterGrade)
    {
        var parts = S(spellGrades?[index]).Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return 1;
        var part = parts[Math.Clamp(monsterGrade - 1, 0, parts.Length - 1)];
        return int.TryParse(part.Split(',')[0], out int g) && g > 0 ? g : 1;
    }

    sealed record Node(int Spell, int Grade, string Owner, int Depth, string? Via);
    sealed record StateEvent(int State, bool Add, string Trigger, int Duration, bool Self, string Owner, string Spell, string? Via);

    public async Task<string> JsonAsync(int bossId)
    {
        if (_cache.TryGetValue(bossId, out var hit)) return hit;

        var m = (await Data($"monsters?id={bossId}&$select[]=id&$select[]=name&$select[]=race&$select[]=subareas&$select[]=spells&$select[]=spellGrades" +
                            "&$select[]=grades&$select[]=achievements&$select[]=canMove&$select[]=canBePushed&$select[]=canTackle&$select[]=canSwitchPos" +
                            "&$select[]=canBeCarried&$select[]=soulCaptureForbidden&$select[]=canPlay&$select[]=isMiniBoss&$select[]=correspondingMiniBossId"))
                .OfType<JsonObject>().FirstOrDefault() ?? throw new InvalidDataException("boss introuvable");
        string bossName = Fr(m["name"]);
        int topGrade = Math.Max(1, (m["grades"] as JsonArray)?.Count ?? 1);

        // ---------- infos ----------
        var info = new JsonObject();
        // race, zones et succès ne dépendent pas les uns des autres ni des sorts : demandés en même temps
        // (avant : une requête après l'autre, ce qui allongeait l'ouverture de la section Infos)
        int race = I(m["race"]);
        var subIds = (m["subareas"] as JsonArray ?? new JsonArray()).Select(n => I(n)).Where(i => i > 0).Take(4).ToList();
        var achIds = (m["achievements"] as JsonArray ?? new JsonArray()).Select(n => I(n)).Where(i => i > 0).Take(12).ToList();
        var raceTask = race > 0 ? Data($"monster-races?id={race}&$select[]=name") : null;
        var zonesTask = subIds.Count > 0 ? Data($"subareas?{Ids("id", subIds)}&$select[]=id&$select[]=name") : null;
        var achTask = achIds.Count > 0 ? Data($"achievements?{Ids("id", achIds)}&$select[]=id&$select[]=name&$select[]=description&$limit=20") : null;
        if (raceTask != null) info["race"] = Fr((await raceTask).FirstOrDefault()?["name"]);
        if (zonesTask != null)
            info["zones"] = new JsonArray((await zonesTask).Select(s => (JsonNode?)Fr(s?["name"])).Where(s => S(s).Length > 0).ToArray());
        var traits = new JsonArray();
        void Trait(string key, bool expected, string text) { if (m[key] is JsonValue v && v.TryGetValue(out bool b) && b == expected) traits.Add(text); }
        Trait("canMove", false, "Ne se déplace pas");
        Trait("canBePushed", false, "Ne peut pas être poussé");
        Trait("canTackle", false, "Ne tacle pas");
        Trait("canSwitchPos", false, "Pas d'échange de place");
        Trait("canBeCarried", false, "Ne peut pas être porté");
        Trait("canPlay", false, "Ne joue pas son tour");
        Trait("soulCaptureForbidden", true, "Capture d'âme impossible");
        info["traits"] = traits;

        if (achTask != null)
        {
            var achs = await achTask;
            var chIds = new List<int>();
            foreach (var a in achs.OfType<JsonObject>())
                foreach (Match x in Regex.Matches(Fr(a["description"]), @"\[challenge,(\d+)\]"))
                    chIds.Add(int.Parse(x.Groups[1].Value));
            var challenges = new Dictionary<int, (string name, string desc)>();
            if (chIds.Count > 0)
                foreach (var c in (await Data($"challenges?{Ids("id", chIds.Distinct())}&$select[]=id&$select[]=name&$select[]=description&$limit=20")).OfType<JsonObject>())
                    challenges[I(c["id"])] = (Fr(c["name"]), Fr(c["description"]));
            var list = new JsonArray();
            foreach (var a in achs.OfType<JsonObject>().OrderBy(a => achIds.IndexOf(I(a["id"]))))
            {
                string desc = Fr(a["description"]);
                var ch = Regex.Match(desc, @"\[challenge,(\d+)\]");
                var row = new JsonObject { ["id"] = I(a["id"]), ["name"] = Fr(a["name"]) };
                if (ch.Success && challenges.TryGetValue(int.Parse(ch.Groups[1].Value), out var c))
                {
                    row["challenge"] = c.name;
                    row["rule"] = Regex.Replace(c.desc, @"\{\d+\}", "N").Trim();
                }
                list.Add(row);
            }
            info["achievements"] = list;
        }

        // ---------- graphe des sorts ----------
        var bossSpells = (m["spells"] as JsonArray ?? new JsonArray()).Select(n => I(n)).ToList();
        var sg = m["spellGrades"] as JsonArray;
        var queue = new List<Node>();
        for (int i = 0; i < bossSpells.Count; i++)
            if (bossSpells[i] > 0) queue.Add(new Node(bossSpells[i], SpellGrade(sg, i, topGrade), bossName, 0, null));

        var visited = new HashSet<(int, int)>();
        var nodes = new List<Node>();
        var summonsSeen = new HashSet<int>();
        var summonNames = new List<string>();
        while (queue.Count > 0 && nodes.Count < MaxSpells)
        {
            await LoadLevels(queue.Select(n => n.Spell));
            var next = new List<Node>();
            var summonsToLoad = new List<(int monster, int grade)>();
            foreach (var n in queue)
            {
                if (!visited.Add((n.Spell, n.Grade)) || nodes.Count >= MaxSpells) continue;
                nodes.Add(n);
                var lvl = Level(n.Spell, n.Grade);
                foreach (var e in (lvl?["effects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    int eid = I(e["effectId"]);
                    if (ChainEffects.Contains(eid) && n.Depth < 4)
                        next.Add(new Node(I(e["diceNum"]), Math.Max(1, I(e["diceSide"])), n.Owner, n.Depth + 1, n.Via ?? n.Spell.ToString()));
                    else if (SummonEffects.Contains(eid) && n.Owner == bossName && I(e["diceNum"]) > 0 && summonsSeen.Add(I(e["diceNum"])))
                        summonsToLoad.Add((I(e["diceNum"]), Math.Max(1, I(e["diceSide"]))));
                }
            }
            if (summonsToLoad.Count > 0)
            {
                var mons = await Data($"monsters?{Ids("id", summonsToLoad.Select(s => s.monster).Take(12))}&$select[]=id&$select[]=name&$select[]=spells&$select[]=spellGrades&$limit=20");
                foreach (var sm in mons.OfType<JsonObject>())
                {
                    string sname = Fr(sm["name"]);
                    if (sname.Length == 0) continue;
                    summonNames.Add(sname);
                    int g = summonsToLoad.First(s => s.monster == I(sm["id"])).grade;
                    var sp = (sm["spells"] as JsonArray ?? new JsonArray()).Select(x => I(x)).ToList();
                    for (int i = 0; i < sp.Count; i++)
                        if (sp[i] > 0) next.Add(new Node(sp[i], SpellGrade(sm["spellGrades"] as JsonArray, i, g), sname, 1, null));
                }
            }
            queue = next;
        }

        // ---------- états ajoutés / retirés ----------
        await LoadSpellText(nodes.Select(n => n.Spell).Concat(nodes.Where(n => n.Via != null && int.TryParse(n.Via, out _)).Select(n => int.Parse(n.Via!))));
        var events = new List<StateEvent>();
        foreach (var n in nodes)
        {
            var lvl = Level(n.Spell, n.Grade);
            foreach (var e in (lvl?["effects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                int eid = I(e["effectId"]);
                if (eid is not (950 or 951 or 952)) continue; // 952 : désactive l'état
                string mask = S(e["targetMask"]);
                bool self = mask.Split(',').All(t => t == "C");
                // le sort visible pour le joueur : celui d'où part la cascade, sinon le sort lui-même
                int shown = n.Via != null && int.TryParse(n.Via, out int v) ? v : n.Spell;
                string spellName = _spellText.TryGetValue(shown, out var t) ? t.name : "";
                events.Add(new StateEvent(I(e["value"]), eid == 950, S(e["triggers"]), I(e["duration"]), self, n.Owner, spellName, n.Via));
            }
        }

        var stateIds = events.Select(e => e.State).Where(i => i > 0).Distinct().Take(80).ToList();
        var states = new Dictionary<int, JsonObject>();
        foreach (var chunk in stateIds.Chunk(45))
            foreach (var s in (await Data($"spell-states?{Ids("id", chunk)}&$limit=50")).OfType<JsonObject>())
                states[I(s["id"])] = s;

        var mech = new JsonArray();
        foreach (int id in stateIds)
        {
            if (!states.TryGetValue(id, out var st)) continue;
            string name = Fr(st["name"]);
            if (name.Length == 0) continue;
            var flags = Flags(st);
            bool silent = B(st, "isSilent");
            var adds = events.Where(e => e.State == id && e.Add).ToList();
            var removes = events.Where(e => e.State == id && !e.Add).ToList();
            if (adds.Count == 0) continue;                                      // état seulement retiré : rien à montrer
            if (silent && flags.Count == 0) continue;                           // marqueur technique invisible en jeu
            // pas de description pour l'état : celle du sort qui le donne (ex. Kraken « modifie l'humeur… »)
            string sdesc = adds.Select(a => _spellText.Values.FirstOrDefault(t => t.name == a.Spell && t.desc.Length > 0).desc).FirstOrDefault(d => !string.IsNullOrEmpty(d)) ?? "";
            mech.Add(new JsonObject
            {
                ["id"] = id,
                ["name"] = name,
                ["desc"] = Fr(st["description"]),
                ["sdesc"] = sdesc,
                ["img"] = S(st["img"]),
                ["flags"] = new JsonArray(flags.Select(f => (JsonNode?)f).ToArray()),
                ["protect"] = B(st, "invulnerable") || B(st, "invulnerableMelee") || B(st, "invulnerableRange"),
                ["add"] = Events(adds),
                ["remove"] = Events(removes),
                ["turns"] = adds.Select(a => a.Duration).DefaultIfEmpty(0).Max(),
            });
        }

        // ---------- délock : ce qui enlève l'invulnérabilité ----------
        // 1) textes du jeu (descriptions d'états et de sorts) qui parlent d'invulnérabilité ou de résistances ;
        // 2) effets qui retirent un état d'invulnérabilité ou baissent des résistances.
        var protectIds = states.Where(kv => B(kv.Value, "invulnerable") || B(kv.Value, "invulnerableMelee") || B(kv.Value, "invulnerableRange")).Select(kv => kv.Key).ToHashSet();
        var clues = new JsonArray();
        var seenText = new HashSet<string>();
        void Clue(string kind, string src, string owner, string text)
        {
            // une phrase déjà affichée par une autre piste (ex. « Désactive l'état Invulnérable… » répétée sur Acte 1 à 5) n'est pas répétée
            var lines = Clean(text).Split('\n').Where(l => l.Trim().Length < 40 || !seenText.Contains(l.Trim())).ToList(); // phrases courtes (« Ce glyphe : ») gardées pour le contexte
            text = string.Join("\n", lines).Trim();
            if (text.Length == 0 || clues.Count >= 14) return;
            foreach (var l in lines) if (l.Trim().Length >= 40) seenText.Add(l.Trim());
            clues.Add(new JsonObject { ["kind"] = kind, ["src"] = src, ["owner"] = owner == bossName ? "" : owner, ["text"] = text });
        }
        // résistances du boss : à 100 % ou plus, il ne prend pas de dégâts dans cet élément (protection « par résistances »)
        string[] resKeys = { "reductionNeutral", "reductionEarth", "reductionFire", "reductionWater", "reductionAir" };
        int maxRes = (m["grades"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().SelectMany(g => resKeys.Select(k => I(g[k]))).DefaultIfEmpty(0).Max();

        foreach (var (id, st) in states)
        {
            string d = Fr(st["description"]);
            if (!UnlockWords.IsMatch(d)) continue;
            if (protectIds.Contains(id) && d.Length < 90) continue; // « Immunise la cible contre les dommages. » : déjà dans la carte de l'état
            Clue("état", Fr(st["name"]), events.FirstOrDefault(e => e.State == id)?.Owner ?? "", d);
        }
        foreach (var n in nodes)
            if (_spellText.TryGetValue(n.Spell, out var t) && UnlockWords.IsMatch(t.desc))
                Clue("sort", t.name, n.Owner, t.desc);

        var allEffects = nodes.SelectMany(n => (Level(n.Spell, n.Grade)?["effects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(e => (n, e))).ToList();
        await _text.PrepareAsync(allEffects.Select(x => x.e));
        foreach (var (n, e) in allEffects)
        {
            int eid = I(e["effectId"]);
            string line = _text.Render(e);
            if (line.Length == 0) continue;
            // retrait / désactivation d'un état d'invulnérabilité
            bool unlock = eid is 951 or 952 && protectIds.Contains(I(e["value"]));
            // grosse baisse de résistance élémentaire sur un boss protégé par ses résistances
            // (les petites baisses de -10 à -50 % sont des malus que le boss met aux joueurs)
            var rm = Regex.Match(line, @"(?:^|: )-(\d+)% Résistance(?! Poussée)");
            if (!unlock && maxRes >= 100 && rm.Success && int.Parse(rm.Groups[1].Value) >= 100) unlock = true;
            if (!unlock) continue;
            int shown = n.Via != null && int.TryParse(n.Via, out int v) ? v : n.Spell;
            Clue("effet", _spellText.TryGetValue(shown, out var t) ? t.name : "", n.Owner, line);
        }

        var result = new JsonObject
        {
            ["id"] = bossId,
            ["info"] = info,
            ["summons"] = new JsonArray(summonNames.Distinct().Select(s => (JsonNode?)s).ToArray()),
            ["mech"] = mech,
            ["clues"] = clues,
            // invulnérabilité citée dans les textes du jeu sans état visible dans ses sorts (ex. Maître des Pantins)
            ["textProtect"] = clues.Any(c => c!["kind"]!.GetValue<string>() != "effet" && Regex.IsMatch(c["text"]!.GetValue<string>(), "invuln", RegexOptions.IgnoreCase)),
            ["scanned"] = nodes.Count,
        };
        return _cache[bossId] = result.ToJsonString();
    }

    static readonly Regex UnlockWords = new(@"invuln|vulnérab|résistances?(?! poussée)|immunis|délock|déverrouill|sensible aux|insensible", RegexOptions.IgnoreCase);

    /// Texte du jeu sans balises (<sprite name="terre"> → rien), espaces et puces normalisés.
    static string Clean(string s)
    {
        s = Regex.Replace(s ?? "", @"<[^>]*>", "");
        s = Regex.Replace(s, @"\{[^}]*\}", "");
        s = Regex.Replace(s, @"[ \t ]+", " ");
        s = Regex.Replace(s, @" *\n *", "\n");
        return Regex.Replace(s, @"\n{3,}", "\n\n").Trim();
    }

    static bool B(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out bool b) && b;

    /// Contraintes de combat portées par un état, en clair.
    static List<string> Flags(JsonObject st)
    {
        var f = new List<string>();
        if (B(st, "invulnerable")) f.Add("Invulnérable");
        if (B(st, "invulnerableMelee")) f.Add("Invulnérable au corps à corps");
        if (B(st, "invulnerableRange")) f.Add("Invulnérable à distance");
        if (B(st, "cantDealDamage")) f.Add("Ne peut pas infliger de dégâts");
        if (B(st, "preventsFight")) f.Add("Ne peut pas combattre");
        if (B(st, "preventsSpellCast")) f.Add("Ne peut pas lancer de sorts");
        if (B(st, "cantBeMoved")) f.Add("Indéplaçable");
        if (B(st, "cantBePushed")) f.Add("Ne peut pas être poussé");
        if (B(st, "incurable")) f.Add("Insoignable");
        if (B(st, "cantSwitchPosition")) f.Add("Pas d'échange de place");
        if (B(st, "cantTackle")) f.Add("Ne tacle pas");
        if (B(st, "cantBeTackled")) f.Add("Intaclable");
        return f;
    }

    static JsonArray Events(IEnumerable<StateEvent> list)
    {
        var a = new JsonArray();
        // un même sort qui retire l'état sur plusieurs déclencheurs → une seule ligne, déclencheurs fusionnés
        foreach (var g in list.GroupBy(e => (e.Owner, e.Spell, e.Self)).Take(10))
            a.Add(new JsonObject
            {
                ["owner"] = g.Key.Owner, ["spell"] = g.Key.Spell, ["self"] = g.Key.Self,
                ["when"] = Trigger(g.SelectMany(e => e.Trigger.Split('|', StringSplitOptions.RemoveEmptyEntries))),
            });
        return a;
    }

    static readonly (string code, string elem)[] DamageElems = { ("DN", "Neutre"), ("DE", "Terre"), ("DF", "Feu"), ("DW", "Eau"), ("DA", "Air") };

    static string OrList(IList<string> l) => l.Count <= 1 ? string.Join("", l) : string.Join(", ", l.Take(l.Count - 1)) + " ou " + l[^1];

    /// Déclencheurs d'effets (codes du jeu) en clair. Codes inconnus : rien (le sort reste indiqué).
    internal static string Trigger(IEnumerable<string> codes)
    {
        var set = codes.ToHashSet();
        var parts = new List<string>();
        var elems = DamageElems.Where(d => set.Contains(d.code)).Select(d => d.elem).ToList();
        if (set.Contains("D")) parts.Add("quand il subit des dégâts");
        else if (elems.Count == 5) parts.Add("quand il subit des dégâts (tout élément)");
        else if (elems.Count > 0) parts.Add("quand il subit des dégâts " + OrList(elems));
        foreach (var c in set)
        {
            string t = c switch
            {
                "DM" => "quand il subit des dégâts au corps à corps",
                "DR" => "quand il subit des dégâts à distance",
                "PD" => "quand il subit des dommages de poussée",
                "TB" => "au début de son tour",
                "TE" => "à la fin de son tour",
                "X" => "à sa mort",
                "H" => "quand il est soigné",
                "APA" => "quand il perd des PA",
                "MPA" => "quand il perd des PM",
                _ => "",
            };
            if (t.Length > 0 && !parts.Contains(t)) parts.Add(t);
        }
        return OrList(parts);
    }
}
