using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Chasse au trésor : indices demandés à l'API publique de dofusdb.fr (celle de son outil « Chasse au trésor »),
/// une requête par direction, espacées d'au moins 1,5 s ; les réponses sont gardées sur le PC sans limite : une base qui grandit avec les chasses jouées,
/// consultable hors ligne. Une réponse de plus de 30 jours est redemandée (indices déplacés par une mise à jour du jeu), l'ancienne sert si le site ne répond pas.
public sealed class TreasureStore
{
    const string Api = "https://api.dofusdb.fr/treasure-hunt";
    const int MaxDistance = 10; // comme en jeu : un indice est à 10 maps au plus
    static readonly TimeSpan MinGap = TimeSpan.FromSeconds(1.5);
    static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    static readonly Dictionary<string, int> Directions = new() { ["right"] = 0, ["bottom"] = 2, ["left"] = 4, ["top"] = 6 };
    static readonly HttpClient Http = CreateHttp();

    readonly SemaphoreSlim _gate = new(1, 1);
    readonly record struct Entry(DateTime At, string Json);
    readonly Dictionary<string, Entry> _cache;
    readonly string _cachePath;
    DateTime _last = DateTime.MinValue;

    public TreasureStore()
    {
        string dir = Path.Combine(AppPaths.Dir, "outils");
        Directory.CreateDirectory(dir);
        _cachePath = Path.Combine(dir, "chasse-dofusdb.json");
        foreach (var old in new[] { "chasse-noms.json", "chasse-indices.json" }) // caches de l'ancienne chasse (dofus-map), plus lus
            try { File.Delete(Path.Combine(dir, old)); } catch { }
        try { _cache = File.Exists(_cachePath) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_cachePath)) ?? new() : new(); }
        catch { _cache = new(); }
    }

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft/" + Updater.Short);
        return h;
    }

    /// Indices dans une direction depuis une position : {"hints":[{name,x,y,d,i}]}, la map la plus proche de chaque indice.
    public async Task<string> HintsJsonAsync(int x, int y, string dir)
    {
        if (!Directions.TryGetValue(dir, out int code)) throw new ArgumentException("direction inconnue");
        if (Math.Abs(x) > 999 || Math.Abs(y) > 999) throw new ArgumentException("position hors limites");
        string url = $"{Api}?x={x}&y={y}&direction={code}&$limit=50&lang=fr";

        await _gate.WaitAsync();
        try
        {
            bool known = _cache.TryGetValue(url, out var hit);
            if (known && DateTime.UtcNow - hit.At < MaxAge) return hit.Json;
            TimeSpan wait = MinGap - (DateTime.UtcNow - _last);
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            string json;
            try
            {
                string body = await Http.GetStringAsync(url);
                json = ToHints(body); // réponse invalide : exception, rien n'est gardé
            }
            catch when (known) { return hit.Json; } // hors ligne ou site en panne : l'ancienne réponse vaut mieux que rien
            finally { _last = DateTime.UtcNow; }
            _cache[url] = new Entry(DateTime.UtcNow, json);
            File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache));
            return json;
        }
        finally { _gate.Release(); }
    }

    /// Réponse de dofusdb (maps avec leurs indices) → un indice par nom, à sa map la plus proche.
    internal static string ToHints(string body)
    {
        var maps = JsonNode.Parse(body)!["data"]!.AsArray()
            .Select(m => m!).OrderBy(m => (int)m["distance"]!);
        var seen = new HashSet<string>();
        var hints = new JsonArray();
        foreach (var m in maps)
        {
            int d = (int)m["distance"]!;
            if (d > MaxDistance) break;
            foreach (var p in m["pois"]!.AsArray())
            {
                string name = (string?)p!["name"]?["fr"] ?? "";
                if (name.Length > 0 && seen.Add(name))
                    hints.Add(new JsonObject { ["name"] = name, ["x"] = (int)m["posX"]!, ["y"] = (int)m["posY"]!, ["d"] = d, ["i"] = (long)m["id"]! });
            }
        }
        return new JsonObject { ["hints"] = hints }.ToJsonString();
    }
}
