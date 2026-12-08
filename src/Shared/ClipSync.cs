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
        try
        {
            if (!Clipboard.ContainsText()) return null;
            var data = Clipboard.GetDataObject();
            if (data != null && (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")
                                 || data.GetDataPresent("Clipboard Viewer Ignore"))) return null;
            var text = Clipboard.GetText();
            return text.Length is > 0 and <= MaxChars ? text : null;
        }
        catch { return null; } // presse-papiers occupé par une autre appli
    }

    /// Pose le texte reçu de l'autre PC (sans le renvoyer). Quelques essais : le presse-papiers peut être occupé.
    public void Write(string text)
    {
        if (text.Length is 0 or > MaxChars) return;
        _mine = text; _told = null; // recopier ensuite ce même texte ici sera de nouveau annoncé
        if (Read() == text) return;
        for (int i = 0; i < 4; i++)
        {
            try { Clipboard.SetText(text); return; }
            catch { Thread.Sleep(40); }
        }
    }

    public void Dispose()
    {
        RemoveClipboardFormatListener(Handle);
        DestroyHandle();
    }

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
