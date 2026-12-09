using System.Runtime.InteropServices;

namespace DofusTurnFocus;

/// Presse-papiers texte partagé entre le hub et les agents (Moonlight ne le transmet pas) :
/// Ctrl+C / Ctrl+V marchent alors comme d'habitude dans le stream. Texte seulement, taille bornée.
/// Le contenu marqué « ne pas surveiller » (gestionnaires de mots de passe) n'est jamais envoyé.
public sealed class ClipWatcher : NativeWindow, IDisposable
{
    const int WM_CLIPBOARDUPDATE = 0x031D;
    public const int MaxChars = 8000;

    /// Texte posé par nous-mêmes (reçu de l'autre PC) : sa notification de changement est ignorée.
    string? _mine, _told;
    public event Action<string>? Copied;

    public ClipWatcher()
    {
        CreateHandle(new CreateParams { Caption = "DTF-ClipWatcher" });
        AddClipboardFormatListener(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            // Windows prévient parfois deux fois pour une seule copie : même texte = une seule annonce
            var text = Read();
            if (text != null && text != _mine && text != _told) { _told = text; Copied?.Invoke(text); }
        }
        base.WndProc(ref m);
    }

    /// Texte du presse-papiers, ou null (vide, pas du texte, trop long, ou marqué privé).
    public static string? Read()
    {
        // presse-papiers occupé par une autre appli (Moonlight, historique Windows…) : quelques essais avant d'abandonner
        for (int i = 0; ; i++)
        {
            try
            {
                if (!Clipboard.ContainsText()) return null;
                var data = Clipboard.GetDataObject();
                if (data != null && (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")
                                     || data.GetDataPresent("Clipboard Viewer Ignore"))) return null;
                var text = Clipboard.GetText();
                return text.Length is > 0 and <= MaxChars ? text : null;
            }
            catch { if (i >= 4) return null; Thread.Sleep(30); }
        }
    }

    /// Pose un texte dans le presse-papiers, avec des essais si une autre appli l'occupe. Vrai si c'est fait.
    public static bool Set(string text)
    {
        for (int i = 0; i < 12; i++)
        {
            try { Clipboard.SetDataObject(text, true, 1, 0); return true; }
            catch { Thread.Sleep(50); }
        }
        return false;
    }

    /// Pose le texte reçu de l'autre PC (sans le renvoyer). Vrai s'il est bien dans le presse-papiers.
    public bool Write(string text)
    {
        if (text.Length is 0 or > MaxChars) return false;
        _mine = text; _told = null; // recopier ensuite ce même texte ici sera de nouveau annoncé
        return Read() == text || Set(text);
    }

    public void Dispose()
    {
        RemoveClipboardFormatListener(Handle);
        DestroyHandle();
    }

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
