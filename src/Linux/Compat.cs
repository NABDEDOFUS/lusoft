// Petites pièces qui permettent aux fichiers du Hub Windows (liés, jamais copiés) de compiler sous Linux.
using System.Text;

namespace DofusTurnFocus.Hub
{
    public enum Picto { Accounts, Keyboard, Monitor, Star, StarEmpty, Up, Down, Cross, Log, Link, Play, Egg, Refresh, Book, Back, Menu, Gear, Skull, Pin, Minimize, Maximize, Restore, Pencil, Route, Hammer, Target }

    /// Bouton de la barre d'outils d'un onglet : le shell GTK (MainWindow) l'affiche, l'onglet ne le voit que par ici.
    public sealed class WoodButton
    {
        public Picto Icon;
        public string Tip = "", Message = "";
        bool _visible = true;
        public bool Visible { get => _visible; set { _visible = value; Changed?.Invoke(); } }
        public event Action? Changed;
        public event Action? Click;
        public void Press() => Click?.Invoke();
    }

    /// Ce que FindForm() renvoie aux onglets : la fenêtre principale.
    public sealed class HostForm { public bool TopMost; }
}

namespace DofusTurnFocus
{
    /// Nom des touches (affichage des raccourcis). Sous Linux les raccourcis sont ceux de KDE : ceci ne sert qu'à l'affichage.
    public static class Native
    {
        // Fenêtres Windows : sans objet ici (les fenêtres Dofus viennent de KWin, voir KWin.cs). DofusWindows.Parse reste, lui, partagé.
        public static List<IntPtr> TopLevelWindows() => new();
        public static string ClassName(IntPtr h) => "";
        public static string Title(IntPtr h) => "";

        public static string KeyName(int vk) => vk switch
        {
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
            0x20 => "Espace", 0x0D => "Entrée", 0x1B => "Échap", 0x09 => "Tab",
            _ => "0x" + vk.ToString("X2"),
        };
    }

    /// Presse-papiers via wl-copy / wl-paste (Wayland).
    public static class ClipWatcher
    {
        public const int MaxChars = 8000; // comme Shared/ClipSync.cs (Windows)

        /// Texte du presse-papiers, ou null (vide, pas du texte, trop long, ou marqué secret par un gestionnaire de mots de passe).
        public static async Task<string?> ReadAsync()
        {
            if (await Paste("--list-types") is not { } types || types.Contains("x-kde-passwordManagerHint") || !types.Contains("text/plain")) return null;
            return await Paste("--no-newline", "--type", "text") is { Length: > 0 and <= MaxChars } text ? text : null;
        }

        static async Task<string?> Paste(params string[] args)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("wl-paste") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = System.Diagnostics.Process.Start(psi)!;
                using var late = new CancellationTokenSource(1500); // l'appli qui a copié ne répond pas
                try { string o = await p.StandardOutput.ReadToEndAsync(late.Token); await p.WaitForExitAsync(late.Token); return p.ExitCode == 0 ? o : null; }
                catch (OperationCanceledException) { p.Kill(); return null; }
            }
            catch { return null; }
        }

        /// false si wl-copy est absent ou échoue.
        public static bool Set(string text)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("wl-copy") { RedirectStandardInput = true, UseShellExecute = false };
                using var p = System.Diagnostics.Process.Start(psi)!;
                p.StandardInput.Write(text);
                p.StandardInput.Close();
                return true; // wl-copy reste en arrière-plan tant que le texte est dans le presse-papiers : pas d'attente
            }
            catch { return false; }
        }
    }
}

namespace System.Windows.Forms
{
    /// Même usage que le Timer WinForms (Interval, Tick, Start, Stop), sur la boucle principale GLib.
    public sealed class Timer : IDisposable
    {
        public void Dispose() => Stop();
        public int Interval { get; set; } = 100;
        public event EventHandler? Tick;
        uint _id;
        public void Start() { Stop(); _id = GLib.Functions.TimeoutAdd(0, (uint)Interval, () => { Tick?.Invoke(this, EventArgs.Empty); return true; }); }
        public void Stop() { if (_id != 0) { GLib.Functions.SourceRemove(_id); _id = 0; } }
    }
}
