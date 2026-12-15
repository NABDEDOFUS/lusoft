namespace DofusTurnFocus.Hub;

/// <summary>Onglet du hub ouvert dans sa propre fenêtre (depuis la barre flottante), avec le même habillage que le hub :
/// sans bordure Windows, coins arrondis, barre du haut (icône, titre, boutons de l'onglet, réduire / agrandir / fermer).
/// Le panneau est prêté à cette fenêtre, puis rendu à sa page du hub à la fermeture.</summary>
sealed class TabWindow : Form
{
    static readonly int Grip = Theme.Px(8);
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
        Theme.RoundWindow(this, RoundFrame.Radius);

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

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MinMax { public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
}
