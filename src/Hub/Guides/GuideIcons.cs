using System.Net.Http;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// <summary>id de guide -> image d'arbre (node_image), fournie par l'API v2 de Ganymède ; gardée dans guide-icons.json.</summary>
static class GuideIcons
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    static string File_ => Path.Combine(AppPaths.Dir, "guide-icons.json");

    public static JsonObject Cached()
    {
        try { return File.Exists(File_) ? JsonNode.Parse(File.ReadAllText(File_)) as JsonObject ?? new() : new(); } catch { return new(); }
    }

    /// Table complétée par l'API (null hors ligne ou sans nouveauté).
    public static async Task<JsonObject?> FetchAsync()
    {
        try
        {
            var arr = JsonNode.Parse(await Http.GetStringAsync("https://ganymede-app.com/api/v2/guides")) as JsonArray ?? new();
            var all = Cached();
            foreach (var g in arr.OfType<JsonObject>())
                if (g["id"] is { } id && g["node_image"]?.GetValue<string>() is { Length: > 0 } img && img.StartsWith("https://")) all[id.ToString()] = img;
            File.WriteAllText(File_, all.ToJsonString());
            return all;
        }
        catch { return null; }
    }
}
