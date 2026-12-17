using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DofusTurnFocus.Hub;

/// Petite barre verticale toujours au premier plan, avec les pictogrammes des onglets du hub.
/// Un clic ouvre le hub sur l'onglet choisi. Elle ne prend jamais le focus (le jeu garde la main)
/// et se déplace en tirant la poignée du haut.
/// Fenêtre à transparence par pixel : coins arrondis lissés et ombre douce, aussi sous Windows 10.
public sealed class FloatBar : Form
{
    static readonly int Grip = Theme.Px(16), Cell = Theme.Px(40), Gap = Theme.Px(4), Pad = Theme.Px(4), Shadow = Theme.Px(12), Radius = Theme.Px(16);
    const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000;
    const int WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    readonly IReadOnlyList<SideBar.Item> _items;
    readonly ThemeTip _tip = new();
    readonly bool _topMost;
    readonly Size _body;
    int _hover = -1, _selected = -1;

    /// Clic sur un pictogramme (index de l'onglet).
    public event Action<int>? Picked;
    /// Fin d'un déplacement (position à mémoriser).
    public event Action<Point>? Moved;

    /// topMost = false : réglage « toujours au premier plan » décoché (ou aperçu hors écran).
    public FloatBar(IReadOnlyList<SideBar.Item> items, bool topMost = true)
    {
        _items = items;
        _topMost = topMost;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = topMost;
        Text = "LuSoft";
        _body = new Size(Cell + Pad * 2, Grip + items.Count * (Cell + Gap) - Gap + Pad * 2);
        Size = new Size(_body.Width + Shadow * 2, _body.Height + Shadow * 2);
        Theme.Changed += Present;
        SetStyle(ControlStyles.StandardDoubleClick, false);
    }

    protected override void Dispose(bool disposing)
    {
        Theme.Changed -= Present;
        base.Dispose(disposing);
    }

    /// Partie visible de la barre (sans la marge de l'ombre), en coordonnées écran.
    public Rectangle BodyBounds => new(Left + Shadow, Top + Shadow, _body.Width, _body.Height);

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED; // pas d'icône dans Alt+Tab, ne vole pas le focus
            if (_topMost) cp.ExStyle |= WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        base.WndProc(ref m);
        if (m.Msg == 0x0232 /* WM_EXITSIZEMOVE */) Moved?.Invoke(Location); // fin du déplacement natif : position mémorisée
    }

    /// Aimantation aux bords de la zone de travail : le corps de la barre (sans son ombre) se colle à moins de Snap px d'un bord.
    static readonly int Snap = Theme.Px(12);

    // Windows propose la nouvelle place à partir de la place actuelle (déjà aimantée) : on suit donc nous-mêmes la place « libre »
    // (celle de la souris), sinon la barre resterait collée tant que la souris avance par petits pas.
    Rectangle _start;
    Point _startMouse;
    bool _moving;

    protected override void DefWndProc(ref Message m)
    {
        if (m.Msg == 0x0231 /* WM_ENTERSIZEMOVE */) { _moving = true; _start = Bounds; _startMouse = Cursor.Position; }
        else if (m.Msg == 0x0232 /* WM_EXITSIZEMOVE */) _moving = false;
        else if (m.Msg == 0x0216 /* WM_MOVING */ && _moving)
        {
            var r = System.Runtime.InteropServices.Marshal.PtrToStructure<RECT>(m.LParam);
            var mouse = Cursor.Position; // place « libre » = départ + déplacement de la souris, indépendante de la place aimantée
            var _free = new Rectangle(_start.X + mouse.X - _startMouse.X, _start.Y + mouse.Y - _startMouse.Y, _start.Width, _start.Height);
            var wa = Screen.FromPoint(mouse).WorkingArea; // écran où se trouve la souris : la barre ne sort jamais de sa zone de travail
            int bl = _free.X + Shadow, bt = _free.Y + Shadow, br = bl + _body.Width, bb = bt + _body.Height;
            int dx = Math.Abs(bl - wa.Left) <= Snap ? wa.Left - bl : Math.Abs(br - wa.Right) <= Snap ? wa.Right - br : 0;
            int dy = Math.Abs(bt - wa.Top) <= Snap ? wa.Top - bt : Math.Abs(bb - wa.Bottom) <= Snap ? wa.Bottom - bb : 0;
            int nx = Math.Clamp(bl + dx, wa.Left, Math.Max(wa.Left, wa.Right - _body.Width)) - Shadow;
            int ny = Math.Clamp(bt + dy, wa.Top, Math.Max(wa.Top, wa.Bottom - _body.Height)) - Shadow;
            var o = new Rectangle(nx, ny, _free.Width, _free.Height);
            r.L = o.Left; r.T = o.Top; r.R = o.Right; r.B = o.Bottom;
            System.Runtime.InteropServices.Marshal.StructureToPtr(r, m.LParam, false);
            m.Result = (IntPtr)1;
            return;
        }
        base.DefWndProc(ref m);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int L, T, R, B; }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Present(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Present(); }

    /// Onglet affiché par le hub (surligné), ou -1 quand le hub est caché.
    public int Selected { get => _selected; set { if (_selected != value) { _selected = value; Present(); } } }

    /// Onglets ouverts dans leur propre fenêtre : surlignés aussi.
    HashSet<int> _open = new();
    public void SetOpen(IEnumerable<int> open)
    {
        var s = open.ToHashSet();
        if (s.SetEquals(_open)) return;
        _open = s;
        Present();
    }

    Rectangle CellRect(int i) => new(Shadow + Pad, Shadow + Pad + Grip + i * (Cell + Gap), Cell, Cell);
    Rectangle GripRect => new(Shadow, Shadow, _body.Width, Pad + Grip - 2);
    /// Toute la barre se saisit pour la déplacer, sauf les icônes (la poignée du haut reste la plus évidente).
    bool Draggable(Point p) => new Rectangle(Shadow, Shadow, _body.Width, _body.Height).Contains(p) && HitTest(p) < 0;
    int HitTest(Point p) { for (int i = 0; i < _items.Count; i++) if (CellRect(i).Contains(p)) return i; return -1; }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        // choix dès l'appui (et chaque clic compte, même rapprochés : pas de double-clic qui en avale un)
        if (e.Button == MouseButtons.Left && HitTest(e.Location) is int h and >= 0) { Picked?.Invoke(h); return; }
        if (e.Button == MouseButtons.Left && Draggable(e.Location))
        {
            // déplacement natif par la poignée (sans activer la fenêtre)
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            Moved?.Invoke(Location);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = HitTest(e.Location);
        Cursor = Draggable(e.Location) ? Cursors.SizeAll : h >= 0 ? Cursors.Hand : Cursors.Default;
        if (h == _hover) return;
        _hover = h;
        if (h >= 0)
        {
            // bulle du côté où il y a de la place (barre collée à droite → bulle à gauche)
            var screen = Screen.FromControl(this).WorkingArea;
            int tw = TextRenderer.MeasureText(_items[h].Label, Theme.BodyFont(9f)).Width + Theme.Px(16); // police partagée (SystemFonts en recréait une à chaque survol)
            int tx = Left + Width / 2 > screen.Left + screen.Width / 2 ? Shadow - tw - Theme.Px(4) : Width - Shadow + Theme.Px(4);
            _tip.Show(_items[h].Label, this, tx, CellRect(h).Top + Cell / 2 - Theme.Px(10), 1500);
        }
        else _tip.Hide(this);
        Present();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; _tip.Hide(this); Present(); }



    void Present()
    {
        if (!IsHandleCreated || IsDisposed) return;
        using var bmp = Render();
        Theme.PresentLayered(Handle, bmp, Location);
    }

    /// Dessine la barre dans une image ARGB (utilisé aussi pour les aperçus).
    public Bitmap Render()
    {
        var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var body = new RectangleF(Shadow, Shadow, _body.Width, _body.Height);
        Theme.WindowShadow(g, body, Radius, Shadow - 2);
        using (var path = Theme.Rounded(body, Radius))
        {
            using var b = new SolidBrush(Theme.Bg);
            g.FillPath(b, path);
        }
        // contour fin couleur d'accent (comme la maquette)
        using (var path = Theme.Rounded(new RectangleF(body.X + .5f, body.Y + .5f, body.Width - 1, body.Height - 1), Radius - .5f))
        using (var pen = new Pen(Theme.Outline, 1f))
            g.DrawPath(pen, path);

        // poignée : deux rangées de points
        using (var dot = new SolidBrush(Theme.GoldDark))
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < 3; c++)
                    g.FillEllipse(dot, Shadow + _body.Width / 2f - Theme.Pf(7) + c * Theme.Pf(6), Shadow + Pad + Theme.Pf(3) + r * Theme.Pf(5), Theme.Pf(3), Theme.Pf(3));

        for (int i = 0; i < _items.Count; i++)
        {
            var r = CellRect(i);
            bool active = i == _selected || _open.Contains(i), hover = i == _hover;
            if (active || hover)
            {
                if (active) // halo doux sous la case active
                    for (int k = 4; k >= 1; k--)
                    {
                        using var gp = Theme.Rounded(new RectangleF(r.X + 2 - k, r.Y + 3 - k + 2, r.Width - 4 + 2 * k, r.Height - 4 + 2 * k), Theme.Pf(12) + k);
                        using var gb = new SolidBrush(Color.FromArgb(Theme.Light ? 14 : 16, Theme.Gold));
                        g.FillPath(gb, gp);
                    }
                using var path = Theme.Rounded(new RectangleF(r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4), Theme.Pf(12));
                using var b = new SolidBrush(active ? Theme.Gold : Theme.CardHover);
                g.FillPath(b, path);
            }
            int icon = Theme.Px(22);
            Color c = active ? Theme.OnAccent : hover ? Theme.Text : Theme.SubText;
            Pictos.Draw(g, _items[i].Icon, new RectangleF(r.X + (r.Width - icon) / 2f, r.Y + (r.Height - icon) / 2f, icon, icon), c);
        }
        return bmp;
    }
}
