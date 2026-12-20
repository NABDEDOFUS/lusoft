namespace DofusTurnFocus.Hub;

/// <summary>Onglet du hub ouvert dans sa propre fenêtre (depuis la barre flottante), avec le même habillage que le hub :
/// sans bordure Windows, coins arrondis, barre du haut (icône, titre, boutons de l'onglet, réduire / agrandir / fermer).
/// Le panneau est prêté à cette fenêtre, puis rendu à sa page du hub à la fermeture.</summary>
sealed class TabWindow : Form
{
    static readonly int Grip = Theme.Px(8);
    RoundFrame? _frame; // cadre arrondi de Windows 10, comme le hub
    readonly Control _content;
    readonly Control _home;
    readonly NavBar _nav = new();

    public TabWindow(Picto icon, string title, Control content)
    {
        _content = content;
        _home = content.Parent ?? throw new InvalidOperationException("panneau sans page");
        Text = "LuSoft · " + title;
        Icon = AppIcon.Get();
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.BodyFont(9);
        Size = Theme.Sz(440, 640);
        MinimumSize = Theme.Sz(380, 420);
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false; // seul le hub garde son icône
        TopMost = true; // comme le hub avec la barre flottante : visible au-dessus du jeu
        Padding = new Padding(Grip);
        // même contour que le hub : Windows 11 arrondit lui-même ; Windows 10 : cadre lissé derrière
        Theme.RoundWindow(this, Theme.Win11 ? RoundFrame.Radius : RoundFrame.Radius + 5);
        if (!Theme.Win11) _frame = new RoundFrame(this);

        _nav.SetTitle(icon, title);
        _nav.UpdateButton.Visible = false; // pas de mise à jour ni d'épingle ici : la barre flottante est dans le hub
        _nav.PinButton.Visible = false;
        _nav.Tools = (content as WebTabPanel)?.Toolbar;
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        _home.Controls.Remove(content);
        content.Dock = DockStyle.Fill;
        host.Controls.Add(content);
        Controls.Add(host);
        Controls.Add(_nav);
        FormClosing += (_, _) =>
        {
            _nav.Tools = null;
            host.Controls.Remove(_content);
            _home.Controls.Add(_content);
            _content.Dock = DockStyle.Fill;
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x00020000 /* WS_MINIMIZEBOX */ | 0x00010000 /* WS_MAXIMIZEBOX */ | 0x00080000 /* WS_SYSMENU */;
            if (Theme.Win11) cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitleBar(Handle); }

    /// Réduite, une fenêtre sans icône dans la barre des tâches resterait en petite barre en bas de l'écran :
    /// elle est cachée à la place ; un clic sur son onglet dans la barre flottante la fait revenir.
    protected override void OnResize(EventArgs e)
    {
        if (WindowState == FormWindowState.Minimized) { Hide(); WindowState = FormWindowState.Normal; return; }
        base.OnResize(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84, WM_GETMINMAXINFO = 0x24;
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            base.WndProc(ref m);
            if ((int)m.Result == 1 /* HTCLIENT */)
            {
                var p = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                int c = Theme.Px(24);
                bool l = p.X < Grip, r = p.X >= ClientSize.Width - Grip, t = p.Y < Grip, b = p.Y >= ClientSize.Height - Grip;
                bool nl = p.X < c, nr = p.X >= ClientSize.Width - c, nt = p.Y < c, nb = p.Y >= ClientSize.Height - c;
                if ((l || r) && (nt || nb)) { t = nt; b = nb; }
                if ((t || b) && (nl || nr)) { l = nl; r = nr; }
                int ht = (l, t, r, b) switch
                {
                    (true, true, _, _) => 13, (_, true, true, _) => 14, (true, _, _, true) => 16, (_, _, true, true) => 17,
                    (true, _, _, _) => 10, (_, _, true, _) => 11, (_, true, _, _) => 12, (_, _, _, true) => 15, _ => 1
                };
                if (ht != 1) m.Result = (IntPtr)ht;
            }
            return;
        }
        if (m.Msg == WM_GETMINMAXINFO)
        {
            // agrandie : zone de travail de son écran (la barre des tâches reste visible)
            base.WndProc(ref m);
            var mmi = System.Runtime.InteropServices.Marshal.PtrToStructure<MinMax>(m.LParam);
            var scr = Screen.FromHandle(Handle);
            var wa = scr.WorkingArea; var sb = scr.Bounds;
            mmi.MaxPosition = new Point(wa.Left - sb.Left, wa.Top - sb.Top);
            mmi.MaxSize = new Point(wa.Width, wa.Height);
            mmi.MinTrackSize = new Point(MinimumSize.Width, MinimumSize.Height);
            System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, m.LParam, false);
            return;
        }
        base.WndProc(ref m);
    }

    Size? _normal; // taille d'avant l'agrandissement

    /// Agrandit la fenêtre à la taille du stuff (true), ou la rend à sa taille d'avant (false). Animé.
    public void SetBig(bool on, Size big)
    {
        if (on && _normal == null)
        {
            _normal = Size;
            // jamais plus grand que l'écran : sinon les bords sortent de l'écran et la fenêtre ne se redimensionne plus
            var wa = Screen.FromControl(this).WorkingArea;
            // `big` = taille de la page (comme dans le hub) : on ajoute la barre du haut et les bords de la fenêtre
            var to = new Size(Math.Min(big.Width + Padding.Horizontal, wa.Width), Math.Min(big.Height + Padding.Vertical + _nav.Height, wa.Height));
            var loc = new Point(Math.Max(wa.Left, Math.Min(Location.X, wa.Right - to.Width)), Math.Max(wa.Top, Math.Min(Location.Y, wa.Bottom - to.Height)));
            Animate(to, loc);
        }
        else if (!on && _normal is { } n) { _normal = null; Animate(n, Location); }
    }

    /// Change la taille tout de suite (sans animation).
    void Animate(Size to, Point toLoc)
    {
        Size = to; Location = toLoc;
        _content.Visible = true; // dans sa fenêtre, le contenu doit toujours être visible
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MinMax { public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
}
