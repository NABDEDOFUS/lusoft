using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;

namespace DofusTurnFocus;

public sealed record UpdateInfo(Version Version, string Tag, string AssetUrl, long Size, string? Sha256 = null);

/// Mise à jour depuis les Releases GitHub du dépôt public LuSoft, uniquement au lancement.
/// L'exe en cours d'exécution est renommé en .old (Windows l'autorise), le nouveau prend sa place,
/// puis il est relancé avec --updated <pid> : il attend la fin de l'ancien avant de démarrer.
public static class Updater
{
    public const string Repo = "NABDEDOFUS/lusoft";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LuSoft-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// Version courte à afficher : « 0.6 » ou « 0.4.1 ».
    public static string Short => Current.Build > 0 ? Current.ToString(3) : Current.ToString(2);

    public static Version Current =>Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0));

    /// Résultat de la vérification au lancement : « à jour », « vérification impossible »…
    public static string Status { get; private set; } = "";
    public static bool UpToDate { get; private set; }

    /// Lancé par l'ancienne version juste après la mise à jour (--updated).
    public static bool JustUpdated { get; private set; }

    static string ExePath => Environment.ProcessPath ?? "";

    /// Même variante que l'exe actuel : légère (LuSoft-Hub.exe) ou autonome (LuSoft-Hub-autonome.exe).
    static string AssetName(string baseName) =>
        Path.GetFileName(ExePath).Contains("autonome", StringComparison.OrdinalIgnoreCase) ? $"{baseName}-autonome.exe" : $"{baseName}.exe";

    /// Renvoie la mise à jour disponible, ou null si l'exe est déjà à jour.
    public static async Task<UpdateInfo?> CheckAsync(string baseName)
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
        v = Normalize(v);
        if (v <= Current) return null;

        string want = AssetName(baseName);
        foreach (var a in root.GetProperty("assets").EnumerateArray())
            if (string.Equals(a.GetProperty("name").GetString(), want, StringComparison.OrdinalIgnoreCase))
            {
                string url = a.GetProperty("browser_download_url").GetString() ?? "";
                if (!IsReleaseUrl(url)) return null; // jamais d'exe venant d'ailleurs que les Releases du dépôt
                string? sha = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { } s
                              && s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && s.Length == 7 + 64
                    ? s[7..].ToLowerInvariant() : null;
                if (sha == null) return null; // sans empreinte SHA-256 publiée, le fichier ne peut pas être vérifié : pas de mise à jour
                return new UpdateInfo(v, tag, url, a.GetProperty("size").GetInt64(), sha);
            }
        return null;
    }

    static bool IsReleaseUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && u.AbsolutePath.StartsWith($"/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase);

    /// Télécharge (avec progression : octets reçus / total), remplace l'exe et lance la nouvelle version.
    /// L'appelant doit se fermer juste après.
    public static async Task InstallAsync(UpdateInfo info, IProgress<(long done, long total)>? progress = null)
    {
        string exe = ExePath, dir = Path.GetDirectoryName(exe)!, tmp = exe + ".new", old = exe + ".old";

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
                int pct = (int)(done * 100 / Math.Max(1, total)); // un rafraîchissement par % (pas un par bloc de 80 Ko)
                if (pct != lastPct) { lastPct = pct; progress?.Report((done, total)); }
            }
            hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }

        // taille exacte, en-tête d'exe Windows et empreinte SHA-256 publiée par GitHub pour ce fichier
        var head = new byte[2];
        using (var f = File.OpenRead(tmp))
        {
            bool bad = f.Length != info.Size || f.Read(head, 0, 2) != 2 || head[0] != 'M' || head[1] != 'Z'
                       || info.Sha256 == null || hash != info.Sha256;
            if (bad)
            {
                f.Close();
                File.Delete(tmp);
                throw new IOException("téléchargement incomplet ou invalide");
            }
        }

        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try { File.Move(tmp, exe); }
        catch { File.Move(old, exe); throw; }

        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir };
        psi.ArgumentList.Add("--updated");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(psi);
    }

    /// Au démarrage : si on vient d'être mis à jour, attend la fin de l'ancienne version ; supprime l'ancien exe.
    public static void FinishPendingUpdate(string[] args)
    {
        int i = Array.IndexOf(args, "--updated");
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int pid))
        {
            JustUpdated = true;
            try { using var p = Process.GetProcessById(pid); p.WaitForExit(15000); } catch { }
        }
        try
        {
            string old = ExePath + ".old";
            if (File.Exists(old)) File.Delete(old);
        }
        catch { }
    }

    /// Vérification au lancement. S'il y a une mise à jour, l'installe avec une fenêtre de progression.
    /// Renvoie true si la nouvelle version a été lancée : l'appelant doit alors quitter.
    public static bool RunAtStartup(string baseName)
    {
        // lancé juste après une mise à jour : c'est déjà la dernière version, pas de nouvelle vérification
        // (elle retardait l'ouverture jusqu'à 6 s, le temps d'interroger GitHub)
        if (JustUpdated) { Status = "à jour"; UpToDate = true; return false; }
        UpdateInfo? info;
        try
        {
            var check = Task.Run(() => CheckAsync(baseName));
            if (!check.Wait(TimeSpan.FromSeconds(6))) { Status = "vérification impossible"; return false; }
            info = check.Result;
        }
        catch { Status = "vérification impossible"; return false; }

        if (info == null) { Status = "à jour"; UpToDate = true; return false; }

        using var form = new UpdateForm(info);
        Application.Run(form);
        if (form.Installed) return true;
        Status = $"mise à jour {info.Tag} échouée";
        if (form.Error != null)
            MessageBox.Show($"La mise à jour vers {info.Tag} a échoué :\n{form.Error}\n\nL'exe doit être dans un dossier modifiable (ex. C:\\LuSoft).",
                            "LuSoft", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    public const string Checking = "vérification…";

    /// Vérification à la demande (bouton du hub, menu de l'agent). S'il y a une mise à jour,
    /// l'installe avec la même fenêtre de progression. Renvoie true si la nouvelle version a été lancée :
    /// l'appelant doit alors quitter.
    public static async Task<bool> CheckNowAsync(string baseName)
    {
        Status = Checking;
        UpToDate = false;
        UpdateInfo? info;
        try { info = await CheckAsync(baseName).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch { Status = "vérification impossible"; return false; }

        if (info == null) { Status = "à jour"; UpToDate = true; return false; }

        using var form = new UpdateForm(info);
        form.ShowDialog();
        if (form.Installed) return true;
        Status = $"mise à jour {info.Tag} échouée";
        return false;
    }
}

/// Fenêtre de mise à jour aux couleurs de l'app : carte arrondie à ombre douce, contour fin couleur d'accent,
/// barre de progression en pilule. Suit le thème choisi dans le hub (Calm, Gold, Galaxy) ; Calm sur le PC de l'agent.
/// Fenêtre à transparence par pixel : coins lissés, même sous Windows 10.
public sealed class UpdateForm : Form
{
    internal sealed record Look(Color Card, Color Text, Color Sub, Color Accent, Color OnAccent, Color Track, Color Shadow, int ShadowA, bool Light);

    internal static readonly Dictionary<string, Look> Looks = new()
    {
        ["calm"] = new(Color.FromArgb(0xF8, 0xF4, 0xEE), Color.FromArgb(0x2F, 0x3A, 0x33), Color.FromArgb(0x7E, 0x84, 0x7F),
                       Color.FromArgb(0x68, 0x7F, 0x6E), Color.White, Color.FromArgb(0xE9, 0xE2, 0xD8), Color.FromArgb(120, 100, 80), 46, true),
        ["gold"] = new(Color.FromArgb(0x25, 0x26, 0x28), Color.FromArgb(0xEE, 0xE6, 0xD3), Color.FromArgb(0x95, 0x8E, 0x83),
                       Color.FromArgb(0xD2, 0x9F, 0x22), Color.FromArgb(0x19, 0x17, 0x1B), Color.FromArgb(0x1A, 0x1A, 0x1D), Color.Black, 120, false),
        ["galaxy"] = new(Color.FromArgb(0x14, 0x2B, 0x52), Color.FromArgb(0xF8, 0xF6, 0xEE), Color.FromArgb(0x9F, 0xB0, 0xC8),
                         Color.FromArgb(0xD4, 0xB0, 0x6A), Color.FromArgb(0x0A, 0x10, 0x26), Color.FromArgb(0x0D, 0x1A, 0x38), Color.Black, 120, false),
        ["monochrome"] = new(Color.FromArgb(0x2A, 0x2A, 0x2D), Color.FromArgb(0xDA, 0xDA, 0xDC), Color.FromArgb(0x7F, 0x8C, 0x8D),
                         Color.FromArgb(0xA8, 0xA8, 0xAB), Color.FromArgb(0x1E, 0x1E, 0x20), Color.FromArgb(0x1A, 0x1A, 0x1C), Color.Black, 120, false),
    };

    /// Thème du hub : hub.json sur son PC, agent.json (reçu du hub) sur celui de l'agent ; sinon Calm.
    internal static Look CurrentLook()
    {
        foreach (var file in new[] { "hub.json", "agent.json" })
            try
            {
                string path = Path.Combine(AppPaths.Dir, file);
                if (!File.Exists(path)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("Theme", out var th) && th.GetString() is { } name && Looks.TryGetValue(name, out var l)) return l;
            }
            catch { }
        return Looks["calm"];
    }

    const int Shadow = 16, W = 420, H = 124, Radius = 18;
    readonly UpdateInfo _info;
    readonly Look _look;
    long _done, _total;

    public bool Installed { get; private set; }
    public string? Error { get; private set; }

    /// theme : pour les aperçus (null = thème enregistré par le hub).
    public UpdateForm(UpdateInfo info, string? theme = null)
    {
        _look = theme != null && Looks.TryGetValue(theme, out var l) ? l : CurrentLook();
        _info = info;
        _total = info.Size;
        Text = "LuSoft - mise à jour";
        Icon = AppIcon.Get();
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(W + Shadow * 2, H + Shadow * 2);
        TopMost = true;
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 /* WS_EX_LAYERED */; return cp; }
    }

    /// Pour l'aperçu : fixe la progression sans télécharger.
    public void SetProgress(long done, long total) { _done = done; _total = Math.Max(1, total); Present(); }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Present(); }
    protected override void OnMove(EventArgs e) { base.OnMove(e); Present(); }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Present();
        var progress = new Progress<(long done, long total)>(p => { _done = p.done; _total = Math.Max(1, p.total); Present(); });
        try
        {
            await Updater.InstallAsync(_info, progress);
            Installed = true;
        }
        catch (Exception ex) { Error = ex.Message; }
        Close();
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath(); float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    /// Image ARGB de la fenêtre (aussi utilisée pour les aperçus).
    public Bitmap Render()
    {
        var L = _look;
        var bmp = new Bitmap(W + Shadow * 2, H + Shadow * 2, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        var body = new RectangleF(Shadow, Shadow, W, H);
        // ombre douce sous la carte
        for (int i = Shadow - 2; i >= 1; i--)
        {
            float t = i / (float)(Shadow - 2);
            int a = (int)(L.ShadowA * (1 - t) * (1 - t) * 3 / (Shadow - 2)) + 1;
            var rr = RectangleF.Inflate(body, i, i); rr.Offset(0, (Shadow - 2) * 0.25f);
            using var sp = Rounded(rr, Radius + i);
            using var sb = new SolidBrush(Color.FromArgb(Math.Min(255, a), L.Shadow));
            g.FillPath(sb, sp);
        }
        using (var path = Rounded(body, Radius))
        using (var fill = new SolidBrush(L.Card)) g.FillPath(fill, path);
        using (var edge = Rounded(new RectangleF(body.X + .5f, body.Y + .5f, body.Width - 1, body.Height - 1), Radius - .5f))
        using (var pen = new Pen(Color.FromArgb(L.Light ? 60 : 80, L.Accent), 1f)) g.DrawPath(pen, edge);

        float x = body.X + 22, right = body.Right - 22;
        // titre + pastille de version
        using var title = new Font("Segoe UI Semibold", 12.5f);
        using var small = new Font("Segoe UI", 9f);
        using var chipFont = new Font("Segoe UI Semibold", 9f);
        using (var tb = new SolidBrush(L.Text)) g.DrawString("Mise à jour de LuSoft", title, tb, x - 2, body.Y + 16);
        var tsz = g.MeasureString("Mise à jour de LuSoft", title);
        var csz = g.MeasureString(_info.Tag, chipFont);
        var chip = new RectangleF(x + tsz.Width + 4, body.Y + 19, csz.Width + 12, 21);
        using (var cp = Rounded(chip, 10.5f))
        using (var cb = new SolidBrush(L.Accent)) g.FillPath(cb, cp);
        using (var ct = new SolidBrush(L.OnAccent)) g.DrawString(_info.Tag, chipFont, ct, chip.X + 6, chip.Y + (chip.Height - csz.Height) / 2);

        // barre de progression : pilule en creux, remplissage couleur d'accent
        var track = new RectangleF(x, body.Y + 58, right - x, 14);
        using (var tp = Rounded(track, 7))
        {
            using var tr = new SolidBrush(L.Track); g.FillPath(tr, tp);
            var clip = g.Clip; g.SetClip(tp);
            using var inner = new Pen(Color.FromArgb(L.Light ? 30 : 70, 0, 0, 0), 2f);
            using var ip = Rounded(new RectangleF(track.X + 1, track.Y + 1, track.Width + 4, track.Height + 4), 7);
            g.DrawPath(inner, ip);
            g.Clip = clip;
        }
        double ratio = Math.Clamp((double)_done / Math.Max(1, _total), 0, 1);
        if (ratio > 0)
        {
            float w = Math.Max(14, (float)(track.Width * ratio));
            using var fp = Rounded(new RectangleF(track.X, track.Y, w, track.Height), 7);
            using var fb = new LinearGradientBrush(track, ControlPaint.Light(L.Accent, .35f), L.Accent, LinearGradientMode.Vertical);
            g.FillPath(fb, fp);
        }

        string detail = $"{ratio * 100:0} %   ·   {_done / 1048576.0:0.0} / {_total / 1048576.0:0.0} Mo";
        using (var db = new SolidBrush(L.Text)) g.DrawString(detail, small, db, x - 2, body.Y + 84);
        // téléchargement fini : vérification, remplacement de l'exe et lancement de la nouvelle version
        string restart = ratio >= 1 ? "Téléchargé · redémarrage en cours…" : "Redémarrage automatique à la fin";
        var rsz = g.MeasureString(restart, small);
        var dsz = g.MeasureString(detail, small);
        // pas la place à droite du détail : en dessous, sinon les deux textes se chevauchent
        bool fits = x - 2 + dsz.Width + 12 <= right - rsz.Width + 2;
        using (var rb = new SolidBrush(L.Sub)) g.DrawString(restart, small, rb, fits ? right - rsz.Width + 2 : x - 2, body.Y + (fits ? 84 : 101));
        return bmp;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct PT { public int x, y; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct SZ { public int cx, cy; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref PT pDst, ref SZ size, IntPtr src, ref PT pSrc, int key, ref BLEND blend, int flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

    void Present()
    {
        if (!IsHandleCreated || IsDisposed) return;
        using var bmp = Render();
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
        try
        {
            var size = new SZ { cx = bmp.Width, cy = bmp.Height };
            var src = new PT(); var dst = new PT { x = Left, y = Top };
            var blend = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
        }
        finally { SelectObject(mem, old); DeleteObject(hbmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
    }
}