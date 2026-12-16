using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DofusTurnFocus.Hub;

/// Roue radiale : s'affiche sous la souris tant que le raccourci est maintenu,
/// la part survolée au relâchement est sélectionnée. Ne prend jamais le focus.
/// Fenêtre "layered" : anneau semi-transparent aux couleurs du thème (Calm ou Gold).
public sealed class RadialMenu : Form
{
    static readonly int Diameter = Theme.Px(190), InnerRadius = Theme.Px(20), IconSize = Theme.Px(26);
    // Fond de carte du thème, assez opaque pour rester lisible par-dessus le jeu ; part survolée = couleur d'accent.
    static Color Disc => Color.FromArgb(Theme.Light ? 225 : 215, Theme.Card);
    static Color DiscHover => Color.FromArgb(Theme.Light ? 235 : 225, Theme.Gold);

    readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    List<Account> _items = new();
    int _hover = -1;

    public RadialMenu()
    {
        WindowFade.Attach(this);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(Diameter, Diameter);
        _timer.Tick += (_, _) => UpdateHover();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00080000 /* WS_EX_LAYERED */ | 0x08000000 /* WS_EX_NOACTIVATE */
                        | 0x00000080 /* WS_EX_TOOLWINDOW */ | 0x00000008 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    public bool IsOpen => Visible;

    public void ShowAt(Point center, List<Account> items, string? current)
    {
        if (items.Count == 0) return;
        _items = items;
        _hover = -1;
        Location = new Point(center.X - Diameter / 2, center.Y - Diameter / 2);
        _ = Handle;
        Present();
        Show();
        _timer.Start();
    }

    /// Ferme la roue et renvoie le compte survolé (ou null).
    public Account? CloseAndSelect()
    {
        if (!Visible) return null;
        UpdateHover();
        _timer.Stop();
        Hide();
        return _hover >= 0 && _hover < _items.Count ? _items[_hover] : null;
    }

    void UpdateHover()
    {
        var p = Cursor.Position;
        double dx = p.X - (Left + Diameter / 2.0);
        double dy = p.Y - (Top + Diameter / 2.0);
        double dist = Math.Sqrt(dx * dx + dy * dy);
        int idx = -1;
        if (dist >= InnerRadius && _items.Count > 0)
        {
            // Angle dans le sens horaire à partir de midi ; la 1re part est centrée en haut.
            double per = 360.0 / _items.Count;
            double angle = (Math.Atan2(dx, -dy) * 180 / Math.PI + per / 2 + 360) % 360;
            idx = (int)(angle / per) % _items.Count;
        }
        if (idx != _hover) { _hover = idx; Present(); }
    }

    /// Dessine la roue dans une image ARGB (utilisé aussi pour l'aperçu).
    public static Bitmap Render(List<Account> items, int hover)
    {
        var bmp = new Bitmap(Diameter, Diameter, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        int n = items.Count;
        if (n == 0) return bmp;
        float per = 360f / n;
        var rect = new RectangleF(1, 1, Diameter - 2, Diameter - 2);
        var center = new PointF(Diameter / 2f, Diameter / 2f);

        // Anneau uni (le trou central reste transparent)
        using var ring = new GraphicsPath();
        ring.AddEllipse(rect);
        ring.AddEllipse(center.X - InnerRadius, center.Y - InnerRadius, InnerRadius * 2, InnerRadius * 2);
        g.CompositingMode = CompositingMode.SourceCopy; // remplace, pour garder la transparence voulue
        using (var disc = new SolidBrush(Disc)) g.FillPath(disc, ring);

        // Part survolée, plus claire
        if (hover >= 0 && hover < n)
        {
            using var part = new GraphicsPath();
            if (n == 1) part.AddEllipse(rect);
            else part.AddPie(rect.X, rect.Y, rect.Width, rect.Height, -90 - per / 2 + hover * per, per);
            using var region = new Region(part);
            region.Intersect(ring);
            using var hb = new SolidBrush(DiscHover);
            g.FillRegion(hb, region);
        }
        g.CompositingMode = CompositingMode.SourceOver;
        // filets : bord extérieur, bord du trou et séparations entre les parts
        using (var rim = new Pen(Theme.Light ? Theme.BorderLight : Theme.Border, 1.2f))
        {
            g.DrawEllipse(rim, rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1, rect.Height - 1);
            g.DrawEllipse(rim, center.X - InnerRadius, center.Y - InnerRadius, InnerRadius * 2, InnerRadius * 2);
            if (n > 1)
                for (int i = 0; i < n; i++)
                {
                    double a = (-90 - per / 2 + i * per) * Math.PI / 180;
                    g.DrawLine(rim, center.X + (float)Math.Cos(a) * (InnerRadius + 2), center.Y + (float)Math.Sin(a) * (InnerRadius + 2),
                        center.X + (float)Math.Cos(a) * (rect.Width / 2 - 2), center.Y + (float)Math.Sin(a) * (rect.Width / 2 - 2));
                }
        }

        var nameFont = Theme.DisplayFont(8);
        using var shadow = new SolidBrush(Theme.Light ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(200, 0, 0, 0));
        using var text = new SolidBrush(Theme.Text);
        using var onAccent = new SolidBrush(Theme.OnAccent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        for (int i = 0; i < n; i++)
        {
            double mid = (-90 + i * per) * Math.PI / 180;
            float r = Diameter * 0.31f;
            float x = center.X + (float)Math.Cos(mid) * r;
            float y = center.Y + (float)Math.Sin(mid) * r;
            g.DrawImage(ClassIcons.Get(items[i].Class, IconSize, items[i].Name), x - IconSize / 2f, y - IconSize + Theme.Px(3), IconSize, IconSize);
            var size = g.MeasureString(items[i].Name, nameFont);
            float tx = x - size.Width / 2, ty = y + Theme.Px(8) - size.Height / 2;
            if (i == hover) { g.DrawString(items[i].Name, nameFont, onAccent, tx, ty); continue; }
            g.DrawString(items[i].Name, nameFont, shadow, tx + 1, ty + 1);
            g.DrawString(items[i].Name, nameFont, text, tx, ty);
        }
        return bmp;
    }

    void Present()
    {
        using var bmp = Render(_items, _hover);
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr old = SelectObject(memDc, hBitmap);
        try
        {
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT();
            var dst = new POINT { x = Left, y = Top };
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
}
