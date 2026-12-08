namespace DofusTurnFocus;

public record DofusChar(string Name, string Class, IntPtr Hwnd);

/// Repère les fenêtres Dofus Unity et lit le pseudo / la classe dans le titre.
/// Titre en jeu : "Pseudo - Classe - 3.7.14.18 - Release". Écran de connexion : "Dofus ...".
public static class DofusWindows
{
    public static bool IsDofus(IntPtr hwnd) => Native.ClassName(hwnd) == "UnityWndClass" && Parse(Native.Title(hwnd)) != null;

    public static (string name, string cls)? Parse(string title)
    {
        title = title.Trim();
        if (title.Length == 0 || title.StartsWith("Dofus", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = title.Split(" - ");
        if (parts.Length < 2) return null;
        return (parts[0].Trim(), parts[1].Trim());
    }

    public static List<DofusChar> Find()
    {
        var result = new List<DofusChar>();
        foreach (var h in Native.TopLevelWindows())
        {
            if (Native.ClassName(h) != "UnityWndClass") continue;
            var p = Parse(Native.Title(h));
            if (p != null) result.Add(new DofusChar(p.Value.name, p.Value.cls, h));
        }
        return result;
    }
}
