using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DofusTurnFocus.Hub;

/// Images des pages Guides et Boss gardées sur le disque : une image vue (ou préchargée) une fois
/// s'affiche ensuite sans connexion. Les pages ne chargent rien elles-mêmes : chaque image passe par ici.
public static class ImageCache
{
    static readonly string Dir = Path.Combine(AppPaths.Dir, "images");
    static readonly HttpClient Http = CreateHttp();
    const int MaxBytes = 6 * 1024 * 1024;
    static readonly Regex UrlRx = new(@"https://[^\s""'<>\\()]+?\.(?:png|jpe?g|gif|webp)(?:\?[^\s""'<>\\()]*)?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft/" + Updater.Short);
        return h;
    }

    static string PathOf(string url)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();
        return Path.Combine(Dir, hash[..2], hash + ".img");
    }

    public static bool Has(string url) => File.Exists(PathOf(url));

    /// Type d'image reconnu à ses premiers octets (rien d'autre n'est gardé ni servi).
    public static string? TypeOf(byte[] b)
    {
        if (b.Length < 12) return null;
        if (b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G') return "image/png";
        if (b[0] == 0xFF && b[1] == 0xD8) return "image/jpeg";
        if (b[0] == 'G' && b[1] == 'I' && b[2] == 'F') return "image/gif";
        if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
        return null;
    }

    /// Image depuis le disque, sinon téléchargée (puis gardée). Null si introuvable (hors ligne et jamais vue).
    public static async Task<(byte[] data, string type)?> GetAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        string path = PathOf(url);
        try
        {
            if (File.Exists(path))
            {
                var disk = await File.ReadAllBytesAsync(path, ct);
                if (TypeOf(disk) is { } t) return (disk, t);
            }
        }
        catch { }
        try
        {
            using var resp = await Http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > MaxBytes) return null;
            // lu par morceaux : sans taille annoncée, un fichier énorme est coupé à 6 Mo au lieu d'être chargé en entier
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            for (int n; (n = await src.ReadAsync(buf, ct)) > 0;)
            {
                if (ms.Length + n > MaxBytes) return null;
                ms.Write(buf, 0, n);
            }
            var data = ms.ToArray();
            if (TypeOf(data) is not { } type) return null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path + ".tmp", data, ct);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch { }
            return (data, type);
        }
        catch { return null; }
    }

    /// Adresses d'images trouvées dans un texte (guide, fiche de boss…).
    public static IEnumerable<string> FindUrls(string text) => UrlRx.Matches(text).Select(m => m.Value).Distinct();

    /// Gros lot (icônes de tous les objets) : 4 à la fois. Arrêt après 25 échecs de suite (hors ligne ou
    /// serveur qui refuse) ; le reste sera repris au prochain lancement.
    public static async Task<int> PrefetchManyAsync(IEnumerable<string> urls)
    {
        int added = 0, failed = 0;
        using var stop = new CancellationTokenSource();
        try
        {
            await Parallel.ForEachAsync(urls.Distinct().Where(u => !Has(u)),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop.Token }, async (url, ct) =>
                {
                    if (await GetAsync(url, ct) != null) { Interlocked.Increment(ref added); Interlocked.Exchange(ref failed, 0); }
                    else if (Interlocked.Increment(ref failed) >= 25) stop.Cancel();
                });
        }
        catch (OperationCanceledException) { }
        return added;
    }

    /// Télécharge en arrière-plan les images pas encore sur le disque, une à une. Rend le nombre d'images ajoutées.
    public static async Task<int> PrefetchAsync(IEnumerable<string> urls, CancellationToken ct = default)
    {
        int added = 0, failed = 0;
        foreach (var url in urls.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            if (Has(url)) continue;
            if (await GetAsync(url, ct) != null) added++;
            else if (++failed >= 25 && added == 0) break; // pas de connexion : on arrête, on réessaiera au prochain lancement
            await Task.Delay(120, ct);
        }
        return added;
    }
}
