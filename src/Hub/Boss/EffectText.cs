using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DofusTurnFocus.Hub;

/// Texte des effets de sorts, comme dans le jeu : modèles de l'API (« #1{{~1~2 à }}#2 dommages Air »)
/// remplis avec les valeurs de l'effet, les noms d'états, de monstres invoqués et de sorts lancés.
public sealed class EffectText
{
    const string Api = "https://api.dofusdb.fr";
    readonly HttpClient _http;
    readonly Dictionary<int, string> _tpl = new();
    readonly Dictionary<int, string> _states = new();
    readonly Dictionary<int, string> _monsters = new();
    readonly Dictionary<int, string> _spells = new();

    static readonly int[] StateEffects = { 950, 951, 952 };
    static readonly int[] SummonEffects = { 181, 405, 1008, 1011, 2796 };
    static readonly int[] SpellByNum = { 281, 282, 283, 284, 285, 287, 288, 289, 292, 293, 294, 792, 1160, 2160, 1017, 1018, 1019, 2792, 2794, 400, 401, 402, 1091, 1165, 2022, 1045, 1036, 286, 290, 291 };

    public EffectText(HttpClient http) => _http = http;

    /// « #1 : … » désigne un sort par son identifiant, quel que soit l'effet.
    bool BySpell(int id) => SpellByNum.Contains(id) || (_tpl.TryGetValue(id, out var t) && t.StartsWith("#1 :"));

    static int I(JsonNode? n) => GuideStore.Int(n);

    async Task<JsonArray> Data(string query) =>
        JsonNode.Parse(await _http.GetStringAsync($"{Api}/{query}"))?["data"] as JsonArray ?? new JsonArray();

    async Task Fill(Dictionary<int, string> into, IEnumerable<int> ids, string path, Func<JsonObject, string> name)
    {
        var need = ids.Where(i => i > 0 && !into.ContainsKey(i)).Distinct().Take(300).ToList();
        foreach (var chunk in need.Chunk(45))
        {
            foreach (int id in chunk) into[id] = "";
            string q = string.Join("&", chunk.Select(i => $"id[$in][]={i}"));
            foreach (var o in (await Data($"{path}?{q}&$limit=50")).OfType<JsonObject>())
                into[I(o["id"])] = name(o);
        }
    }

    /// Charge les modèles et les noms nécessaires pour ces effets (une requête par type et par paquet de 45).
    public async Task PrepareAsync(IEnumerable<JsonObject> effects)
    {
        var list = effects.ToList();
        await Fill(_tpl, list.Select(e => I(e["effectId"])), "effects", o => GuideStore.Str(o["description"]?["fr"]));
        await Fill(_states, list.Where(e => StateEffects.Contains(I(e["effectId"]))).Select(e => I(e["value"])), "spell-states", o => GuideStore.Str(o["name"]?["fr"]));
        await Fill(_monsters, list.Where(e => SummonEffects.Contains(I(e["effectId"]))).Select(e => I(e["diceNum"])), "monsters", o => GuideStore.Str(o["name"]?["fr"]));
        await Fill(_spells, list.Where(e => BySpell(I(e["effectId"]))).Select(e => I(e["diceNum"]))
                                 .Concat(list.Where(e => I(e["effectId"]) == 406).Select(e => I(e["value"]))), "spells", o => GuideStore.Str(o["name"]?["fr"]));
    }

    static readonly Regex Cond = new(@"\{\{((?:~.)+)([^}]*)\}\}");
    static readonly Regex Tag = new(@"<[^>]*>");
    static readonly Regex Link = new(@"\{\{\w+,[^{}]*?::([^{}]*)\}\}"); // {{spell,id,grade::Nom}}

    /// Une ligne lisible, ou "" si l'effet n'a pas de texte (effets techniques invisibles en jeu).
    public string Render(JsonObject e)
    {
        int id = I(e["effectId"]);
        if (!_tpl.TryGetValue(id, out var tpl) || tpl.Length == 0) return "";
        int n1 = I(e["diceNum"]), n2 = I(e["diceSide"]), n3 = I(e["value"]);
        string p1 = n1 == 0 ? "" : n1.ToString(), p2 = n2 == 0 ? "" : n2.ToString(), p3 = n3 == 0 ? "" : n3.ToString();
        if (StateEffects.Contains(id) && _states.TryGetValue(n3, out var st) && st.Length > 0) p3 = st;
        if (SummonEffects.Contains(id) && _monsters.TryGetValue(n1, out var mo) && mo.Length > 0) { p1 = mo; p2 = ""; }
        if (BySpell(id) && _spells.TryGetValue(n1, out var sp) && sp.Length > 0) { p1 = sp; p2 = ""; }
        if (id == 406 && _spells.TryGetValue(n3, out var sp3) && sp3.Length > 0) { p2 = sp3; p3 = sp3; }

        string text = Cond.Replace(tpl, m =>
        {
            string flags = m.Groups[1].Value;
            bool ok = true;
            for (int i = 1; i < flags.Length; i += 2)
                ok &= flags[i] switch
                {
                    '1' => p1.Length > 0, '2' => p2.Length > 0, '3' => p3.Length > 0,
                    'p' => Math.Max(n1, n2) > 1, 's' => Math.Max(n1, n2) <= 1, 'z' => Math.Max(n1, n2) == 0,
                    _ => true,
                };
            return ok ? m.Groups[2].Value : "";
        });
        text = Link.Replace(text.Replace("#1", p1).Replace("#2", p2).Replace("#3", p3), "$1"); // les noms d'états contiennent des liens
        text = Regex.Replace(Tag.Replace(text, ""), @"\s+", " ").Trim().Trim(':').Trim();
        if (text.Length == 0) return "";

        var sb = new StringBuilder(text);
        int dur = I(e["duration"]);
        if (dur > 0) sb.Append($" ({dur} tour{(dur > 1 ? "s" : "")})");
        string when = BossMechanics.Trigger(GuideStore.Str(e["triggers"]).Split('|', StringSplitOptions.RemoveEmptyEntries));
        if (when.Length > 0) sb.Insert(0, char.ToUpper(when[0]) + when[1..] + " : ");
        return sb.ToString();
    }
}
