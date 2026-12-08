using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;

namespace DofusTurnFocus.Hub;

/// Têtes de classe. Ordre de recherche :
///   1. dossier "skins" à côté de l'exe (pour remplacer une image) ;
///   2. images intégrées à l'exe (src/Hub/skins, hors Git) ;
///   3. pastille de couleur avec l'initiale de la classe.
public static class ClassIcons
{
    static readonly Dictionary<string, Image> Cache = new();

    /// "Crâ" -> "cra", "Éniripsa" -> "eniripsa".
    public static string Key(string className)
    {
        var norm = className.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in norm)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && char.IsLetter(ch))
                sb.Append(ch);
        return sb.Length > 0 ? sb.ToString() : "inconnu";
    }

    /// Dit si un perso (par son nom) est une femme ; branché sur la config par MainForm.
    public static Func<string, bool>? IsFemale;

    /// Tête de la classe ; si le perso est une femme, la version « -f » quand elle existe.
    public static Image Get(string className, int size, string? charName = null)
    {
        string key = Key(className);
        bool female = charName != null && IsFemale?.Invoke(charName) == true;
        string cacheKey = $"{key}{(female ? "-f" : "")}@{size}";
        if (Cache.TryGetValue(cacheKey, out var img)) return img;

        using var source = (female ? LoadSource(key + "-f") : null) ?? LoadSource(key);
        img = source != null ? Resize(source, size) : Badge(className, size);
        Cache[cacheKey] = img;
        return img;
    }

    static Image? LoadSource(string key)
    {
        try
        {
            string file = Path.Combine(AppContext.BaseDirectory, "skins", key + ".png");
            if (File.Exists(file)) return Image.FromStream(new MemoryStream(File.ReadAllBytes(file)));

            var asm = typeof(ClassIcons).Assembly;
            string? res = asm.GetManifestResourceNames()
                             .FirstOrDefault(n => n.EndsWith($".skins.{key}.png", StringComparison.OrdinalIgnoreCase));
            if (res != null)
            {
                using var s = asm.GetManifestResourceStream(res)!;
                var ms = new MemoryStream();
                s.CopyTo(ms);
                ms.Position = 0;
                return Image.FromStream(ms);
            }
        }
        catch { }
        return null;
    }

    static Image Resize(Image src, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, new Rectangle(0, 0, size, size));
        return bmp;
    }

    static Image Badge(string className, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // teinte stable d'un lancement à l'autre (string.GetHashCode change à chaque démarrage)
        int hue = (int)(Key(className).Aggregate(17u, (acc, ch) => unchecked(acc * 31 + ch)) % 360);
        using (var b = new SolidBrush(FromHue(hue))) g.FillEllipse(b, 1, 1, size - 2, size - 2);
        string letter = className.Length > 0 ? className[..1].ToUpperInvariant() : "?";
        using var font = new Font("Segoe UI", size * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel);
        var sz = g.MeasureString(letter, font);
        g.DrawString(letter, font, Brushes.White, (size - sz.Width) / 2, (size - sz.Height) / 2);
        return bmp;
    }

    static Color FromHue(int hue)
    {
        double h = hue / 60.0, c = 0.55, x = c * (1 - Math.Abs(h % 2 - 1)), m = 0.25;
        var (r, g, b) = h switch
        {
            < 1 => (c, x, 0.0), < 2 => (x, c, 0.0), < 3 => (0.0, c, x),
            < 4 => (0.0, x, c), < 5 => (x, 0.0, c), _ => (c, 0.0, x)
        };
        return Color.FromArgb((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
    }
}
