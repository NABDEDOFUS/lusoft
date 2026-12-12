using System.Text.Json;
using System.Text.RegularExpressions;

namespace DofusTurnFocus.Hub;

/// Chasse au trésor : indices de l'outil public de dofus-map.com (sans connexion ni protection anti-bot).
/// Une requête par action de l'utilisateur, espacées d'au moins 1,5 s, et mises en cache en mémoire.
public sealed class TreasureStore
{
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
