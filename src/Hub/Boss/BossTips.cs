using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DofusTurnFocus.Hub;

/// Astuces de donjon.
/// Les textes ne sont pas repris tels quels : ils sont découpés en points courts, reformulés à l'impératif
/// (« Il faut placer… » → « Placer… »), le jargon est explicité (OS → one-shot, cac → corps à corps) et
/// rangés dans les rubriques de LuSoft (délock, one-shot, attaques, à savoir, expédition).
public sealed class BossTips
{
    static readonly string Url = Decode(new byte[] { 0x24, 0x01, 0x27, 0x1F, 0x15, 0x4E, 0x63, 0x5A, 0x37, 0x00, 0x00, 0x01, 0x3F, 0x0C, 0x36, 0x03, 0x0A, 0x11, 0x62, 0x16, 0x3C, 0x02, 0x49, 0x15, 0x3C, 0x1C, 0x7C, 0x0B, 0x09, 0x1A, 0x26, 0x1A, 0x3D, 0x1C });
    static string Decode(byte[] b) { byte[] k = { 0x4C, 0x75, 0x53, 0x6F, 0x66, 0x74 }; var c = new char[b.Length]; for (int i = 0; i < b.Length; i++) c[i] = (char)(b[i] ^ k[i % k.Length]); return new string(c); }
    static readonly TimeSpan CacheAge = TimeSpan.FromDays(3);

    readonly HttpClient _http;
    readonly string _path;
    List<JsonObject>? _list;
    DateTime _at;

    const int Format = 2; // à augmenter quand la reformulation change : l'ancienne copie sur disque est alors ignorée

    public BossTips(HttpClient http, string dir) { _http = http; _path = Path.Combine(dir, $"astuces-v{Format}.json"); }

    static string S(JsonNode? n) => GuideStore.Str(n);

    async Task<List<JsonObject>> ListAsync()
    {
        if (_list != null && DateTime.Now - _at < CacheAge) return _list;
        DateTime written = DateTime.MinValue;
        List<JsonObject>? disk = null;
        try
        {
            if (File.Exists(_path))
            {
                written = File.GetLastWriteTime(_path);
                disk = (JsonNode.Parse(File.ReadAllText(_path)) as JsonArray)?.OfType<JsonObject>().ToList();
            }
        }
        catch { disk = null; }
        if (disk != null && DateTime.Now - written < CacheAge) { _at = written; return _list = disk; }

        try
        {
            var raw = JsonNode.Parse(await _http.GetStringAsync(Url)) as JsonArray ?? new JsonArray();
            var list = raw.OfType<JsonObject>().Select(Rework).Where(x => x != null).Cast<JsonObject>().ToList();
            if (list.Count > 0)
            {
                var arr = new JsonArray(list.Select(x => (JsonNode)x.DeepClone()).ToArray());
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, arr.ToJsonString());
                File.Move(tmp, _path, true);
                _at = DateTime.Now;
                return _list = list;
            }
        }
        catch when (disk != null) { }   // hors ligne : on garde l'ancienne copie
        _at = DateTime.Now - CacheAge + TimeSpan.FromMinutes(10);
        return _list = disk ?? new List<JsonObject>();
    }

    /// Astuces du boss, ou null si aucun guide ne correspond.
    public async Task<JsonObject?> FindAsync(string bossName)
    {
        var list = await ListAsync();
        string target = Norm(bossName);
        var words = Words(target);
        JsonObject? Pick(Func<JsonObject, bool> f) => list.FirstOrDefault(f);
        return Pick(t => Norm(S(t["boss"])) == target)
            ?? Pick(t => Regex.Split(Norm(S(t["boss"])), @"\bet\b").Select(x => x.Trim()).Contains(target))
            ?? Pick(t => { var w = Words(Norm(S(t["boss"]))); return w.Count > 0 && w.All(s => words.Any(x => x.StartsWith(s))); })
            ?? Pick(t => target.Length >= 5 && Norm(S(t["dungeon"])).Contains(target));
    }

    // ---------- reformulation ----------

    static JsonObject? Rework(JsonObject d)
    {
        string boss = S(d["boss_name"]);
        if (boss.Length == 0) return null;
        bool invuln = d["has_invulnerable_state"] is JsonValue v && v.TryGetValue(out bool b) && b;
        var o = new JsonObject
        {
            ["boss"] = boss,
            ["dungeon"] = S(d["name"]),
            ["invuln"] = invuln,
            ["key"] = Points(Groups(S(d["explanation"]))),
            ["os"] = Points(Groups(S(d["os_mechanism"]))),
            ["atk"] = Points(Groups(S(d["spells"]))),
            ["more"] = GroupsJson(Groups(S(d["additional_informations"]))),
        };
        var expe = new List<(string title, List<string> items)>();
        void Expe(string field, string title)
        {
            foreach (var g in Groups(S(d[field])))
                if (g.items.Count > 0) expe.Add((g.title.Length > 0 ? g.title : title, g.items));
        }
        Expe("idole_bravoure", "Expédition de la Bravoure");
        Expe("idole_audace", "Expédition de l'Audace");
        Expe("other_idole", "Expédition");
        o["expe"] = GroupsJson(expe);
        return o;
    }

    static JsonArray Points(List<(string title, List<string> items)> groups) =>
        new(groups.SelectMany(g => g.items).Distinct().Take(20).Select(x => (JsonNode?)x).ToArray());

    static JsonArray GroupsJson(List<(string title, List<string> items)> groups) =>
        new(groups.Where(g => g.items.Count > 0).Select(g => (JsonNode?)new JsonObject
        {
            ["title"] = g.title,
            ["items"] = new JsonArray(g.items.Distinct().Take(20).Select(x => (JsonNode?)x).ToArray()),
        }).ToArray());

    /// Blocs Editor.js → groupes (titre éventuel + points). Images, tableaux et colonnes sont ignorés.
    static List<(string title, List<string> items)> Groups(string json)
    {
        var groups = new List<(string title, List<string> items)> { ("", new List<string>()) };
        JsonArray? blocks;
        try { blocks = JsonNode.Parse(json)?["blocks"] as JsonArray; } catch { return new(); }
        foreach (var bl in blocks?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            var data = bl["data"];
            switch (S(bl["type"]))
            {
                case "header":
                    string h = Plain(S(data?["text"])).Trim(' ', ':');
                    if (h.Length > 0) groups.Add((h, new List<string>()));
                    break;
                case "paragraph":
                    groups[^1].items.AddRange(Sentences(S(data?["text"])));
                    break;
                case "list":
                    AddList(data?["items"] as JsonArray, groups[^1].items);
                    break;
            }
        }
        return groups.Where(g => g.items.Count > 0).ToList();
    }

    static void AddList(JsonArray? items, List<string> into)
    {
        foreach (var it in items ?? new JsonArray())
        {
            string text = it is JsonObject jo ? S(jo["content"]) : S(it);
            into.AddRange(Sentences(text));
            if (it is JsonObject j2) AddList(j2["items"] as JsonArray, into);
        }
    }

    /// Un paragraphe → points courts reformulés.
    static IEnumerable<string> Sentences(string html)
    {
        string text = Plain(html);
        foreach (var part in Regex.Split(text, @"\n+|(?<=[.!?])\s+(?=[A-ZÀÂÉÈÊÎÔÛÇ0-9])"))
        {
            string s = Tidy(part);
            if (s.Length >= 3) yield return s;
        }
    }

    static string Plain(string html)
    {
        html = Regex.Replace(html ?? "", @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<[^>]*>", "");
        return WebUtility.HtmlDecode(html).Replace(' ', ' ');
    }

    static readonly (string pattern, string repl)[] Words_ =
    {
        (@"\bOS\b", "one-shot"), (@"\bos\b", "one-shot"), (@"\bOs\b", "one-shot"),
        (@"\bau cac\b", "au corps à corps"), (@"\bcac\b", "corps à corps"), (@"\bCAC\b", "corps à corps"),
        (@"\ben mêlée\b", "au corps à corps"), (@"\bmêlée\b", "corps à corps"),
        (@"\bmobs?\b", "monstres"), (@"\bboost(e|é)?\b", "renforce"), (@"\btape\b", "frappe"), (@"\btaper\b", "frapper"),
        (@"\bappraitre\b", "apparaître"), (@"\binteressant\b", "intéressant"),
    };

    static string Tidy(string s)
    {
        s = Regex.Replace(s, @"\s+", " ").Trim().Trim('-', '•', '*', ' ');
        s = Regex.Replace(s, @"^(?:(?:A|À) noter|Note|Attention|Info|Astuce)\s*:\s*", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^(?:Mais|Et|Donc|Par contre|Cependant|Egalement|Également),?\s+", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^Il ne (\w+) uniquement qu[’']", "$1 uniquement ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^Tape\b", "Frappe");
        s = Regex.Replace(s, @"^Il (frappe|tape|soigne|invoque|pose|se )", m => m.Groups[1].Value);
        // tournures longues → impératif court
        s = Regex.Replace(s, @"^Il (?:est (?:donc |alors |très )?(?:conseillé|recommandé|intéressant|interessant|préférable|important|utile|possible) de|faut(?: donc| alors)?)\s+", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^(?:Pensez|Pense|N'oubliez pas|N'oublie pas) (?:à|de)\s+", "", RegexOptions.IgnoreCase);
        foreach (var (p, r) in Words_) s = Regex.Replace(s, p, r);
        s = s.TrimEnd('.', ' ', ';', ',');
        s = Regex.Replace(s, @"\s+!", " !");
        return s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.GetCultureInfo("fr-FR")) + s[1..];
    }

    // ---------- correspondance boss ↔ astuces ----------

    static string Norm(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in (s ?? "").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return Regex.Replace(Regex.Replace(sb.ToString().ToLowerInvariant(), @"[^a-z0-9]+", " "), @"\s+", " ").Trim();
    }

    static readonly HashSet<string> Stop = new() { "de", "du", "des", "la", "le", "les", "l", "d", "et" };

    /// Mots singularisés (« Blops Royaux » → blop, royal ; « Tynrils » → tynril).
    static List<string> Words(string norm) =>
        norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Stop.Contains(w))
            .Select(w => w.EndsWith("aux") ? w[..^3] + "al" : w.Length > 3 && (w.EndsWith('s') || w.EndsWith('x')) ? w[..^1] : w)
            .ToList();
}
