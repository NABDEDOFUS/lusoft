using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;

namespace DofusTurnFocus;

public sealed record UpdateInfo(Version Version, string Tag, string AssetUrl, long Size);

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
                return new UpdateInfo(v, tag, a.GetProperty("browser_download_url").GetString()!, a.GetProperty("size").GetInt64());
        return null;
    }

    /// Télécharge (avec progression : octets reçus / total), remplace l'exe et lance la nouvelle version.
    /// L'appelant doit se fermer juste après.
    public static async Task InstallAsync(UpdateInfo info, IProgress<(long done, long total)>? progress = null)
    {
        string exe = ExePath, dir = Path.GetDirectoryName(exe)!, tmp = exe + ".new", old = exe + ".old";

        using (var resp = await Http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? info.Size;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(tmp);
            var buffer = new byte[81920];
            long done = 0;
            int n, lastPct = -1;
            while ((n = await src.ReadAsync(buffer)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                int pct = (int)(done * 100 / Math.Max(1, total)); // un rafraîchissement par % (pas un par bloc de 80 Ko)
                if (pct != lastPct) { lastPct = pct; progress?.Report((done, total)); }
            }
        }

        var head = new byte[2];
        using (var f = File.OpenRead(tmp))
        {
            if (f.Length != info.Size || f.Read(head, 0, 2) != 2 || head[0] != 'M' || head[1] != 'Z')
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
            try { Process.GetProcessById(pid).WaitForExit(15000); } catch { }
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

/// Petite fenêtre aux couleurs LuSoft : barre de progression du téléchargement.
public sealed class UpdateForm : Form
{
    static readonly Color Bg = Color.FromArgb(32, 23, 15), Border = Color.FromArgb(120, 86, 42),
                          Gold = Color.FromArgb(222, 176, 84), Track = Color.FromArgb(52, 38, 24), Text1 = Color.FromArgb(236, 224, 200),
                          Text2 = Color.FromArgb(170, 150, 120);
    readonly UpdateInfo _info;
    long _done, _total;

    public bool Installed { get; private set; }
    public string? Error { get; private set; }

    public UpdateForm(UpdateInfo info)
    {
        _info = info;
        _total = info.Size;
        Text = "LuSoft - mise à jour";
        Icon = AppIcon.Get();
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(420, 118);
        BackColor = Bg;
        TopMost = true;
        DoubleBuffered = true;
    }

    /// Pour l'aperçu : fixe la progression sans télécharger.
    public void SetProgress(long done, long total) { _done = done; _total = Math.Max(1, total); Invalidate(); }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var progress = new Progress<(long done, long total)>(p => { _done = p.done; _total = Math.Max(1, p.total); Invalidate(); });
        try
        {
            await Updater.InstallAsync(_info, progress);
            Installed = true;
        }
        catch (Exception ex) { Error = ex.Message; }
        Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (var pen = new Pen(Border, 2)) g.DrawRectangle(pen, 1, 1, ClientSize.Width - 2, ClientSize.Height - 2);

        using var title = new Font("Bahnschrift SemiBold Condensed", 14f);
        using var body = new Font("Segoe UI", 9f);
        TextRenderer.DrawText(g, $"MISE À JOUR LUSOFT  ·  {_info.Tag}", title, new Point(18, 14), Gold, TextFormatFlags.NoPadding);

        var track = new Rectangle(18, 54, ClientSize.Width - 36, 16);
        using (var tb = new SolidBrush(Track)) g.FillRectangle(tb, track);
        double ratio = Math.Clamp((double)_done / Math.Max(1, _total), 0, 1);
        if (ratio > 0)
            using (var fb = new LinearGradientBrush(track, Color.FromArgb(240, 200, 110), Gold, LinearGradientMode.Vertical))
                g.FillRectangle(fb, track.X, track.Y, (int)(track.Width * ratio), track.Height);
        using (var pen = new Pen(Border)) g.DrawRectangle(pen, track);

        string detail = $"{ratio * 100:0} %   ·   {_done / 1048576.0:0.0} / {_total / 1048576.0:0.0} Mo";
        TextRenderer.DrawText(g, detail, body, new Point(18, 80), Text1, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "Redémarrage automatique à la fin", body, new Rectangle(18, 80, ClientSize.Width - 36, 20), Text2,
                              TextFormatFlags.NoPadding | TextFormatFlags.Right);
    }
}
