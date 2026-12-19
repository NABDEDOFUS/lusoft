using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DofusTurnFocus.Hub;

/// Remplace la barre de défilement Windows d'un contrôle (panneau qui défile, zone de texte) par une barre fine
/// et arrondie aux couleurs du thème, sans flèches. La barre Windows reste active mais sort du cadre visible :
/// le contrôle est élargi de sa largeur dans ce conteneur qui le rogne.
public sealed class ScrollHost : Panel
{
    static readonly int BarW = Theme.Px(12);
    readonly Control _inner;
    readonly ThinBar _bar;
    readonly Hook _hook;
    bool _arranging, _queued;
    int _pad; // marge ajoutée à droite du contrôle quand sa barre Windows est masquée
    (int, int, int, int)? _last;

    public ScrollHost(Control inner)
    {
        _inner = inner;
        Dock = inner.Dock == DockStyle.None ? DockStyle.None : DockStyle.Fill;
        Margin = inner.Margin;
        BackColor = inner.BackColor;
        inner.Dock = DockStyle.None;
        inner.Margin = Padding.Empty;
        _bar = new ThinBar(this) { Visible = false };
        _hook = new Hook(this);
        Controls.Add(_bar);
        Controls.Add(inner);
        Resize += (_, _) => Arrange();
        inner.HandleCreated += (_, _) => { _hook.AssignHandle(inner.Handle); Arrange(); };
        inner.HandleDestroyed += (_, _) => _hook.ReleaseHandle();
        inner.Layout += (_, _) => Later();
        inner.TextChanged += (_, _) => Later();
        inner.ControlAdded += (_, _) => Later();
        inner.ControlRemoved += (_, _) => Later();
    }

    void Later()
    {
        if (_queued || !IsHandleCreated || IsDisposed) return;
        _queued = true; // un seul recalcul en attente à la fois
        BeginInvoke(() => { _queued = false; Arrange(); });
    }

    // ---------- état de la barre Windows ----------

    [StructLayout(LayoutKind.Sequential)]
    struct SCROLLINFO { public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos; }
    [DllImport("user32.dll")] static extern bool GetScrollInfo(IntPtr h, int bar, ref SCROLLINFO si);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    const int WS_VSCROLL = 0x200000, WM_VSCROLL = 0x115;

    bool NativeShown => _inner.IsHandleCreated && (GetWindowLong(_inner.Handle, -16) & WS_VSCROLL) != 0;

    /// (début, taille de page, total, position) de la barre Windows ; null si rien à faire défiler.
    internal (int min, int page, int max, int pos)? Info()
    {
        if (_inner is TextBoxBase tb) // zone de texte (journal) sans barre Windows : on compte en lignes
        {
            if (!tb.IsHandleCreated) return null;
            int lines = (int)SendMessage(tb.Handle, 0xBA, IntPtr.Zero, IntPtr.Zero); // EM_GETLINECOUNT
            int seen = Math.Max(1, tb.ClientSize.Height / Math.Max(1, tb.Font.Height));
            if (lines <= seen) return null;
            int first = (int)SendMessage(tb.Handle, 0xCE, IntPtr.Zero, IntPtr.Zero); // EM_GETFIRSTVISIBLELINE
            return (0, seen, lines - 1, first);
        }
        if (!NativeShown) return null;
        var si = new SCROLLINFO { cbSize = Marshal.SizeOf<SCROLLINFO>(), fMask = 0x17 }; // SIF_ALL
        if (!GetScrollInfo(_inner.Handle, 1, ref si)) return null;
        int span = si.nMax - si.nMin + 1;
        if (si.nPage <= 0 || span <= si.nPage) return null;
        return (si.nMin, si.nPage, si.nMax, si.nPos);
    }

    internal void ScrollTo(int pos)
    {
        if (Info() is not { } i) return;
        pos = Math.Clamp(pos, i.min, i.max - i.page + 1);
        if (_inner is TextBoxBase) SendMessage(_inner.Handle, 0xB6, IntPtr.Zero, (IntPtr)(pos - i.pos)); // EM_LINESCROLL
        else if (_inner is ScrollableControl sc && sc.AutoScroll) sc.AutoScrollPosition = new Point(-sc.AutoScrollPosition.X, pos);
        else SendMessage(_inner.Handle, WM_VSCROLL, (IntPtr)((pos << 16) | 4), IntPtr.Zero); // SB_THUMBPOSITION
        Arrange();
    }

    internal void Page(int dir) { if (Info() is { } i) ScrollTo(i.pos + dir * i.page); }

    // ---------- disposition ----------

    void Arrange()
    {
        if (_arranging || IsDisposed) return;
        _arranging = true;
        try
        {
            // Largeur fixe : la barre Windows (si elle s'affiche) tombe toujours hors du cadre visible.
            // Quand elle ne s'affiche pas, une marge intérieure de même largeur garde la même place utile :
            // le contenu ne change jamais de largeur, donc la barre ne peut pas apparaître / disparaître en boucle.
            int sbw = SystemInformation.VerticalScrollBarWidth;
            var want = new Rectangle(0, 0, Math.Max(0, Width - BarW + (_inner is TextBoxBase ? 0 : sbw)), Height);
            if (_inner.Bounds != want) _inner.Bounds = want;
            if (_inner is not TextBoxBase)
            {
                int pad = NativeShown ? 0 : sbw;
                if (pad != _pad)
                {
                    var p = _inner.Padding;
                    _inner.Padding = new Padding(p.Left, p.Top, Math.Max(0, p.Right - _pad + pad), p.Bottom);
                    _pad = pad;
                }
            }
            var info = Info();
            bool scroll = info != null;
            _bar.Bounds = new Rectangle(Width - BarW, 0, BarW, Height);
            if (_bar.Visible != scroll) _bar.Visible = scroll;
            if (scroll && Controls.GetChildIndex(_bar) != 0) _bar.BringToFront();
            if (info != _last) { _last = info; _bar.Invalidate(); }
        }
        finally { _arranging = false; }
    }
    /// Suit les messages du contrôle (molette, défilement, clavier) pour garder la barre à jour.
    sealed class Hook : NativeWindow
    {
        readonly ScrollHost _host;
        public Hook(ScrollHost host) => _host = host;
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg is 0x115 or 0x20A or 0x100 or 0x0005 or 0x0201 or 0x0202) _host.Later();
        }
    }
}

/// Barre fine dessinée : poignée arrondie qu'on peut glisser, clic sur le rail = page précédente / suivante.
sealed class ThinBar : Control
{
    readonly ScrollHost _host;
    bool _hover, _drag;
    int _dragY, _dragPos;

    public ThinBar(ScrollHost host)
    {
        _host = host;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        Cursor = Cursors.Default;
        Theme.Changed += OnTheme;
    }

    void OnTheme() { BackColor = Parent?.BackColor ?? Theme.Bg; Invalidate(); }
    protected override void Dispose(bool disposing) { Theme.Changed -= OnTheme; base.Dispose(disposing); }
    protected override void OnParentBackColorChanged(EventArgs e) { BackColor = Parent!.BackColor; base.OnParentBackColorChanged(e); }
    protected override void OnParentChanged(EventArgs e) { if (Parent != null) BackColor = Parent.BackColor; base.OnParentChanged(e); }

    RectangleF Thumb((int min, int page, int max, int pos) i)
    {
        float track = Height - 4, total = i.max - i.min + 1;
        float h = Math.Max(Theme.Px(28), track * i.page / total);
        float y = 2 + (track - h) * (i.pos - i.min) / Math.Max(1, total - i.page);
        return new RectangleF(2, y, Width - 4f, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_host.Info() is not { } i) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = Thumb(i);
        if (!_hover && !_drag) r = new RectangleF(r.X + 1, r.Y, r.Width - 2, r.Height); // 6 px au repos, 8 px au survol
        using var path = Theme.Rounded(r, r.Width / 2);
        using var b = new SolidBrush(_drag ? Theme.GoldDark : _hover ? Theme.BorderLight : Theme.Light ? Theme.BorderLight : Theme.Border);
        g.FillPath(b, path);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _host.Info() is not { } i) return;
        var t = Thumb(i);
        if (e.Y < t.Top) _host.Page(-1);
        else if (e.Y > t.Bottom) _host.Page(1);
        else { _drag = true; _dragY = e.Y; _dragPos = i.pos; Capture = true; }
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_drag || _host.Info() is not { } i) return;
        var t = Thumb(i);
        float free = Height - 4 - t.Height, total = i.max - i.min + 1 - i.page;
        if (free <= 0) return;
        _host.ScrollTo(_dragPos + (int)Math.Round((e.Y - _dragY) * total / free));
    }

    protected override void OnMouseUp(MouseEventArgs e) { _drag = false; Capture = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_host.Info() is { } i) _host.ScrollTo(i.pos - Math.Sign(e.Delta) * Math.Max(1, i.page / 6));
        base.OnMouseWheel(e);
    }
}
