using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace DofusTurnFocus;

public sealed record UpdateInfo(Version Version, string Tag, string AssetUrl, long Size, string? Sha256 = null);

/// Mise à jour depuis les Releases du fork Linux (la CI du fork republie chaque release du dépôt amont), uniquement au lancement
/// ou à la demande. Même principe que Shared/Updater.cs (Windows) : taille, empreinte SHA-256 publiée par GitHub et type de
/// fichier vérifiés avant de remplacer quoi que ce soit ; seule l'URL d'une Release du dépôt est acceptée.
/// Sous Linux on peut remplacer le binaire en cours d'exécution par un rename : pas de .old à nettoyer.
public static class Updater
{
    public const string Repo = "NABDEDOFUS/lusoft";
    public const string Asset = "LuSoft-Linux";
    public const string Checking = "vérification…";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft-Linux-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// Version courte à afficher : « 0.6 » ou « 1.0.44 ».
    public static string Short => Current.Build > 0 ? Current.ToString(3) : Current.ToString(2);
    public static Version Current => Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0));

    public static string Status { get; private set; } = "";
    public static bool UpToDate { get; private set; }
    public static bool JustUpdated { get; private set; }

    static string ExePath => Environment.ProcessPath ?? "";
    /// Faux quand on tourne via « dotnet LuSoft-Linux.dll » (développement) : rien à remplacer.
    public static bool CanSelfUpdate => Path.GetFileName(ExePath) == Asset;

    /// Renvoie la mise à jour disponible, ou null si le binaire est déjà à jour.
    public static async Task<UpdateInfo?> CheckAsync()
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return Pick(doc.RootElement);
    }

    /// Choisit l'asset d'une release (séparé de CheckAsync pour être testé sans réseau).
    public static UpdateInfo? Pick(JsonElement release)
    {
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
        v = Normalize(v);
        if (v <= Current) return null;
        foreach (var a in release.GetProperty("assets").EnumerateArray())
            if (a.GetProperty("name").GetString() == Asset)
            {
                string url = a.GetProperty("browser_download_url").GetString() ?? "";
                if (!IsReleaseUrl(url)) return null; // jamais de binaire venant d'ailleurs que les Releases du dépôt
                string? sha = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { } s
                              && s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && s.Length == 7 + 64
                    ? s[7..].ToLowerInvariant() : null;
                if (sha == null) return null; // sans empreinte publiée le fichier ne peut pas être vérifié : pas de mise à jour
                return new UpdateInfo(v, tag, url, a.GetProperty("size").GetInt64(), sha);
            }
        return null;
    }

    public static bool IsReleaseUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && u.AbsolutePath.StartsWith($"/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase);

    /// Télécharge (progression : octets reçus / total), remplace le binaire et lance la nouvelle version. L'appelant se ferme ensuite.
    public static async Task InstallAsync(UpdateInfo info, IProgress<(long done, long total)>? progress = null)
    {
        if (!CanSelfUpdate) throw new InvalidOperationException("mise à jour impossible hors du binaire LuSoft-Linux");
        string exe = ExePath, tmp = exe + ".new";

        string hash;
        using (var resp = await Http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? info.Size;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(tmp);
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long done = 0;
            int n, lastPct = -1;
            while ((n = await src.ReadAsync(buffer)) > 0)
            {
                if ((done += n) > info.Size) break; // plus gros qu'annoncé : refusé plus bas
                await dst.WriteAsync(buffer.AsMemory(0, n));
                sha.AppendData(buffer, 0, n);
                int pct = (int)(done * 100 / Math.Max(1, total));
                if (pct != lastPct) { lastPct = pct; progress?.Report((done, total)); }
            }
            hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }

        var head = new byte[4];
        using (var f = File.OpenRead(tmp))
        {
            bool bad = f.Length != info.Size || f.Read(head, 0, 4) != 4 || head[0] != 0x7F || head[1] != 'E' || head[2] != 'L' || head[3] != 'F'
                       || info.Sha256 == null || hash != info.Sha256;
            if (bad) { f.Close(); File.Delete(tmp); throw new IOException("téléchargement incomplet ou invalide"); }
        }

        File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        File.Move(tmp, exe, overwrite: true); // rename atomique : le processus en cours garde son ancien fichier

        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        psi.ArgumentList.Add("--updated");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(psi);
    }

    /// Au démarrage : si on vient d'être mis à jour, attend la fin de l'ancienne version.
    public static void FinishPendingUpdate(string[] args)
    {
        int i = Array.IndexOf(args, "--updated");
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int pid)) return;
        JustUpdated = true;
        try { using var p = Process.GetProcessById(pid); p.WaitForExit(15000); } catch { }
    }

    /// Vérification (au lancement ou à la demande) puis installation. Renvoie true si la nouvelle version a été lancée : il faut quitter.
    public static async Task<bool> CheckNowAsync(IProgress<(long done, long total)>? progress = null)
    {
        if (JustUpdated) { Status = "à jour"; UpToDate = true; JustUpdated = false; return false; }
        Status = Checking;
        UpToDate = false;
        UpdateInfo? info;
        try { info = await CheckAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        catch { Status = "vérification impossible"; return false; }

        if (info == null) { Status = "à jour"; UpToDate = true; return false; }
        if (!CanSelfUpdate) { Status = $"{info.Tag} disponible"; return false; }
        Status = $"mise à jour {info.Tag}…";
        try { await InstallAsync(info, progress); return true; }
        catch (Exception ex) { Status = $"mise à jour {info.Tag} échouée : {ex.Message}"; return false; }
    }
}
