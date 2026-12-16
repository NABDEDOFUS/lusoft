using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace DofusTurnFocus.Hub;

/// Palette de couleurs d'un thème. Light = fond clair (barre de titre et barres de défilement claires).
public sealed record Palette(string Name, string Label, bool Light,
    Color Bg, Color Card, Color CardHover, Color BorderDark, Color Border, Color BorderLight,
    Color Gold, Color GoldDark, Color Lime, Color Text, Color SubText, Color Green, Color Red,
    Color Input, Color Side, Color OnAccent);

/// Thèmes de l'interface (Calm par défaut, Gold, Galaxy) : couleurs, polices et dessins communs.
public static class Theme
{
    static Color H(string hex) => ColorTranslator.FromHtml(hex);

    public static readonly Palette PCalm = new("calm", "Calm (clair)", true,
        Bg: H("#EFE9E1"), Card: H("#F8F4EE"), CardHover: H("#E9E2D8"), BorderDark: H("#D6CCBF"), Border: H("#E0D8CC"), BorderLight: H("#C9BDAF"),
        Gold: H("#687F6E"), GoldDark: H("#8C9C90"), Lime: H("#7E857F"), Text: H("#2F3A33"), SubText: H("#7E847F"),
        Green: H("#5E9563"), Red: H("#C0604C"), Input: H("#FBF9F5"),
        Side: H("#EFE9E1"), OnAccent: Color.White);

    public static readonly Palette PGold = new("gold", "Gold (sombre)", false,
        Bg: H("#19171B"), Card: H("#252628"), CardHover: H("#2E2F33"), BorderDark: H("#0F0E10"), Border: H("#3A3B40"), BorderLight: H("#55565C"),
        Gold: H("#D29F22"), GoldDark: H("#9C7A26"), Lime: H("#B8923A"), Text: H("#EEE6D3"), SubText: H("#958E83"),
        Green: H("#8FBF6A"), Red: H("#D9566E"), Input: H("#1D1D20"),
        Side: H("#19171B"), OnAccent: H("#19171B"));

    public static readonly Palette PGalaxy = new("galaxy", "Galaxy (nuit)", false,
        Bg: H("#0A1026"), Card: H("#142B52"), CardHover: H("#1B3766"), BorderDark: H("#070B1C"), Border: H("#254A7A"), BorderLight: H("#5D7EA8"),
        Gold: H("#D4B06A"), GoldDark: H("#A88A4E"), Lime: H("#7F9BC2"), Text: H("#F8F6EE"), SubText: H("#9FB0C8"),
        Green: H("#8FCB9B"), Red: H("#E07A7A"), Input: H("#101C3C"),
        Side: H("#0A1026"), OnAccent: H("#0A1026"));

    public static readonly Palette PMono = new("monochrome", "Monochrome (gris)", false,
        Bg: H("#1E1E20"), Card: H("#2A2A2D"), CardHover: H("#323235"), BorderDark: H("#141416"), Border: H("#3C3C3F"), BorderLight: H("#505052"),
        Gold: H("#A8A8AB"), GoldDark: H("#727274"), Lime: H("#8E8E91"), Text: H("#DADADC"), SubText: H("#7F8C8D"),
        Green: H("#8FBF6A"), Red: H("#D9566E"), Input: H("#1A1A1C"),
        Side: H("#1E1E20"), OnAccent: H("#1E1E20"));

    public static readonly Palette[] All = { PCalm, PGold, PGalaxy, PMono };
    public static Palette P { get; private set; } = PCalm;

    public static Palette Find(string? name) => All.FirstOrDefault(p => p.Name.Equals(name ?? "", StringComparison.OrdinalIgnoreCase)) ?? PCalm;

    /// Change de thème : recolore les fenêtres ouvertes (couleurs de l'ancien thème remplacées par celles du nouveau).
    public static event Action? Changed;

    /// Réglages d'apparence (Options) : tailles en %, relief 0 à 2. Les fenêtres ouvertes suivent aussitôt.
    public static int PageZoom { get; private set; } = 100;
    public static int GuideZoom { get; private set; } = 100;
    public static int Relief { get; private set; } = 2;
    public static bool GuideFooter { get; private set; } = true;
    public static void SetLook(int pageZoom, int guideZoom, int relief, bool guideFooter)
    {
        GuideFooter = guideFooter;
        PageZoom = Math.Clamp(pageZoom, 85, 150);
        GuideZoom = Math.Clamp(guideZoom, 85, 150);
        Relief = Math.Clamp(relief, 0, 2);
        ClearShadowCache();
        foreach (Form f in Application.OpenForms) f.Invalidate(true);
        Changed?.Invoke();
    }
    public static void Apply(string? name)
    {
        var old = P; var nw = Find(name);
        if (nw == old) return;
        P = nw;
        ClearShadowCache();
        foreach (Form f in Application.OpenForms) { Recolor(f, old, nw); TitleBar(f); f.Invalidate(true); }
        Changed?.Invoke();
    }

    static Color[] Slots(Palette p) => new[] { p.Bg, p.Card, p.Input, p.Text, p.SubText, p.CardHover, p.Side, p.Gold, p.GoldDark, p.Lime, p.Green, p.Red, p.Border, p.BorderLight, p.BorderDark };
    static readonly Dictionary<Palette, Color[]> SlotCache = new();
    static Color[] SlotsOf(Palette p) { if (!SlotCache.TryGetValue(p, out var s)) SlotCache[p] = s = Slots(p); return s; }

    public static Color Map(Color c, Palette from, Palette to)
    {
        if (c.A != 255) return c;
        var a = SlotsOf(from); int argb = c.ToArgb();
        for (int i = 0; i < a.Length; i++) if (a[i].ToArgb() == argb) return SlotsOf(to)[i];
        return c;
    }

    static void Recolor(Control c, Palette from, Palette to)
    {
        if (c.BackColor != Color.Transparent) c.BackColor = Map(c.BackColor, from, to);
        c.ForeColor = Map(c.ForeColor, from, to);
        if (c is ToolStrip ts) foreach (ToolStripItem it in ts.Items) it.ForeColor = Map(it.ForeColor, from, to);
        if (c is Microsoft.Web.WebView2.WinForms.WebView2 wv) wv.DefaultBackgroundColor = to.Bg;
        if (c.IsHandleCreated && (c is ScrollableControl { AutoScroll: true } || c is TextBoxBase)) SetWindowTheme(c.Handle, to.Light ? "Explorer" : "DarkMode_Explorer", null);
        foreach (Control k in c.Controls) Recolor(k, from, to);
        if (c.ContextMenuStrip != null) Recolor(c.ContextMenuStrip, from, to);
    }

    public static Color Bg => P.Bg;
    public static Color Card => P.Card;
    public static Color CardHover => P.CardHover;
    public static Color BorderDark => P.BorderDark;
    public static Color Border => P.Border;
    public static Color BorderLight => P.BorderLight;
    public static Color Gold => P.Gold;
    public static Color GoldDark => P.GoldDark;
    public static Color Lime => P.Lime;
    public static Color Text => P.Text;
    public static Color SubText => P.SubText;
    public static Color Green => P.Green;
    public static Color Red => P.Red;
    public static Color Input => P.Input;
    public static Color Side => P.Side;
    public static Color OnAccent => P.OnAccent;
    public static bool Light => P.Light;
    /// Contour fin des fenêtres (barre flottante, hub) : accent translucide, plus discret sur le thème clair.
    public static Color Outline => Color.FromArgb(Light ? 60 : 80, P.Gold);

    /// Contour et détails des pictogrammes : teinte foncée de leur couleur.
    public static Color PictoOutline(Color c) => ControlPaint.Dark(c, Light ? 0.25f : 0.55f);
    public static Color PictoDetail(Color c) => Light ? Card : ControlPaint.Dark(c, 0.75f);
    static string Pick(params string[] names)
    {
        using var fonts = new InstalledFontCollection();
        foreach (var n in names)
            if (fonts.Families.Any(f => f.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) return n;
        return "Segoe UI";
    }

    static readonly string Display = Pick("Segoe UI Semibold", "Segoe UI");
    static readonly string Body = Pick("Segoe UI");

    // Polices partagées, créées une seule fois par taille : ne jamais les Dispose (elles servent à tous les contrôles
    // et aux dessins ; avant, chaque dessin créait et détruisait ses propres polices).
    static readonly Dictionary<(string, float, FontStyle), Font> Fonts = new();

    // Taille globale de l'interface : tout (polices, marges, boutons, dessins) passe par ce facteur.
    // K : taille des polices (en points, donc déjà suivie par Windows). PxScale : pixels = K × échelle de Windows (125 %, 150 %…).
    public const float K = 0.8f;
    public static readonly float PxScale = K * (Graphics.FromHwnd(IntPtr.Zero).DpiX / 96f);
    public static int Px(int v) => v >= -1 && v <= 1 ? v : (int)MathF.Round(v * PxScale); // 1 px reste 1 px (traits fins)
    public static float Pf(float v) => v * PxScale;
    public static Size Sz(int w, int h) => new(Px(w), Px(h));
    public static Padding Pad(int a) => new(Px(a));
    public static Padding Pad(int l, int t, int r, int b) => new(Px(l), Px(t), Px(r), Px(b));

    static Font Shared(string family, float size, FontStyle style)
    {
        if (!Fonts.TryGetValue((family, size, style), out var f))
            Fonts[(family, size, style)] = f = new Font(family, size * K, style, GraphicsUnit.Point);
        return f;
    }

    public static Font DisplayFont(float size) => Shared(Display, size, FontStyle.Regular);
    public static Font BodyFont(float size, FontStyle style = FontStyle.Regular) => Shared(Body, size, style);

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// Ombre douce « en relief » (style de la maquette) : ombre portée en bas à droite et reflet clair en haut à gauche.
    /// Simule un flou en empilant des contours de plus en plus larges et transparents.
    /// Dessinée une fois par taille dans une image gardée en cache (une douzaine de remplissages anticrénelés
    /// en moins à chaque survol ou redessin), puis simplement recopiée.
    public static void SoftShadow(Graphics g, RectangleF body, float radius, float depth = 1f, Color? glow = null)
    {
        depth *= Relief == 2 ? 1f : Relief == 1 ? 0.45f : 0f;
        if (body.Width <= 0 || body.Height <= 0 || depth <= 0) return;
        int m = (int)Math.Ceiling(Math.Max(2, Math.Round(6 * depth)) * 0.9f + 3f * depth * 1.1f) + 2; // marge occupée par l'ombre
        float x0 = body.X - m, y0 = body.Y - m;
        int ox = (int)Math.Floor(x0), oy = (int)Math.Floor(y0);
        float fx = MathF.Round((x0 - ox) * 4) / 4, fy = MathF.Round((y0 - oy) * 4) / 4; // position au quart de pixel près
        var key = (MathF.Round(body.Width * 4) / 4, MathF.Round(body.Height * 4) / 4, radius, depth, glow?.ToArgb() ?? 0, fx, fy, P.Name);
        if (!ShadowCache.TryGetValue(key, out var bmp))
        {
            if (ShadowCache.Count >= 48) ClearShadowCache();
            bmp = new Bitmap((int)Math.Ceiling(body.Width + fx) + m * 2 + 1, (int)Math.Ceiling(body.Height + fy) + m * 2 + 1, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var bg = Graphics.FromImage(bmp))
                DrawSoftShadow(bg, new RectangleF(m + fx, m + fy, body.Width, body.Height), radius, depth, glow);
            ShadowCache[key] = bmp;
        }
        g.DrawImageUnscaled(bmp, ox, oy);
    }

    static readonly Dictionary<(float, float, float, float, int, float, float, string), Bitmap> ShadowCache = new();
    static void ClearShadowCache() { foreach (var b in ShadowCache.Values) b.Dispose(); ShadowCache.Clear(); }

    static void DrawSoftShadow(Graphics g, RectangleF body, float radius, float depth, Color? glow)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int n = Math.Max(2, (int)Math.Round(6 * depth));
        float off = 3f * depth;
        Color dark = glow ?? (Light ? Color.FromArgb(165, 148, 126) : Color.Black);
        int darkA = glow != null ? 70 : Light ? 75 : 150;
        int lightA = Light ? 190 : 9;
        void Layers(Color c, int baseA, float dx, float dy)
        {
            for (int i = n; i >= 1; i--)
            {
                int a = (int)(baseA * (1 - (i - 1) / (float)n) * 2 / n);
                if (a <= 0) continue;
                var rr = RectangleF.Inflate(body, i * 0.9f, i * 0.9f);
                rr.Offset(dx, dy);
                using var p = Rounded(rr, radius + i * 0.9f);
                using var b = new SolidBrush(Color.FromArgb(Math.Min(255, a), c));
                g.FillPath(b, p);
            }
        }
        if (glow == null) Layers(Color.White, lightA, -off * 0.8f, -off * 0.8f);
        Layers(dark, darkA, off, off * 1.1f);
    }

    /// Bloc : fond arrondi en relief (ombre douce, sans bordure). inset = place laissée autour pour l'ombre.
    public static void PaintCard(Graphics g, Rectangle bounds, Color fill, float radius = 18, int inset = 6, float depth = 1f)
    {
        radius = Pf(radius); inset = Px(inset); depth *= PxScale;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(bounds.X + inset, bounds.Y + inset, bounds.Width - inset * 2 - 1, bounds.Height - inset * 2 - 1);
        if (r.Width <= 2 || r.Height <= 2) return;
        radius = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        SoftShadow(g, r, radius, depth);
        using var path = Rounded(r, radius);
        using var b = new SolidBrush(fill);
        g.FillPath(b, path);
        if (!Light) { using var pen = new Pen(Color.FromArgb(14, 255, 255, 255), 1f); g.DrawPath(pen, path); }
    }
    /// Bas de la barre du haut : pas de séparateur visible (comme la maquette), simple fond.
    public static void PaintPlank(Graphics g, Rectangle r)
    {
        using var bg = new SolidBrush(Bg);
        g.FillRectangle(bg, r);
    }

    // ---------- Fenêtre sombre (barre de titre et barres de défilement) ----------

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);

    public static bool Win11 => Environment.OSVersion.Version.Build >= 22000;

    /// Coins arrondis d'une fenêtre sans bordure : coins natifs lissés sur Windows 11, découpe arrondie sur Windows 10.
    /// Pas d'arrondi quand la fenêtre est agrandie.
    public static Action RoundWindow(Form f, int radius, Func<bool>? hold = null)
    {
        void Apply()
        {
            if (!f.IsHandleCreated || hold?.Invoke() == true) return; // hold : redimensionnement en cours, découpe refaite à la fin
            if (Win11)
            {
                int pref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(f.Handle, 33, ref pref, 4);
                return;
            }
            var old = f.Region;
            if (f.WindowState == FormWindowState.Maximized) f.Region = null;
            else
            {
                using var p = Rounded(new RectangleF(0, 0, f.Width, f.Height), radius);
                f.Region = new Region(p);
            }
            old?.Dispose();
        }
        f.HandleCreated += (_, _) => Apply();
        f.Resize += (_, _) => Apply();
        Apply();
        return Apply;
    }

    // ---------- Fenêtres à transparence par pixel (coins lissés, ombre douce) ----------

    [StructLayout(LayoutKind.Sequential)] struct LPOINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct LSIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref LPOINT dst, ref LSIZE size, IntPtr hdcSrc, ref LPOINT src, int key, ref BLEND blend, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

    /// Affiche une image ARGB comme contenu d'une fenêtre WS_EX_LAYERED (bords anticrénelés, transparence réelle).
    public static void PresentLayered(IntPtr hwnd, Bitmap bmp, Point location)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
        try
        {
            var size = new LSIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new LPOINT();
            var dst = new LPOINT { x = location.X, y = location.Y };
            var blend = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
            UpdateLayeredWindow(hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
        }
        finally { SelectObject(mem, old); DeleteObject(hbmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
    }

    /// Ombre portée douce et diffuse autour d'un rectangle arrondi (pour les fenêtres à transparence par pixel).
    public static void WindowShadow(Graphics g, RectangleF body, float radius, int spread)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int baseA = Light ? 42 : 110;
        Color c = Light ? Color.FromArgb(120, 100, 80) : Color.Black;
        for (int i = spread; i >= 1; i--)
        {
            float t = i / (float)spread;
            int a = (int)(baseA * (1 - t) * (1 - t) * 3 / spread) + 1;
            var rr = RectangleF.Inflate(body, i, i);
            rr.Offset(0, spread * 0.25f);
            using var p = Rounded(rr, radius + i);
            using var b = new SolidBrush(Color.FromArgb(Math.Min(255, a), c));
            g.FillPath(b, p);
        }
    }

    /// Barre de titre claire ou sombre selon le thème.
    public static void TitleBar(Form f) { if (f.IsHandleCreated) DarkTitleBar(f.Handle); }

    public static void DarkTitleBar(IntPtr hwnd)
    {
        int on = Light ? 0 : 1;
        if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref on, 4); // anciennes versions de Windows 10
    }

    public static void DarkScrollBars(Control c)
    {
        if (c.IsHandleCreated) SetWindowTheme(c.Handle, Light ? "Explorer" : "DarkMode_Explorer", null);
        else c.HandleCreated += (_, _) => SetWindowTheme(c.Handle, Light ? "Explorer" : "DarkMode_Explorer", null);
    }
}

/// Bouton pilule (couleur d'accent quand Highlight = true).
public class WoodButton : Control
{
    bool _hover, _down, _highlight;
    // états animés (0..1) : survol, appui, accent
    float _hoverT, _downT, _hlT;
    long _lastTick;

    static readonly System.Windows.Forms.Timer Anim = new() { Interval = 15 };
    static readonly HashSet<WoodButton> Live = new();
    static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    static WoodButton()
    {
        Anim.Tick += (_, _) =>
        {
            foreach (var b in Live.ToArray()) if (!b.Step()) Live.Remove(b);
            if (Live.Count == 0) Anim.Stop();
        };
    }

    void Kick()
    {
        if (!IsHandleCreated || IsDisposed || !Visible) { Snap(); Invalidate(); return; }
        if (Live.Add(this)) _lastTick = Clock.ElapsedMilliseconds;
        if (!Anim.Enabled) Anim.Start();
    }
    void Snap() { _hoverT = _hover && !_down ? 1 : 0; _downT = _down ? 1 : 0; _hlT = _highlight ? 1 : 0; }

    static float Toward(float v, float target, float dt, float ms) =>
        v < target ? Math.Min(target, v + dt / ms) : Math.Max(target, v - dt / ms);

    /// Avance l'animation ; renvoie false quand tout est arrivé.
    bool Step()
    {
        if (IsDisposed) return false;
        long now = Clock.ElapsedMilliseconds;
        float dt = Math.Clamp(now - _lastTick, 1, 50);
        _lastTick = now;
        // appui très rapide, relâchement un peu plus doux
        _downT = Toward(_downT, _down ? 1 : 0, dt, _down ? 60 : 150);
        _hoverT = Toward(_hoverT, _hover && !_down ? 1 : 0, dt, 110);
        _hlT = Toward(_hlT, _highlight ? 1 : 0, dt, 150);
        Invalidate();
        return _downT != (_down ? 1 : 0) || _hoverT != (_hover && !_down ? 1 : 0) || _hlT != (_highlight ? 1 : 0);
    }

    protected override void Dispose(bool disposing) { Live.Remove(this); base.Dispose(disposing); }

    static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    static float Ease(float t) => t * t * (3 - 2 * t);

    public WoodButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ForeColor = Theme.Text;
        Font = Theme.DisplayFont(11);
        Cursor = Cursors.Hand;
        Size = Theme.Sz(120, 32);
    }

    public bool Highlight { get => _highlight; set { if (_highlight == value) return; _highlight = value; Kick(); } }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Kick(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Kick(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Kick(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Kick(); base.OnMouseUp(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnVisibleChanged(EventArgs e) { if (!Visible) { _down = false; Snap(); } base.OnVisibleChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float hv = Ease(_hoverT), dn = Ease(_downT), hl = Ease(_hlT);
        // corps en retrait : la place autour sert à l'ombre en relief (qui ne doit pas être coupée au bord du contrôle)
        var r0 = new RectangleF(Theme.Pf(3.5f), Theme.Pf(3), Width - Theme.Pf(8), Height - Theme.Pf(8));
        // appui : le bouton s'enfonce (descend d'1 px et rétrécit légèrement), puis revient
        float shrink = Math.Min(r0.Width, r0.Height) * 0.05f * dn;
        var r = new RectangleF(r0.X + shrink, r0.Y + shrink + 1.2f * dn, r0.Width - 2 * shrink, r0.Height - 2 * shrink);
        float radius = Width > Height * 1.4f ? r.Height / 2 : Math.Min(Theme.Pf(12), r.Height / 2);
        Color baseFill = Mix(Theme.Card, Theme.Gold, hl);
        Color hoverFill = Theme.Light
            ? Mix(Color.FromArgb(253, 251, 248), ControlPaint.Dark(Theme.Gold, 0.06f), hl)
            : Mix(ControlPaint.Light(Theme.Card, 0.18f), ControlPaint.Light(Theme.Gold, 0.08f), hl);
        Color downFill = Theme.Light ? ControlPaint.Dark(baseFill, 0.06f) : ControlPaint.Dark(baseFill, 0.1f);
        Color fill = Mix(Mix(baseFill, hoverFill, hv), downFill, dn);
        // ombre : quelques paliers seulement (les ombres sont mises en cache par taille/profondeur)
        float depth = (dn < 0.3f ? 0.42f : dn < 0.7f ? 0.22f : 0f) * Theme.PxScale;
        if (depth > 0)
        {
            float r0rad = Width > Height * 1.4f ? r0.Height / 2 : Math.Min(Theme.Pf(12), r0.Height / 2);
            Color? glow = hl >= 0.5f ? (Theme.Light ? Color.FromArgb(86, 105, 91) : Theme.Gold) : null;
            Theme.SoftShadow(g, r0, r0rad, depth, glow);
        }
        using (var path = Theme.Rounded(r, radius))
        {
            using var b = new SolidBrush(fill);
            g.FillPath(b, path);
            if (!Theme.Light && hl < 0.99f) { using var pen = new Pen(Color.FromArgb((int)(16 * (1 - hl)), 255, 255, 255), 1); g.DrawPath(pen, path); }
        }
        // contenu enfoncé avec le corps (TextRenderer ignore les transformations : décalage explicite)
        float dyf = 1.2f * dn; int dy = (int)MathF.Round(dyf);
        var color = Mix(Enabled ? ForeColor : Theme.SubText, Theme.OnAccent, hl);
        string text = Text;
        if (Icon is { } icon)
        {
            float s = Height * 0.5f * (1 - 0.06f * dn);
            Color ic = Mix(IconColor ?? Theme.Gold, Theme.OnAccent, hl);
            if (text.Length == 0)
            {
                Pictos.Draw(g, icon, new RectangleF((Width - s) / 2, (Height - s) / 2 + dyf, s, s), ic);
                return;
            }
            var ts = TextRenderer.MeasureText(g, text, Font, Size.Empty, TextFormatFlags.NoPadding);
            float gap = Theme.Pf(7);
            float total = s + gap + ts.Width;
            float x0 = Math.Max(Theme.Pf(8), (Width - total) / 2);
            Pictos.Draw(g, icon, new RectangleF(x0, (Height - s) / 2 + dyf, s, s), ic);
            TextRenderer.DrawText(g, text, Font, new Rectangle((int)(x0 + s + gap), dy, Width - (int)(x0 + s + gap) - Theme.Px(6), Height), color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            return;
        }
        TextRenderer.DrawText(g, text, Font, new Rectangle(0, dy, Width, Height), color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
    public Picto? Icon { get; set; }
    public Color? IconColor { get; set; }
}

/// Panneau-carte : fond arrondi avec bordure fine.
public class CardPanel : Panel
{
    public CardPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        Padding = Theme.Pad(12);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var bg = new SolidBrush(Parent?.BackColor ?? Theme.Bg);
        e.Graphics.FillRectangle(bg, ClientRectangle);
        Theme.PaintCard(e.Graphics, ClientRectangle, BackColor);
    }
}

/// Titre de section (petites majuscules discrètes).
public class SectionLabel : Label
{
    public SectionLabel(string text)
    {
        Text = text.ToUpperInvariant();
        Font = Theme.BodyFont(8.25f, FontStyle.Bold);
        ForeColor = Theme.Lime;
        AutoSize = true;
        Margin = Theme.Pad(2, 4, 2, 6);
        BackColor = Color.Transparent;
    }
}

/// Bulle d'aide aux couleurs du thème (fond de carte, texte du thème, filet discret), au lieu de la bulle jaune/blanche de Windows.
public class ThemeTip : ToolTip
{
    static Font TipFont => Theme.BodyFont(9f);
    static readonly int PadX = Theme.Px(10), PadY = Theme.Px(6);
    string? _shown; // texte passé à Show (GetToolTip ne le connaît pas)

    public new void Show(string text, IWin32Window window, int x, int y, int duration) { _shown = text; base.Show(text, window, x, y, duration); }

    public ThemeTip()
    {
        OwnerDraw = true;
        InitialDelay = 300;
        Popup += (_, e) =>
        {
            var s = TextRenderer.MeasureText(GetToolTip(e.AssociatedControl) is { Length: > 0 } t0 ? t0 : _shown ?? " ", TipFont, Theme.Sz(360, 0), TextFormatFlags.WordBreak);
            e.ToolTipSize = new Size(Math.Min(Theme.Px(380), s.Width + PadX * 2), s.Height + PadY * 2);
        };
        Draw += (_, e) =>
        {
            var g = e.Graphics;
            using (var bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, e.Bounds);
            using (var pen = new Pen(Theme.Light ? Theme.BorderLight : Theme.Border)) g.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            TextRenderer.DrawText(g, e.ToolTipText, TipFont, new Rectangle(PadX, PadY, e.Bounds.Width - PadX * 2, e.Bounds.Height - PadY * 2), Theme.Text,
                TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        };
    }
}

/// En-tête de section dépliable : flèche + titre ; un clic ouvre ou ferme la section.
public class FoldHeader : Control
{
    bool _open, _hover;
    public event Action<bool>? Toggled;

    public FoldHeader(string title)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Text = title;
        Height = Theme.Px(34);
        Cursor = Cursors.Hand;
        BackColor = Theme.Bg;
        Font = Theme.BodyFont(8.25f, FontStyle.Bold);
    }

    public bool Open { get => _open; set { if (_open == value) return; _open = value; Invalidate(); Toggled?.Invoke(value); } }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { Open = !Open; base.OnMouseClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, Theme.Px(2), Width - 1, Height - Theme.Px(5));
        if (_hover) Theme.PaintCard(g, r, Theme.Card, 14, inset: 3, depth: 0.45f);
        // chevron : vers la droite fermé, vers le bas ouvert
        float cx = Theme.Pf(16), cy = Height / 2f, a = Theme.Pf(4), b = Theme.Pf(2);
        using var pen = new Pen(_hover ? Theme.Gold : Theme.GoldDark, Theme.Pf(2f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (_open) g.DrawLines(pen, new[] { new PointF(cx - a, cy - b), new PointF(cx, cy + b), new PointF(cx + a, cy - b) });
        else g.DrawLines(pen, new[] { new PointF(cx - b, cy - a), new PointF(cx + b, cy), new PointF(cx - b, cy + a) });
        TextRenderer.DrawText(g, Text.ToUpperInvariant(), Font, new Rectangle(Theme.Px(30), 0, Width - Theme.Px(34), Height), _hover || _open ? Theme.Text : Theme.Lime,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

public enum Picto { Accounts, Keyboard, Monitor, Star, StarEmpty, Up, Down, Cross, Log, Link, Play, Egg, Refresh, Book, Back, Menu, Gear, Skull, Pin, Minimize, Maximize, Restore, Pencil, Route, Hammer, Target, Sword }

/// Pictogrammes dessinés à la main.
public static class Pictos
{
    /// Pictogrammes d'interface au trait (style de la maquette) ; l'œuf de Dofus garde son dessin plein.
    public static void Draw(Graphics g, Picto kind, RectangleF r, Color color)
    {
        if (kind == Picto.Egg) { DrawSolid(g, kind, r, color); return; }
        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = r.Width / 24f;
        PointF P(float x, float y) => new(r.X + x * k, r.Y + y * k);
        RectangleF R(float x, float y, float w, float h) => new(r.X + x * k, r.Y + y * k, w * k, h * k);
        using var pen = new Pen(color, Math.Max(1.3f, 1.8f * k)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(color);
        void L(params float[] v) { var pts = new PointF[v.Length / 2]; for (int i = 0; i < pts.Length; i++) pts[i] = P(v[i * 2], v[i * 2 + 1]); g.DrawLines(pen, pts); }
        void RR(float x, float y, float w, float h, float rad) { using var p = Theme.Rounded(R(x, y, w, h), rad * k); g.DrawPath(pen, p); }
        void Dot(float x, float y, float d) => g.FillEllipse(fill, R(x - d / 2, y - d / 2, d, d));

        switch (kind)
        {
            case Picto.Accounts:
                g.DrawEllipse(pen, R(5.6f, 4.6f, 6.8f, 6.8f));
                g.DrawArc(pen, R(3, 14, 12, 12), 180, 180);
                g.DrawArc(pen, R(12.6f, 4.6f, 6.8f, 6.6f), -90, 180);
                L(18, 14.4f, 19.6f, 15.6f, 20.6f, 17.4f, 21, 20);
                break;
            case Picto.Keyboard:
                RR(2.5f, 6, 19, 12, 2.5f);
                foreach (var x in new[] { 6f, 10f, 14f, 18f }) Dot(x, 10, 1.9f);
                L(7, 14, 17, 14);
                break;
            case Picto.Monitor:
                RR(3, 4, 18, 12, 2.5f);
                L(9, 20, 15, 20); L(12, 16, 12, 20);
                break;
            case Picto.Book:
                L(12, 6.5f, 10, 5, 7, 4.5f, 3.5f, 5, 3.5f, 18, 7, 17.5f, 10, 18, 12, 19.5f, 14, 18, 17, 17.5f, 20.5f, 18, 20.5f, 5, 17, 4.5f, 14, 5, 12, 6.5f);
                L(12, 6.5f, 12, 19.5f);
                break;
            case Picto.Skull:
            {
                using var p = new GraphicsPath();
                p.AddArc(R(4.5f, 3, 15, 15), 140, 260);
                p.AddLine(P(16.5f, 16.5f), P(16.5f, 20));
                p.AddLine(P(16.5f, 20), P(7.5f, 20));
                p.AddLine(P(7.5f, 20), P(7.5f, 16.5f));
                p.CloseFigure();
                g.DrawPath(pen, p);
                g.DrawEllipse(pen, R(7.7f, 9.4f, 3.2f, 3.2f));
                g.DrawEllipse(pen, R(13.1f, 9.4f, 3.2f, 3.2f));
                L(10.5f, 20, 10.5f, 18); L(13.5f, 20, 13.5f, 18);
                break;
            }
            case Picto.Pin:
            {
                // punaise inclinée à 45° : tête, corps évasé, aiguille
                var st = g.Save();
                g.TranslateTransform(r.X + 12 * k, r.Y + 12 * k); g.RotateTransform(45); g.TranslateTransform(-(r.X + 12 * k), -(r.Y + 12 * k));
                L(8.5f, 3, 15.5f, 3);
                L(10, 3, 10, 9.5f, 6.5f, 13.5f, 17.5f, 13.5f, 14, 9.5f, 14, 3);
                L(12, 13.5f, 12, 21.5f);
                g.Restore(st);
                break;
            }            case Picto.Refresh:
                // deux flèches en arc (tracé de la maquette)
                g.DrawArc(pen, R(4, 4, 16, 16), -7, -133);
                L(5.9f, 6.2f, 4, 8);
                L(4, 4, 4, 8, 8, 8);
                g.DrawArc(pen, R(4, 4, 16, 16), 173, -133);
                L(18.1f, 17.8f, 20, 16);
                L(20, 20, 20, 16, 16, 16);
                break;            case Picto.Back:
                L(19, 12, 5, 12); L(11, 6, 5, 12, 11, 18);
                break;
            case Picto.Up: L(6, 14.5f, 12, 8.5f, 18, 14.5f); break;
            case Picto.Down: L(6, 9.5f, 12, 15.5f, 18, 9.5f); break;
            case Picto.Cross: L(6.5f, 6.5f, 17.5f, 17.5f); L(17.5f, 6.5f, 6.5f, 17.5f); break;
            case Picto.Route: // chemin sinueux qui mène à un drapeau
            {
                Dot(4.5f, 19.5f, 4);
                g.DrawBezier(pen, P(4.5f, 19.5f), P(17, 20.5f), P(4, 12.5f), P(16, 13));
                L(16, 14, 16, 2.5f);
                using (var flag = new GraphicsPath()) { flag.AddPolygon(new[] { P(16, 3), P(21.5f, 5.5f), P(16, 8) }); g.FillPath(fill, flag); g.DrawPath(pen, flag); }
            }
                break;
            case Picto.Hammer: L(10.5f, 8.5f, 14.5f, 4.5f, 19.5f, 9.5f, 15.5f, 13.5f, 10.5f, 8.5f); L(13, 11, 4.5f, 19.5f); break; // marteau (outils)
            case Picto.Target: g.DrawEllipse(pen, R(4, 4, 16, 16)); g.DrawEllipse(pen, R(8.5f, 8.5f, 7, 7)); Dot(12, 12, 2.4f); break; // cible (Metamob)
            case Picto.Pencil: L(15, 5, 19, 9, 9, 19, 5, 19, 5, 15, 15, 5); L(12.5f, 7.5f, 16.5f, 11.5f); break;
            case Picto.Menu: L(5, 7, 19, 7); L(5, 12, 19, 12); L(5, 17, 19, 17); break;
            case Picto.Minimize: L(6.5f, 12, 17.5f, 12); break;
            case Picto.Maximize: RR(6.5f, 6.5f, 11, 11, 2.5f); break;
            case Picto.Restore: RR(5.5f, 8.5f, 10, 10, 2.2f); L(9, 8.5f, 9, 7.7f, 9.8f, 5.5f, 16.3f, 5.5f, 18.5f, 7.7f, 18.5f, 14.2f, 16.3f, 15f, 15.5f, 15f); break;
            case Picto.Log:
                RR(5, 3, 14, 18, 2.5f);
                L(8.5f, 8, 15.5f, 8); L(8.5f, 12, 15.5f, 12); L(8.5f, 16, 13, 16);
                break;
            case Picto.Link:
                L(10, 14, 14, 10);
                L(11, 6.5f, 13.5f, 4, 16.5f, 3.5f, 19, 5, 20.5f, 7.5f, 20, 10.5f, 17.5f, 13);
                L(13, 17.5f, 10.5f, 20, 7.5f, 20.5f, 5, 19, 3.5f, 16.5f, 4, 13.5f, 6.5f, 11);
                break;
            case Picto.Gear:
            {
                // roue : anneau, moyeu et 8 dents courtes
                g.DrawEllipse(pen, R(5.5f, 5.5f, 13, 13));
                g.DrawEllipse(pen, R(9.5f, 9.5f, 5, 5));
                using var tooth = new Pen(color, Math.Max(2f, 2.8f * k)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    g.DrawLine(tooth, P(12 + 7.6f * (float)Math.Cos(a), 12 + 7.6f * (float)Math.Sin(a)), P(12 + 9.4f * (float)Math.Cos(a), 12 + 9.4f * (float)Math.Sin(a)));
                }
                break;
            }            case Picto.Star:
            case Picto.StarEmpty:
            {
                var pts = new PointF[10];
                for (int i = 0; i < 10; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 5;
                    float rad = i % 2 == 0 ? 9f : 4f;
                    pts[i] = P(12 + (float)Math.Cos(a) * rad, 12.8f + (float)Math.Sin(a) * rad);
                }
                if (kind == Picto.Star) g.FillPolygon(fill, pts);
                g.DrawPolygon(pen, pts);
                break;
            }
            case Picto.Play:
                g.FillPolygon(fill, new[] { P(8, 5.5f), P(8, 18.5f), P(18.5f, 12) });
                break;
            case Picto.Sword: // épée : lame en diagonale, garde, poignée et pommier
                L(6, 11, 13, 18);
                L(9.5f, 14.5f, 20.5f, 3.5f);
                L(9.5f, 14.5f, 6.5f, 17.5f);
                Dot(5.6f, 18.4f, 2.4f);
                break;
        }
        g.SmoothingMode = oldMode;
    }

    static void DrawSolid(Graphics g, Picto kind, RectangleF r, Color color)
    {
        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(color);
        using var outline = new Pen(Theme.PictoOutline(color), Math.Max(1f, r.Width / 14f)) { LineJoin = LineJoin.Round };
        using var stroke = new Pen(color, Math.Max(1.5f, r.Width / 9f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float w = r.Width, h = r.Height, x = r.X, y = r.Y;

        void Shape(GraphicsPath p) { g.FillPath(fill, p); g.DrawPath(outline, p); }

        switch (kind)
        {
            case Picto.Accounts:
            {
                // personnage du fond (plus sombre) puis personnage devant
                using var back = new SolidBrush(ControlPaint.Dark(color, 0.15f));
                using (var p = new GraphicsPath())
                {
                    p.AddEllipse(x + w * 0.52f, y + h * 0.08f, w * 0.34f, h * 0.34f);
                    p.AddPie(x + w * 0.40f, y + h * 0.46f, w * 0.58f, h * 0.70f, 180, 180);
                    g.FillPath(back, p); g.DrawPath(outline, p);
                }
                using (var p = new GraphicsPath())
                {
                    p.AddEllipse(x + w * 0.14f, y + h * 0.18f, w * 0.38f, h * 0.38f);
                    p.AddPie(x + w * 0.0f, y + h * 0.60f, w * 0.66f, h * 0.76f, 180, 180);
                    Shape(p);
                }
                break;
            }
            case Picto.Keyboard:
            {
                using var p = Theme.Rounded(new RectangleF(x + w * 0.04f, y + h * 0.22f, w * 0.92f, h * 0.58f), w * 0.1f);
                Shape(p);
                using var key = new SolidBrush(Theme.PictoDetail(color));
                float kw = w * 0.13f, kh = h * 0.11f;
                for (int row = 0; row < 2; row++)
                    for (int col = 0; col < 4; col++)
                        g.FillRectangle(key, x + w * (0.16f + col * 0.19f), y + h * (0.33f + row * 0.15f), kw, kh);
                g.FillRectangle(key, x + w * 0.28f, y + h * 0.63f, w * 0.44f, kh);
                break;
            }
            case Picto.Monitor:
            {
                using (var p = Theme.Rounded(new RectangleF(x + w * 0.04f, y + h * 0.10f, w * 0.92f, h * 0.60f), w * 0.07f)) Shape(p);
                using (var screen = new SolidBrush(Theme.PictoDetail(color)))
                    g.FillRectangle(screen, x + w * 0.14f, y + h * 0.20f, w * 0.72f, h * 0.40f);
                using (var p = new GraphicsPath())
                {
                    p.AddPolygon(new[] { new PointF(x + w * 0.42f, y + h * 0.70f), new PointF(x + w * 0.58f, y + h * 0.70f),
                                         new PointF(x + w * 0.66f, y + h * 0.90f), new PointF(x + w * 0.34f, y + h * 0.90f) });
                    Shape(p);
                }
                // petites ondes réseau dans l'écran
                using var wave = new Pen(color, Math.Max(1.2f, w / 16f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(wave, x + w * 0.36f, y + h * 0.30f, w * 0.28f, h * 0.28f, 225, 90);
                g.DrawArc(wave, x + w * 0.42f, y + h * 0.38f, w * 0.16f, h * 0.16f, 225, 90);
                break;
            }
            case Picto.Star:
            case Picto.StarEmpty:
            {
                var pts = new PointF[10];
                for (int i = 0; i < 10; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 5;
                    float rad = (i % 2 == 0 ? 0.48f : 0.2f) * w;
                    pts[i] = new PointF(x + w / 2 + (float)Math.Cos(a) * rad, y + h * 0.53f + (float)Math.Sin(a) * rad);
                }
                using var p = new GraphicsPath();
                p.AddPolygon(pts);
                if (kind == Picto.Star) Shape(p);
                else { using var pen = new Pen(color, Math.Max(1.2f, w / 14f)) { LineJoin = LineJoin.Round }; g.DrawPath(pen, p); }
                break;
            }
            case Picto.Up:
            case Picto.Down:
            {
                bool up = kind == Picto.Up;
                using var p = new GraphicsPath();
                p.AddPolygon(up
                    ? new[] { new PointF(x + w * 0.5f, y + h * 0.2f), new PointF(x + w * 0.88f, y + h * 0.72f), new PointF(x + w * 0.12f, y + h * 0.72f) }
                    : new[] { new PointF(x + w * 0.5f, y + h * 0.8f), new PointF(x + w * 0.88f, y + h * 0.28f), new PointF(x + w * 0.12f, y + h * 0.28f) });
                Shape(p);
                break;
            }
            case Picto.Cross:
                g.DrawLine(stroke, x + w * 0.25f, y + h * 0.25f, x + w * 0.75f, y + h * 0.75f);
                g.DrawLine(stroke, x + w * 0.75f, y + h * 0.25f, x + w * 0.25f, y + h * 0.75f);
                break;
            case Picto.Log:
            {
                using (var p = Theme.Rounded(new RectangleF(x + w * 0.18f, y + h * 0.08f, w * 0.64f, h * 0.84f), w * 0.06f)) Shape(p);
                using var line = new Pen(Theme.PictoDetail(color), Math.Max(1.2f, w / 14f));
                for (int i = 0; i < 4; i++) g.DrawLine(line, x + w * 0.30f, y + h * (0.28f + i * 0.15f), x + w * 0.70f, y + h * (0.28f + i * 0.15f));
                break;
            }
            case Picto.Egg:
            {
                // œuf : plus large en bas, avec un reflet
                using var p = new GraphicsPath();
                var pts = new PointF[48];
                for (int i = 0; i < pts.Length; i++)
                {
                    double t = i * Math.PI * 2 / pts.Length;
                    double widen = 1 + 0.16 * Math.Sin(t);
                    pts[i] = new PointF(x + w * 0.5f + (float)(w * 0.32 * Math.Cos(t) * widen), y + h * 0.54f + (float)(h * 0.42 * Math.Sin(t)));
                }
                p.AddPolygon(pts);
                Shape(p);
                using var shine = new SolidBrush(Color.FromArgb(150, 255, 248, 220));
                g.FillEllipse(shine, x + w * 0.34f, y + h * 0.26f, w * 0.12f, h * 0.2f);
                break;
            }
            case Picto.Menu:
                for (int i = 0; i < 3; i++)
                    g.DrawLine(stroke, x + w * 0.22f, y + h * (0.30f + i * 0.20f), x + w * 0.78f, y + h * (0.30f + i * 0.20f));
                break;
            case Picto.Gear:
            {
                // roue dentée : 8 dents + moyeu
                float cx = x + w * 0.5f, cy = y + h * 0.5f;
                using var p = new GraphicsPath();
                var pts = new List<PointF>();
                for (int i = 0; i < 16; i++)
                {
                    double a0 = (i * 22.5 - 7) * Math.PI / 180, a1 = (i * 22.5 + 7) * Math.PI / 180;
                    float rr = i % 2 == 0 ? w * 0.40f : w * 0.30f;
                    pts.Add(new PointF(cx + (float)(rr * Math.Cos(a0)), cy + (float)(rr * Math.Sin(a0))));
                    pts.Add(new PointF(cx + (float)(rr * Math.Cos(a1)), cy + (float)(rr * Math.Sin(a1))));
                }
                p.AddPolygon(pts.ToArray());
                p.AddEllipse(cx - w * 0.12f, cy - h * 0.12f, w * 0.24f, h * 0.24f);
                p.FillMode = FillMode.Alternate;
                Shape(p);
                break;
            }
            case Picto.Hammer:
            {
                // marteau (outils) : tête carrée inclinée + manche
                using var p = new GraphicsPath();
                PointF Q(float a, float c) => new(x + w * a, y + h * c);
                p.AddPolygon(new[] { Q(0.40f, 0.36f), Q(0.60f, 0.16f), Q(0.86f, 0.42f), Q(0.66f, 0.62f) });
                p.AddPolygon(new[] { Q(0.50f, 0.54f), Q(0.58f, 0.62f), Q(0.22f, 0.94f), Q(0.14f, 0.86f) });
                p.FillMode = FillMode.Winding;
                Shape(p);
                break;
            }
            case Picto.Target:
            {
                // cible (Metamob) : anneau et point central
                using var ring = new Pen(color, Math.Max(1.5f, w * 0.12f));
                g.DrawEllipse(ring, x + w * 0.08f, y + h * 0.08f, w * 0.84f, h * 0.84f);
                g.FillEllipse(fill, x + w * 0.38f, y + h * 0.38f, w * 0.24f, h * 0.24f);
                break;
            }
            case Picto.Skull:
            {
                // crâne (boss) : calotte + mâchoire, orbites et dents creusées
                using var p = new GraphicsPath();
                p.AddEllipse(x + w * 0.16f, y + h * 0.10f, w * 0.68f, h * 0.60f);
                p.AddRectangle(new RectangleF(x + w * 0.30f, y + h * 0.58f, w * 0.40f, h * 0.26f));
                g.FillPath(fill, p);
                using var dark = new SolidBrush(Theme.PictoDetail(color));
                g.FillEllipse(dark, x + w * 0.28f, y + h * 0.34f, w * 0.17f, h * 0.17f);
                g.FillEllipse(dark, x + w * 0.55f, y + h * 0.34f, w * 0.17f, h * 0.17f);
                using var nose = new GraphicsPath();
                nose.AddPolygon(new[] { new PointF(x + w * 0.50f, y + h * 0.52f), new PointF(x + w * 0.45f, y + h * 0.61f), new PointF(x + w * 0.55f, y + h * 0.61f) });
                g.FillPath(dark, nose);
                using var teeth = new Pen(Theme.PictoDetail(color), Math.Max(1f, w / 18f));
                for (int i = 1; i < 4; i++) g.DrawLine(teeth, x + w * (0.30f + i * 0.10f), y + h * 0.70f, x + w * (0.30f + i * 0.10f), y + h * 0.84f);
                g.DrawLine(outline, x + w * 0.30f, y + h * 0.84f, x + w * 0.70f, y + h * 0.84f);
                break;
            }            case Picto.Book:
            {
                // livre ouvert (guides)
                using var left = new GraphicsPath();
                left.AddPolygon(new[] { new PointF(x + w * 0.50f, y + h * 0.26f), new PointF(x + w * 0.08f, y + h * 0.18f),
                                        new PointF(x + w * 0.08f, y + h * 0.78f), new PointF(x + w * 0.50f, y + h * 0.86f) });
                Shape(left);
                using var right = new GraphicsPath();
                right.AddPolygon(new[] { new PointF(x + w * 0.50f, y + h * 0.26f), new PointF(x + w * 0.92f, y + h * 0.18f),
                                         new PointF(x + w * 0.92f, y + h * 0.78f), new PointF(x + w * 0.50f, y + h * 0.86f) });
                Shape(right);
                using var line = new Pen(Theme.PictoDetail(color), Math.Max(1.1f, w / 16f));
                for (int i = 0; i < 3; i++)
                {
                    float ly = y + h * (0.38f + i * 0.13f);
                    g.DrawLine(line, x + w * 0.17f, ly - h * 0.01f, x + w * 0.42f, ly + h * 0.03f);
                    g.DrawLine(line, x + w * 0.58f, ly + h * 0.03f, x + w * 0.83f, ly - h * 0.01f);
                }
                break;
            }
            case Picto.Back:
                g.DrawLine(stroke, x + w * 0.80f, y + h * 0.5f, x + w * 0.24f, y + h * 0.5f);
                g.DrawLine(stroke, x + w * 0.24f, y + h * 0.5f, x + w * 0.46f, y + h * 0.28f);
                g.DrawLine(stroke, x + w * 0.24f, y + h * 0.5f, x + w * 0.46f, y + h * 0.72f);
                break;
            case Picto.Refresh:
            {
                // flèche circulaire (rechercher les mises à jour)
                using var pen = new Pen(color, Math.Max(1.6f, w / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Flat };
                var arc = new RectangleF(x + w * 0.20f, y + h * 0.20f, w * 0.60f, h * 0.60f);
                g.DrawArc(pen, arc, -60, 290);
                double a = -60 * Math.PI / 180;
                float cx = x + w * 0.5f, cy = y + h * 0.5f, rr = w * 0.30f;
                float ex = cx + (float)(rr * Math.Cos(a)), ey = cy + (float)(rr * Math.Sin(a));
                using var head = new GraphicsPath();
                head.AddPolygon(new[] { new PointF(ex - w * 0.20f, ey - h * 0.04f), new PointF(ex + w * 0.12f, ey - h * 0.12f), new PointF(ex + w * 0.04f, ey + h * 0.20f) });
                g.FillPath(fill, head);
                break;
            }
            case Picto.Play:
            {
                using var p = new GraphicsPath();
                p.AddPolygon(new[] { new PointF(x + w * 0.24f, y + h * 0.14f), new PointF(x + w * 0.86f, y + h * 0.5f), new PointF(x + w * 0.24f, y + h * 0.86f) });
                Shape(p);
                break;
            }
            case Picto.Pin:
            {
                // punaise inclinée : tête ronde, collerette, aiguille
                var st = g.Save();
                g.TranslateTransform(x + w * 0.5f, y + h * 0.5f);
                g.RotateTransform(35);
                g.TranslateTransform(-(x + w * 0.5f), -(y + h * 0.5f));
                using (var needle = new Pen(color, Math.Max(1.4f, w / 12f)) { StartCap = LineCap.Flat, EndCap = LineCap.Round })
                    g.DrawLine(needle, x + w * 0.5f, y + h * 0.62f, x + w * 0.5f, y + h * 0.95f);
                using (var p = new GraphicsPath())
                {
                    p.AddPolygon(new[] { new PointF(x + w * 0.22f, y + h * 0.62f), new PointF(x + w * 0.78f, y + h * 0.62f),
                                         new PointF(x + w * 0.64f, y + h * 0.48f), new PointF(x + w * 0.36f, y + h * 0.48f) });
                    Shape(p);
                }
                using (var p = new GraphicsPath())
                {
                    p.AddRectangle(new RectangleF(x + w * 0.38f, y + h * 0.26f, w * 0.24f, h * 0.24f));
                    Shape(p);
                }
                using (var p = new GraphicsPath())
                {
                    p.AddEllipse(x + w * 0.30f, y + h * 0.05f, w * 0.40f, h * 0.26f);
                    Shape(p);
                }
                g.Restore(st);
                break;
            }
            case Picto.Link:
            {
                using var pen = new Pen(color, Math.Max(1.5f, w / 9f));
                g.DrawArc(pen, x + w * 0.08f, y + h * 0.30f, w * 0.48f, h * 0.40f, 60, 240);
                g.DrawArc(pen, x + w * 0.44f, y + h * 0.30f, w * 0.48f, h * 0.40f, 240, 240);
                g.DrawLine(pen, x + w * 0.34f, y + h * 0.5f, x + w * 0.66f, y + h * 0.5f);
                break;
            }
        }
        g.SmoothingMode = oldMode;
    }
}

/// Barre de navigation du haut : pictogramme + libellé, onglet actif souligné en or, version à droite.
public class NavBar : Control
{
    public record Item(Picto Icon, string Label);

    readonly List<Item> _items = new();
    readonly List<Rectangle> _hit = new();
    int _hover = -1;
    int _selected;
    /// Lignes d'état affichées à droite, l'une sous l'autre et alignées en colonnes :
    /// « HUB    v0.6  ·  à jour ».
    public record VersionLine(string Label, string Version, string Status, Color StatusColor);
    List<VersionLine> _lines = new();
    public List<VersionLine> Lines
    {
        get => _lines;
        set { if (!value.SequenceEqual(_lines)) { _lines = value; Invalidate(); } }
    }
    public event Action<int>? SelectedChanged;

    /// Titre affiché à gauche quand la barre n'a pas d'onglets (onglet courant de la barre latérale).
    string _title = "";
    Picto? _titleIcon;
    public void SetTitle(Picto icon, string title) { _titleIcon = icon; _title = title; Invalidate(); PerformLayout(); }

    protected override void OnBackColorChanged(EventArgs e) { base.OnBackColorChanged(e); if (_tools != null) _tools.BackColor = BackColor; }

    /// Boutons propres à l'onglet ouvert, placés juste à droite du titre (ex. onglet Guides).
    Control? _tools;
    public Control? Tools
    {
        get => _tools;
        set
        {
            if (_tools == value) return;
            if (_tools != null) Controls.Remove(_tools);
            _tools = value;
            if (_tools != null) { _tools.BackColor = BackColor; Controls.Add(_tools); } // détachée pendant un changement de thème : reprend la couleur actuelle
            PerformLayout();
        }
    }

    int TitleRight()
    {
        if (_title.Length == 0) return 0;
        var tf = TitleFont;
        return Theme.Px(16) + (_titleIcon != null ? Theme.Px(22 + 9) : 0) + TextRenderer.MeasureText(_title, tf, Size.Empty, TextFormatFlags.NoPadding).Width;
    }

    static Font TitleFont => Theme.BodyFont(12f, FontStyle.Bold);

    /// Bouton « rechercher les mises à jour » à droite des lignes de version.
    public WoodButton UpdateButton { get; } = new() { Icon = Picto.Refresh, Size = Theme.Sz(36, 36), TabStop = false };

    /// Bouton « barre flottante » (toujours au premier plan), à gauche du bouton de mise à jour.
    public WoodButton PinButton { get; } = new() { Icon = Picto.Pin, Size = Theme.Sz(36, 36), TabStop = false };

    /// Boutons de la fenêtre (réduire, agrandir, fermer) : la fenêtre n'a plus de barre de titre Windows.
    public WindowButton MinButton { get; } = new(Picto.Minimize);
    public WindowButton MaxButton { get; } = new(Picto.Maximize);
    public WindowButton CloseButton { get; } = new(Picto.Cross) { Danger = true };

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    // glisser la barre (hors onglets et boutons) déplace la fenêtre ; double-clic : agrandir / restaurer
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _hit.Any(r => r.Contains(e.Location)) || FindForm() is not Form f) return;
        if (e.Clicks == 2) { f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; return; }
        ReleaseCapture();
        SendMessage(f.Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
    }

    public NavBar()
    {
        Controls.Add(UpdateButton);
        Controls.Add(PinButton);
        Controls.Add(MinButton);
        Controls.Add(MaxButton);
        Controls.Add(CloseButton);
        MinButton.Click += (_, _) => { if (FindForm() is Form f) f.WindowState = FormWindowState.Minimized; };
        MaxButton.Click += (_, _) => { if (FindForm() is Form f) f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; };
        CloseButton.Click += (_, _) => FindForm()?.Close();
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = Theme.Px(64);
        Dock = DockStyle.Top;
        BackColor = Theme.Bg;
        Font = Theme.DisplayFont(12.5f);
    }

    public void Add(Picto icon, string label) { _items.Add(new Item(icon, label)); Invalidate(); }

    public int Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); SelectedChanged?.Invoke(value); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = _hit.FindIndex(r => r.Contains(e.Location));
        if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int p8 = Theme.Px(8), p2 = Theme.Px(2);
        int wy = (Height - p8 - CloseButton.Height) / 2;
        CloseButton.Location = new Point(Width - p8 - CloseButton.Width, wy);
        MaxButton.Location = new Point(CloseButton.Left - p2 - MaxButton.Width, wy);
        MinButton.Location = new Point(MaxButton.Left - p2 - MinButton.Width, wy);
        if (FindForm() is Form ff) MaxButton.Icon = ff.WindowState == FormWindowState.Maximized ? Picto.Restore : Picto.Maximize;
        UpdateButton.Location = new Point(MinButton.Left - Theme.Px(12) - UpdateButton.Width, (Height - p8 - UpdateButton.Height) / 2);
        PinButton.Location = new Point(UpdateButton.Left - Theme.Px(6) - PinButton.Width, UpdateButton.Top);
        if (_tools != null) _tools.Location = new Point(TitleRight() + Theme.Px(20), (Height - p8 - _tools.Height) / 2);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int h = _hit.FindIndex(r => r.Contains(e.Location));
        if (h >= 0 && h != _selected) Selected = h;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        _hit.Clear();

        int iconPx = Theme.Px(22), sp = Theme.Px(7);
        int x = Theme.Px(14);
        int plankH = Theme.Px(8);
        int textY = (Height - plankH) / 2;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            string label = it.Label.ToUpperInvariant();
            var labelSize = TextRenderer.MeasureText(g, label, Font, Size.Empty, TextFormatFlags.NoPadding);
            int w = iconPx + sp + labelSize.Width;
            var hit = new Rectangle(x - Theme.Px(6), 0, w + Theme.Px(12), Height - plankH);
            _hit.Add(hit);

            bool active = i == _selected;
            Color iconColor = active ? Theme.Gold : i == _hover ? ControlPaint.Light(Theme.GoldDark, 0.3f) : Theme.GoldDark;
            Color textColor = active ? Theme.Gold : i == _hover ? Theme.Gold : Theme.Text;

            Pictos.Draw(g, it.Icon, new RectangleF(x, textY - iconPx / 2f, iconPx, iconPx), iconColor);
            TextRenderer.DrawText(g, label, Font, new Point(x + iconPx + sp, textY - labelSize.Height / 2), textColor, TextFormatFlags.NoPadding);

            if (active)
            {
                using var u = new SolidBrush(Theme.Gold);
                g.FillRectangle(u, x, Height - plankH - Theme.Px(5), w, Theme.Px(3));
            }
            x += w + Theme.Px(26);
        }

        if (_items.Count == 0 && _title.Length > 0)
        {
            int ix = Theme.Px(16);
            if (_titleIcon is Picto ti)
            {
                Pictos.Draw(g, ti, new RectangleF(ix, textY - iconPx / 2f, iconPx, iconPx), Theme.Gold);
                ix += iconPx + Theme.Px(9);
            }
            var tf = TitleFont;
            string label = _title;
            var ts = TextRenderer.MeasureText(g, label, tf, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, label, tf, new Point(ix, textY - ts.Height / 2), Theme.Text, TextFormatFlags.NoPadding);
        }

        if (_lines.Count > 0)
        {
            // Petit tableau à 3 colonnes : libellé (or) | version | état (vert/rouge/gris)
            var lf = Theme.DisplayFont(8.5f);
            var vf = Theme.BodyFont(8.25f);
            const TextFormatFlags F = TextFormatFlags.NoPadding;
            int gap = Theme.Px(8);
            int wl = _lines.Max(l => TextRenderer.MeasureText(g, l.Label, lf, Size.Empty, F).Width);
            int wv = _lines.Max(l => TextRenderer.MeasureText(g, l.Version, vf, Size.Empty, F).Width);
            int wd = TextRenderer.MeasureText(g, "·", vf, Size.Empty, F).Width;
            int ws = _lines.Max(l => TextRenderer.MeasureText(g, l.Status, vf, Size.Empty, F).Width);
            int rowH = TextRenderer.MeasureText(g, "Hg", vf, Size.Empty, F).Height + 2;
            int right = PinButton.Visible ? PinButton.Left - Theme.Px(10) : UpdateButton.Visible ? UpdateButton.Left - Theme.Px(10) : Width - Theme.Px(12);
            int xl = right - ws - gap - wd - gap - wv - gap - wl;
            // fenêtre étroite : pas assez de place à droite du titre (et des boutons de l'onglet) → lignes masquées
            int leftLimit = Math.Max(TitleRight(), _tools is { Visible: true } ? _tools.Right : 0) + Theme.Px(14);
            if (xl < leftLimit)
            {
                // fenêtre étroite : « ● HUB v1.0.24 » puis « ● AGENT v1.0.24 » ; la pastille donne l'état (vert, rouge, gris)
                var cf = Theme.DisplayFont(7.5f);
                var cv = Theme.BodyFont(7.5f);
                int dot = Theme.Px(7), d5 = Theme.Px(5), d4 = Theme.Px(4);
                int cw = _lines.Max(l => dot + d5 + TextRenderer.MeasureText(g, l.Label, cf, Size.Empty, F).Width + d4 + TextRenderer.MeasureText(g, l.Version, cv, Size.Empty, F).Width);
                if (right - cw < leftLimit) goto skipLines;
                int cx0 = right - cw, crow = TextRenderer.MeasureText(g, "Hg", cv, Size.Empty, F).Height + 2;
                int cy0 = textY - crow * _lines.Count / 2;
                for (int i = 0; i < _lines.Count; i++)
                {
                    var l = _lines[i];
                    int y = cy0 + i * crow;
                    using (var brush = new SolidBrush(l.StatusColor)) g.FillEllipse(brush, cx0, y + (crow - dot) / 2, dot, dot);
                    int tx = cx0 + dot + d5;
                    TextRenderer.DrawText(g, l.Label, cf, new Point(tx, y + 1), Theme.GoldDark, F);
                    tx += TextRenderer.MeasureText(g, l.Label, cf, Size.Empty, F).Width + d4;
                    TextRenderer.DrawText(g, l.Version, cv, new Point(tx, y), Theme.SubText, F);
                }
                goto skipLines;
            }
            int xv = xl + wl + gap, xd = xv + wv + gap, xs = xd + wd + gap;
            int y0 = textY - rowH * _lines.Count / 2;
            for (int i = 0; i < _lines.Count; i++)
            {
                var l = _lines[i];
                int y = y0 + i * rowH;
                TextRenderer.DrawText(g, l.Label, lf, new Point(xl, y + 1), Theme.GoldDark, F);
                TextRenderer.DrawText(g, l.Version, vf, new Point(xv, y), Theme.SubText, F);
                TextRenderer.DrawText(g, "·", vf, new Point(xd, y), Theme.SubText, F);
                TextRenderer.DrawText(g, l.Status, vf, new Point(xs, y), l.StatusColor, F);
            }
        }
        skipLines:

        Theme.PaintPlank(g, new Rectangle(0, Height - plankH, Width, plankH));
    }
}

/// Petit bouton plat de fenêtre (réduire / agrandir / fermer) : pastille au survol, rouge pour fermer.
public class WindowButton : Control
{
    bool _hover, _down;
    Picto _icon;
    public bool Danger { get; set; }
    public Picto Icon { get => _icon; set { if (_icon != value) { _icon = value; Invalidate(); } } }

    public WindowButton(Picto icon)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        _icon = icon;
        BackColor = Color.Transparent;
        Size = Theme.Sz(30, 30);
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color ic = Theme.SubText;
        if (_hover)
        {
            Color bg = Danger ? Color.FromArgb(_down ? 200 : 230, 214, 84, 72) : Theme.Light ? Color.FromArgb(_down ? 40 : 24, 47, 58, 51) : Color.FromArgb(_down ? 40 : 24, 255, 255, 255);
            using var b = new SolidBrush(bg);
            g.FillEllipse(b, 1, 1, Width - 3, Height - 3);
            ic = Danger ? Color.White : Theme.Text;
        }
        float s = Height * 0.55f;
        Pictos.Draw(g, _icon, new RectangleF((Width - s) / 2, (Height - s) / 2, s, s), ic);
    }
}

/// Barre latérale (à gauche, sous la barre du haut) : onglets sous forme de pictogrammes, l'actif sur fond de carte avec un trait doré.
public class SideBar : Control
{
    public record Item(Picto Icon, string Label);

    readonly List<Item> _items = new();
    readonly ThemeTip _tip = new();
    int _hover = -1, _selected;
    static readonly int Cell = Theme.Px(50), Top0 = Theme.Px(10), Gap = Theme.Px(6), PlankW = 0;
    public event Action<int>? SelectedChanged;

    public SideBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Width = Theme.Px(62);
        Dock = DockStyle.Left;
        BackColor = Theme.Side;
    }

    public IReadOnlyList<Item> Items => _items;
    public void Add(Picto icon, string label) { _items.Add(new Item(icon, label)); Invalidate(); }

    public int Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); SelectedChanged?.Invoke(value); }
    }

    Rectangle CellRect(int i) => new(Gap, Top0 + i * (Cell + Gap), Width - PlankW - Gap * 2, Cell);

    int HitTest(Point p) { for (int i = 0; i < _items.Count; i++) if (CellRect(i).Contains(p)) return i; return -1; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h == _hover) return;
        _hover = h;
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        if (h >= 0) _tip.Show(_items[h].Label, this, Width + Theme.Px(4), CellRect(h).Top + Cell / 2 - Theme.Px(10), 1500);
        else _tip.Hide(this);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; _tip.Hide(this); Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h >= 0 && h != _selected) Selected = h;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 0; i < _items.Count; i++)
        {
            var r = CellRect(i);
            bool active = i == _selected, hover = i == _hover;
            if (active || hover)
            {
                // bouton en relief : franc pour l'onglet actif, léger au survol
                Theme.PaintCard(g, r, Theme.Card, 14, inset: 4, depth: active ? 0.8f : 0.4f);
            }
            int icon = Theme.Px(24);
            Color c = active ? Theme.Gold : hover ? Theme.Text : Theme.SubText;
            Pictos.Draw(g, _items[i].Icon, new RectangleF(r.X + (r.Width - icon) / 2f, r.Y + (r.Height - icon) / 2f, icon, icon), c);
        }
    }
}