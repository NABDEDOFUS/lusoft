using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DofusTurnFocus.Hub;

/// Cadre lissé de la fenêtre principale sous Windows 10 (qui ne sait pas arrondir une fenêtre proprement) :
/// fenêtre à transparence par pixel placée juste derrière le hub, qui dessine les coins arrondis anticrénelés
/// et l'ombre douce. Le hub est découpé un peu plus à l'intérieur : son bord en escalier tombe sur le fond
/// du cadre, de la même couleur, et ne se voit plus. Traversée par la souris, ne prend jamais le focus.
public sealed class RoundFrame : Form
{
    public static readonly int Radius = Theme.Px(18);
    const int Spread = 16;
    const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    readonly Form _host;
    /// Pendant un redimensionnement : caché (redessiner toute l'ombre à chaque pas ralentit), réaffiché à la fin.
    public bool Paused { get; set; }
    Size _drawn;
    bool _onTop;

    public RoundFrame(Form host)
    {
        _host = host;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "";
        host.Move += (_, _) => Sync();
        host.Resize += (_, _) => Sync();
        host.VisibleChanged += (_, _) => Sync();
        host.FormClosed += (_, _) => Close();
        Theme.Changed += Redraw;
    }

    protected override void Dispose(bool disposing) { Theme.Changed -= Redraw; base.Dispose(disposing); }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    void Redraw() { _drawn = Size.Empty; Sync(); }

    /// Suit le hub : même place (plus la marge de l'ombre), juste derrière lui ; caché s'il est réduit, agrandi ou caché.
    public void Sync()
    {
        if (IsDisposed || _host.IsDisposed || _host.Disposing) return; // fenêtre suivie en cours de destruction (fenêtre d'onglet fermée)
        if (Paused || !_host.Visible || _host.WindowState != FormWindowState.Normal || !_host.IsHandleCreated)
        {
            if (Visible) Hide();
            return;
        }
        var b = _host.Bounds;
        var want = new Rectangle(b.X - Spread, b.Y - Spread, b.Width + Spread * 2, b.Height + Spread * 2);
        if (Bounds != want) Bounds = want;
        if (!Visible) Show();
        if (_drawn != b.Size)
        {
            _drawn = b.Size;
            using var bmp = Render(b.Size);
            Theme.PresentLayered(Handle, bmp, want.Location);
        }
        // même rang que le hub (toujours au premier plan ou non), puis juste derrière lui
        if (_onTop != _host.TopMost)
        {
            _onTop = _host.TopMost;
            SetWindowPos(Handle, _onTop ? new IntPtr(-1) : new IntPtr(-2), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        SetWindowPos(Handle, _host.Handle, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    Bitmap Render(Size host)
    {
        var bmp = new Bitmap(host.Width + Spread * 2, host.Height + Spread * 2, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var body = new RectangleF(Spread, Spread, host.Width, host.Height);
        Theme.WindowShadow(g, body, Radius, Spread - 2);
        using var path = Theme.Rounded(body, Radius);
        using var fill = new SolidBrush(Theme.Bg);
        g.FillPath(fill, path);
        using var edge = Theme.Rounded(new RectangleF(body.X + .5f, body.Y + .5f, body.Width - 1, body.Height - 1), Radius - .5f);
        using var pen = new Pen(Theme.Outline, 1f);
        g.DrawPath(pen, edge);
        return bmp;
    }
}