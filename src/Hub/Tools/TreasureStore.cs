using System.Text.Json;
using System.Text.RegularExpressions;

namespace DofusTurnFocus.Hub;

/// Chasse au trésor : liste locale (indices-positions.csv, relevée dans les fichiers du jeu), et en secours
/// l'outil public de dofus-map.com : une requête par action, espacées d'au moins 1,5 s, gardées sur le PC.
public sealed class TreasureStore
{
    // position → indices présents ; chargé à la première recherche
    static readonly Lazy<ILookup<(int, int), (string Name, bool Probable)>> Local = new(() =>
    {
        using var csv = new StreamReader(typeof(TreasureStore).Assembly.GetManifestResourceStream("indices-positions.csv")!);
        return csv.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Skip(1).Select(l => l.Split(';')) // nom;x;y;mapId;reconnaissance
            .ToLookup(c => (int.Parse(c[1]), int.Parse(c[2])), c => (c[0], c[4] == "probable"));
    });

    /// Indices de la liste locale dans une direction : première map de chacun, à 10 maps au plus (comme en jeu).
    public static string LocalJson(int x, int y, string dir)
    {
        (int dx, int dy) = dir switch { "top" => (0, -1), "bottom" => (0, 1), "left" => (-1, 0), "right" => (1, 0), _ => throw new ArgumentException("direction inconnue") };
        if (Math.Abs(x) > 999 || Math.Abs(y) > 999) throw new ArgumentException("position hors limites");
        var seen = new HashSet<string>();
        var hints = new List<object>();
        for (int d = 1; d <= 10; d++)
            foreach (var (name, probable) in Local.Value[(x + dx * d, y + dy * d)])
                if (seen.Add(name)) hints.Add(new { name, p = probable, x = x + dx * d, y = y + dy * d, d });
        return JsonSerializer.Serialize(new { local = true, hints });
    }

    const string Base = "https://dofus-map.com/huntTool/";
    const string Page = "https://dofus-map.com/hunt";
    static readonly TimeSpan MinGap = TimeSpan.FromSeconds(1.5);
    static readonly TimeSpan NamesAge = TimeSpan.FromDays(30);
    static readonly HashSet<string> Directions = new() { "top", "right", "left", "bottom" };
    static readonly HttpClient Http = CreateHttp();

    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Dictionary<string, string> _cache;
    readonly string _namesPath;
    readonly string _cachePath;
    const int MaxEntries = 2000;
    DateTime _last = DateTime.MinValue;
    string? _names;

    public TreasureStore()
    {
        string dir = Path.Combine(AppPaths.Dir, "outils");
        Directory.CreateDirectory(dir);
        _namesPath = Path.Combine(dir, "chasse-noms.json");
        _cachePath = Path.Combine(dir, "chasse-indices.json");
        // indices déjà cherchés : gardés sur le PC, ils restent consultables hors ligne
        try { _cache = File.Exists(_cachePath) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_cachePath)) ?? new() : new(); }
        catch { _cache = new(); }
    }

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft/" + Updater.Short);
        return h;
    }

    /// Indices autour d'une position et d'une direction (ou d'une étape précédente : mapId). Texte JSON tel que le site le renvoie.
    public async Task<string> HintsJsonAsync(int x, int y, string dir, int? mapId)
    {
        if (!Directions.Contains(dir)) throw new ArgumentException("direction inconnue");
        if (mapId is null && (Math.Abs(x) > 999 || Math.Abs(y) > 999)) throw new ArgumentException("position hors limites");
        if (mapId is not null && mapId <= 0) throw new ArgumentException("étape inconnue");

        string query = mapId is int id
            ? $"mapId={id}&direction={dir}&world=0&language=fr"
            : $"x={x}&y={y}&direction={dir}&world=0&language=fr";
        string url = Base + "getData.php?" + query;

        await _gate.WaitAsync();
        try
        {
            if (_cache.TryGetValue(url, out var hit)) return hit;
            TimeSpan wait = MinGap - (DateTime.UtcNow - _last);
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            string body = await Http.GetStringAsync(url);
            _last = DateTime.UtcNow;
            using (JsonDocument.Parse(body)) { } // réponse invalide : exception, rien n'est gardé
            if (_cache.Count >= MaxEntries) _cache.Remove(_cache.Keys.First()); // le plus ancien part
            _cache[url] = body;
            File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache));
            return body;
        }
        finally { _gate.Release(); }
    }

    /// Noms des indices (identifiant → texte français), lus une fois sur la page et gardés 30 jours.
    public async Task<string> NamesJsonAsync()
    {
        if (_names != null) return _names;
        if (File.Exists(_namesPath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(_namesPath) < NamesAge)
            return _names = File.ReadAllText(_namesPath);

        string html;
        try { html = await Http.GetStringAsync(Page); }
        catch when (File.Exists(_namesPath)) { return _names = File.ReadAllText(_namesPath); } // hors ligne : le vieux fichier sert
        Match m = Regex.Match(html, @"var text = (\{.+?\});", RegexOptions.Singleline);
        if (!m.Success) throw new InvalidOperationException("noms des indices introuvables sur la page");
        using (JsonDocument.Parse(m.Groups[1].Value)) { }
        File.WriteAllText(_namesPath, m.Groups[1].Value);
        return _names = m.Groups[1].Value;
    }
}
