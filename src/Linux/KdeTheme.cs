using System.Globalization;
using System.Text.RegularExpressions;

/// Thème « system » : palette du thème global KDE (~/.config/kdeglobals), posée sur le jeu de variables Calm (clair) ou Gold (sombre).
static class KdeTheme
{
    static Dictionary<string, Dictionary<string, string>> Read()
    {
        var d = new Dictionary<string, Dictionary<string, string>>();
        string path = Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "kdeglobals");
        if (!File.Exists(path)) return d;
        Dictionary<string, string>? cur = null;
        foreach (var l in File.ReadLines(path))
        {
            if (l.StartsWith('[') && l.EndsWith(']')) d[l[1..^1]] = cur = new();
            else if (cur != null && l.IndexOf('=') is > 0 and var i) cur[l[..i]] = l[(i + 1)..];
        }
        return d;
    }

    static int[]? Rgb(string? s)
    {
        var p = (s ?? "").Split(',');
        return p.Length == 3 && p.All(v => int.TryParse(v, out _)) ? p.Select(int.Parse).ToArray() : null;
    }
    static string Hex(int[] c) => $"#{c[0]:X2}{c[1]:X2}{c[2]:X2}";
    static string Rgba(int[] c, double a) => $"rgba({c[0]},{c[1]},{c[2]},{a.ToString(CultureInfo.InvariantCulture)})";
    static int[] Mix(int[] a, int[] b, double t) => a.Select((v, i) => (int)Math.Round(v + (b[i] - v) * t)).ToArray();
    static double Lum(int[] c) => (0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2]) / 255;

    /// Bloc CSS `html.t-system{…}` ; `themeCss` = variables des thèmes d'origine (base). Vide si kdeglobals est absent.
    public static string Css(string themeCss)
    {
        var k = Read();
        int[]? G(string sec, string key) => k.TryGetValue(sec, out var s) && s.TryGetValue(key, out var v) ? Rgb(v) : null;
        var bg = G("Colors:Window", "BackgroundNormal");
        var fg = G("Colors:Window", "ForegroundNormal");
        if (bg == null || fg == null) return "";
        var accent = G("General", "AccentColor") ?? G("Colors:Selection", "BackgroundNormal") ?? new[] { 61, 174, 233 };
        bool dark = Lum(bg) < 0.5;
        var m = Regex.Match(themeCss, dark ? @"html\.t-gold\{(.*?)\n\}" : @":root,html\.t-calm\{(.*?)\n\}", RegexOptions.Singleline);
        if (!m.Success) return "";
        int[] black = { 0, 0, 0 }, white = { 255, 255, 255 };
        var view = G("Colors:View", "BackgroundNormal") ?? bg;
        var card = view.SequenceEqual(bg) ? Mix(bg, fg, .06) : view;
        var sub = G("Colors:Window", "ForegroundInactive") ?? Mix(bg, fg, .6);
        var border = Mix(bg, fg, .18);
        string v = $"--bg:{Hex(bg)};--card:{Hex(card)};--hover:{Hex(Mix(card, fg, .08))};--bdark:{Hex(Mix(bg, black, .35))};--border:{Hex(border)};--blight:{Hex(Mix(bg, fg, .35))};"
            + $"--text:{Hex(fg)};--sub:{Hex(sub)};--muted:{Hex(sub)};--gold:{Hex(accent)};--golddark:{Hex(Mix(accent, bg, .4))};--lime:{Hex(accent)};"
            + $"--input:{Hex(dark ? Mix(bg, black, .2) : Mix(bg, white, .5))};--head:{Hex(Mix(bg, fg, .05))};--onacc:{(Lum(accent) > .55 ? "#111" : "#fff")};--line:{Hex(border)};"
            + $"--accsh:{Rgba(accent, .35)};--accglow:0 4px 14px {Rgba(accent, .28)};--sel:{Rgba(accent, .14)};--h2:{Hex(accent)};--pos:{Hex(accent)};"
            + $"--posbg:{Rgba(accent, .12)};--posbd:{Rgba(accent, .4)};--posbgh:{Rgba(accent, .2)};--cpos:{Hex(Mix(accent, white, .4))};--cposh:{Hex(Mix(accent, white, .6))};--toastfg:{Hex(accent)};"
            + $"--prog:linear-gradient(90deg,{Hex(Mix(accent, bg, .5))},{Hex(accent)})";
        // look Breeze : à plat (plus d'ombres en relief), coins francs, contrôles natifs (listes, barres de défilement) dans le bon schéma
        string flat = $"color-scheme:{(dark ? "dark" : "light")}";
        const string S = "html.t-system ";
        var btn = G("Colors:Button", "BackgroundNormal") ?? card;
        string bb = Hex(btn), ac = Hex(accent), bd = Hex(border);
        return "html.t-system{" + m.Groups[1].Value + ";" + v + ";" + flat + "}"
            // boutons façon Breeze : fond « bouton » du thème, contour fin, 4 px, contour d'accent au survol/focus
            + $"{S}.btn{{background:{bb};border:1px solid {bd};border-radius:6px;box-shadow:var(--shs);padding:5px 12px}}"
            + $"{S}.btn:hover{{background:{bb};border-color:{ac};box-shadow:var(--sh)}}{S}.btn:active{{box-shadow:var(--shin)}}{S}.btn.on{{background:{ac};border-color:{ac};color:{(Lum(accent) > .55 ? "#111" : "#fff")}}}"
            + $"{S}.ib{{border-radius:4px}}{S}.ib:hover{{background:{bb}}}"
            + $"{S}input,{S}select,{S}textarea{{background:{Hex(view)};border:1px solid {bd};border-radius:6px;box-shadow:var(--shin)}}"
            + $"{S}input:focus,{S}select:focus,{S}button:focus-visible{{outline:none;border-color:{ac};box-shadow:0 0 0 1px {ac}}}"
            + $"{S}.card,{S}.dlg{{border-radius:12px;box-shadow:var(--sh)}}{S}.th{{border-radius:10px;box-shadow:var(--shs)}}{S}.th.on{{box-shadow:var(--accglow)}}{S}.card.act{{box-shadow:var(--accglow)}}"
            // interrupteur Breeze : piste fine, pastille ronde
            + $"{S}.sw2{{width:36px;height:18px;border-radius:999px;background:{Hex(Mix(bg, fg, .25))};box-shadow:none}}"
            + $"{S}.sw2::after{{top:3px;left:3px;width:12px;height:12px;background:{Hex(bg)}}}{S}.sw2.on{{background:{ac}}}{S}.sw2.on::after{{left:21px;background:{(Lum(accent) > .55 ? "#111" : "#fff")}}}"
            + $"{S}*{{scrollbar-color:{Hex(Mix(bg, fg, .3))} transparent}}";
    }
}
