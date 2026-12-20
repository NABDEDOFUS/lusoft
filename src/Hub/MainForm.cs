namespace DofusTurnFocus.Hub;

public sealed class MainForm : Form
{
    static string Version => Updater.Short;

    readonly HubConfig _cfg = HubConfig.Load();
    readonly FileLog _log = new("hub.log");
    readonly HubCore _core;
    readonly InputHooks _hooks;
    readonly RadialMenu _radial = new();

    readonly NavBar _nav = new();
    readonly SideBar _side = new();
    GuidesPanel _guides = null!;
    BossPanel _boss = null!;
    ScrapPanel _scrap = null!;
    MetamobAvisPanel _metamobAvis = null!;
    RoutePanel _route = null!;
    ToolsPanel _tools = null!;
    ToolsPanel _stuff = null!;
    Size? _sizeBeforeBig; // taille normale, retrouvée en quittant le stuff

    /// Onglet Stuff ouvert : fenêtre plus grande (restée dans l'écran) ; reprise de la taille normale en le quittant.
    void SetToolsBig(bool on) => SetBig(on, _tools);

    /// Agrandit la fenêtre à la taille du stuff ; `page` est la page affichée (sa taille sert de référence).
    bool _redock;       // collé à la barre flottante : on le recolle après le changement de taille

    void SetBig(bool on, Control page, Size? bigSize = null) => SetBigCore(on, page, bigSize);

    void SetBigCore(bool on, Control page, Size? bigSize)
    {
        bool docked = _float != null && _float.Visible && Visible && WindowState == FormWindowState.Normal && _dockedAt == Location; // collé à la barre : on le recolle après le changement de taille
        _redock = docked; // lu par AnimateTo
        if (on)
        {
            _sizeBeforeBig ??= Size; // déjà agrandi (Stuff ↔ Metamob) : on passe direct à la nouvelle taille
            var wa = Screen.FromControl(this).WorkingArea;
            // taille qui montre tout le stuff sans défiler (840 × 805 pour la page), plus ce qui l'entoure
            var b = bigSize ?? new Size(Theme.Px(840), Theme.Px(805));
            var big = new Size(b.Width + Width - page.Width, b.Height + Height - page.Height);
            var to = new Size(Math.Min(big.Width, wa.Width), Math.Min(big.Height, wa.Height));
            AnimateTo(to, new Point(Math.Max(wa.Left, Math.Min(Location.X, wa.Right - to.Width)), Math.Max(wa.Top, Math.Min(Location.Y, wa.Bottom - to.Height))));
        }
        else if (!on && _sizeBeforeBig is { } normal)
        {
            _sizeBeforeBig = null;
            AnimateTo(normal, Location);
        }
        _redock = false;
    }

    /// Change la taille tout de suite vers `to` (sans animation), puis recolle à la barre si besoin.
    void AnimateTo(Size to, Point toLoc)
    {
        Size = to; Location = toLoc;
        if (_redock) Location = (_dockedAt = DockedPlace(Size).to).Value;
        _redock = false;
    }
    MetamobPanel _metamob = null!;
    readonly List<Panel> _pages = new();
    readonly Dictionary<int, TabWindow> _tabWins = new(); // onglets ouverts dans leur propre fenêtre (barre flottante), par index d'onglet
    readonly List<FoldHeader> _folds = new();
    readonly FlowLayoutPanel _accountList = NewStack();
    readonly FlowLayoutPanel _agentList = NewStack();
    readonly GoldCheck _chkAuto = new("Focus auto en début de tour");
    readonly GoldCheck _chkClip = new("Copier-coller partagé");
    readonly GoldCheck _chkSound = new("Son sur la fenêtre active seulement");
    readonly TextBox _logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.None, Dock = DockStyle.Fill, // barre fine de ScrollHost
        BorderStyle = BorderStyle.None, BackColor = Theme.Input, ForeColor = Theme.SubText, Font = new Font("Consolas", Theme.Pf(8.5f))
    };
    readonly HostPicker _hostBox = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly TextBox _appBox = InputBox("Desktop");
    readonly Dictionary<string, WoodButton> _bindButtons = new();
    readonly System.Windows.Forms.Timer _refresh = new() { Interval = 1000 };
    readonly List<string> _pendingLog = new();
    readonly ThemeTip _pinTip = new();
    FloatBar? _float;
    bool _watchDisplays;
    readonly RoundFrame? _frame;
    string? _accountSig, _agentSig; // null = jamais affiché (une liste vide doit quand même afficher son aide)

    public MainForm()
    {
        Text = "LuSoft";
        Icon = AppIcon.Get();
        Size = Theme.Sz(400, 640); // taille d'ouverture : colonne étroite à côté du jeu (la largeur minimale)
        MinimumSize = Theme.Sz(400, 480);
        StartPosition = FormStartPosition.CenterScreen;
        // fenêtre sans barre de titre Windows : coins arrondis, la barre du haut de l'app sert de barre de titre
        FormBorderStyle = FormBorderStyle.None;
        Padding = new Padding(Grip);
        // Windows 11 arrondit lui-même ; Windows 10 : cadre lissé derrière, hub découpé un peu plus à l'intérieur
        _applyRound = Theme.RoundWindow(this, Theme.Win11 ? RoundFrame.Radius : RoundFrame.Radius + 5, () => _resizing != Edge.None);
        _resizeTimer.Tick += (_, _) => ApplyResize();
        if (!Theme.Win11) _frame = new RoundFrame(this);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.BodyFont(9);

        _core = new HubCore(_cfg, _log, this);
        WebTabPanel.Copied += _core.PushClip; // copie depuis le guide : toujours renvoyée au PC distant
        _hooks = new InputHooks(() => _cfg.Binds);
        _hooks.Down += OnBindDown;
        // raccourcis Guides : captés seulement quand l'onglet Guides est ouvert (index 3), sinon les touches vont au jeu
        _hooks.Enabled = name => !name.StartsWith("guide", StringComparison.Ordinal) || _side.Selected == 3 || (_tabWins.TryGetValue(3, out var gw) && gw.Visible);
        _hooks.Up += OnBindUp;
        _log.Line += line =>
        {
            if (IsHandleCreated) BeginInvoke(() => AppendLog(line));
            else lock (_pendingLog) _pendingLog.Add(line);
        };
        Load += (_, _) => { lock (_pendingLog) { foreach (var l in _pendingLog) AppendLog(l); _pendingLog.Clear(); } };

        BuildUi(); // redimensionnement : bords et coins de la fenêtre (EdgeAt), sans poignée dessinée par-dessus le contenu

        _refresh.Tick += (_, _) => RefreshView();
        _refresh.Start();
        RefreshView();

        _log.Write($"Hub v{Version} démarré ({UpdateStatusText()}). " + (_hooks.Installed ? "Raccourcis actifs." : "ÉCHEC des hooks clavier/souris."));
        _log.Write($"Journal : {_log.PathOnDisk}");
    }

    // ---------- Fenêtre sans bordure : redimensionnement par les bords, agrandissement dans la zone de travail ----------

    static readonly int Grip = Theme.Px(8);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x00020000 /* WS_MINIMIZEBOX : réduire depuis la barre des tâches */ | 0x00010000 /* WS_MAXIMIZEBOX */ | 0x00080000 /* WS_SYSMENU */;
            if (Theme.Win11) cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW (Windows 10 : l'ombre vient du cadre lissé)
            return cp;
        }
    }

    // Redimensionnement fait par l'app (bords, coins, poignée) : fluide, sans bordure Windows ni curseur qui saute.
    [Flags] enum Edge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }
    Edge _resizing;
    Action? _applyRound;
    Rectangle? _resizePending;
    readonly System.Windows.Forms.Timer _resizeTimer = new() { Interval = 16 }; // ~60 pas par seconde
    Rectangle _resizeStart;
    Point _resizeMouse;

    Edge EdgeAt(Point p)
    {
        if (WindowState != FormWindowState.Normal) return Edge.None;
        bool l = p.X < Grip, r = p.X >= ClientSize.Width - Grip, t = p.Y < Grip, b = p.Y >= ClientSize.Height - Grip;
        // coins arrondis : la prise d'angle s'étend le long des deux bords
        int corner = Theme.Px(24);
        bool nl = p.X < corner, nr = p.X >= ClientSize.Width - corner, nt = p.Y < corner, nb = p.Y >= ClientSize.Height - corner;
        if ((l || r) && (nt || nb)) { t = nt; b = nb; }
        if ((t || b) && (nl || nr)) { l = nl; r = nr; }
        return (l ? Edge.Left : 0) | (t ? Edge.Top : 0) | (r ? Edge.Right : 0) | (b ? Edge.Bottom : 0);
    }

    static Cursor CursorFor(Edge e) => e switch
    {
        Edge.Left | Edge.Top or Edge.Right | Edge.Bottom => Cursors.SizeNWSE,
        Edge.Right | Edge.Top or Edge.Left | Edge.Bottom => Cursors.SizeNESW,
        Edge.Left or Edge.Right => Cursors.SizeWE,
        Edge.Top or Edge.Bottom => Cursors.SizeNS,
        _ => Cursors.Default,
    };

    void BeginResize(Edge e)
    {
        if (e == Edge.None || WindowState != FormWindowState.Normal) return;
        _resizing = e;
        _resizeStart = Bounds;
        _resizeMouse = Cursor.Position;
        if (_frame != null) _frame.Paused = true; // cadre arrondi redessiné une seule fois, à la fin
        if (!Theme.Win11) { var old = Region; Region = null; old?.Dispose(); } // sinon l'ancienne découpe couperait la fenêtre qui grandit
    }

    void ResizeTo()
    {
        if (_resizing == Edge.None) return;
        var d = new Point(Cursor.Position.X - _resizeMouse.X, Cursor.Position.Y - _resizeMouse.Y);
        var r = _resizeStart;
        int minW = MinimumSize.Width, minH = MinimumSize.Height;
        int left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;
        if (_resizing.HasFlag(Edge.Left)) left = Math.Min(r.Left + d.X, right - minW);
        if (_resizing.HasFlag(Edge.Right)) right = Math.Max(r.Right + d.X, left + minW);
        if (_resizing.HasFlag(Edge.Top)) top = Math.Min(r.Top + d.Y, bottom - minH);
        if (_resizing.HasFlag(Edge.Bottom)) bottom = Math.Max(r.Bottom + d.Y, top + minH);
        _resizePending = Rectangle.FromLTRB(left, top, right, bottom);
        if (!_resizeTimer.Enabled) { ApplyResize(); _resizeTimer.Start(); } // premier pas tout de suite, puis regroupés
    }

    void ApplyResize()
    {
        if (_resizePending is not Rectangle nb) { if (_resizing == Edge.None) _resizeTimer.Stop(); return; }
        _resizePending = null;
        if (nb != Bounds) Bounds = nb;
    }

    void EndResize()
    {
        if (_resizing == Edge.None) return;
        ApplyResize();
        _resizeTimer.Stop();
        _resizing = Edge.None;
        _applyRound?.Invoke();
        if (_frame != null) { _frame.Paused = false; _frame.Sync(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { var edge = EdgeAt(e.Location); if (edge != Edge.None) { Capture = true; BeginResize(edge); } }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_resizing != Edge.None) ResizeTo();
        else Cursor = CursorFor(EdgeAt(e.Location));
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (_resizing != Edge.None) { Capture = false; EndResize(); } }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) EndResize(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_resizing == Edge.None) Cursor = Cursors.Default; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MINMAXINFO { public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

    protected override void WndProc(ref Message m)
    {
        const int WM_GETMINMAXINFO = 0x24, WM_WINDOWPOSCHANGED = 0x47;
        if (m.Msg == WM_WINDOWPOSCHANGED) { base.WndProc(ref m); _frame?.Sync(); return; } // le cadre reste juste derrière
        if (m.Msg == WM_GETMINMAXINFO)
        {
            // agrandie : occupe la zone de travail de son écran (la barre des tâches reste visible)
            base.WndProc(ref m);
            var mmi = System.Runtime.InteropServices.Marshal.PtrToStructure<MINMAXINFO>(m.LParam);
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

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitleBar(Handle);
    }

    static FlowLayoutPanel NewStack()
    {
        var p = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            BackColor = Theme.Bg, Padding = Theme.Pad(0, 2, 0, 0)
        };
        // défilement vertical seulement (jamais de barre horizontale)
        p.HorizontalScroll.Maximum = 0;
        p.HorizontalScroll.Enabled = false;
        p.HorizontalScroll.Visible = false;
        p.AutoScroll = true;
        Theme.DarkScrollBars(p);
        p.Resize += (_, _) => FitChildren(p);
        return p;
    }

    static void FitChildren(FlowLayoutPanel p)
    {
        int w = p.ClientSize.Width - p.Padding.Horizontal - 2;
        foreach (Control c in p.Controls)
        {
            int cw = Math.Max(Theme.Px(160), w - c.Margin.Horizontal);
            if (c is Label { AutoSize: true } l) l.MaximumSize = new Size(cw, 0); // les textes d'aide passent à la ligne
            else c.Width = cw;
        }
    }

    /// Colonne unique pleine largeur, défilement vertical seulement si la fenêtre est trop basse.
    static TableLayoutPanel NewColumn(bool scroll = false)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Bg };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (scroll)
        {
            t.HorizontalScroll.Maximum = 0;
            t.HorizontalScroll.Enabled = false;
            t.HorizontalScroll.Visible = false;
            t.AutoScroll = true;
            Theme.DarkScrollBars(t);
            // largeur stable gérée par ScrollHost (barre fine aux couleurs du thème)
        }
        return t;
    }

    // ---------- Interface ----------

    void BuildUi()
    {
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = Theme.Pad(14, 12, 14, 12) };
        // Ordre d'ajout = ordre de docking inversé : la barre du haut (titre, versions, ⟳) prend toute
        // la largeur, la colonne de pictogrammes se place à gauche, dessous.
        Controls.Add(host);
        Controls.Add(_side);
        Controls.Add(_nav);

        _side.Add(Picto.Accounts, "Comptes");
        _side.Add(Picto.Gear, "Options");
        _side.Add(Picto.Monitor, "PC distants");
        _side.Add(Picto.Book, "Guides");
        _side.Add(Picto.Route, "Route");
        _side.Add(Picto.Target, "Metamob et Avis");
        _side.Add(Picto.Sword, "Stuff");
        _side.Add(Picto.Hammer, "Outils");
        _side.Add(Picto.Skull, "Boss");
        _nav.SetTitle(Picto.Accounts, "Comptes");
        UpdateVersionLines();
        _nav.UpdateButton.Click += async (_, _) => await CheckUpdatesNow();
        new ThemeTip().SetToolTip(_nav.UpdateButton, "Rechercher les mises à jour (hub et agent)");
        _cfg.FloatBar = true; // barre flottante tout le temps : l'épingle ne la coupe plus
        _nav.PinButton.Click += (_, _) => SetFloatBar(true);
        _nav.PinButton.Highlight = true;
        _side.Visible = !_cfg.FloatBar;
        TopMost = _cfg.FloatBar; // avec la barre flottante, le hub reste au-dessus du jeu (lire un guide en jouant)
        _pinTip.SetToolTip(_nav.PinButton, PinTipText());
        // au lancement avec la barre : le hub est placé contre elle avant d'être affiché (pas d'apparition au centre de l'écran)
        Load += (_, _) =>
        {
            if (!_cfg.FloatBar) return;
            ShowFloatBar();
            var (to, _) = DockedPlace(Size);
            _dockedAt = to;
            Location = to;
        };
        Shown += (_, _) => { if (_cfg.FloatBar) ShowFloatBar(); };
        _side.SelectedChanged += i =>
        {
            // à chaque clic sur un onglet : sections d'Options et liste des persos refermées
            foreach (var f in _folds) f.Open = false;
            if (_charOpen || _profOpen) { _charOpen = _profOpen = false; DisarmDelete(); ShowLists(); }
            for (int p = 0; p < _pages.Count; p++) _pages[p].Visible = p == i;
            _nav.SetTitle(_side.Items[i].Icon, _side.Items[i].Label);
            // Onglets Guides, Route et Boss : plein cadre (sans marges) et leurs boutons dans la barre du haut
            host.Padding = i >= 3 ? Padding.Empty : Theme.Pad(14, 12, 14, 12);
            _nav.Tools = i == 3 ? _guides.Toolbar : i == 5 ? _metamobAvis.Toolbar : i == 6 ? _stuff.Toolbar : i == 7 ? _tools.Toolbar : i == 8 ? _boss.Toolbar : null;
            if (i == 3) { _ = _guides.EnsureStartedAsync(); _guides.Activated(); } // page préparée à la première ouverture, liste rechargée ensuite
            if (i == 4) { _guides.FlushProfile(); _ = _route.EnsureStartedAsync(); _route.Activated(); } // progression des guides écrite avant de la lire
            if (i == 5) _metamobAvis.Activated(); // Metamob ou Avis de recherche, selon le sous-onglet
            if (i == 6) { _ = _stuff.EnsureStartedAsync(); _stuff.Activated(); }
            else if (i != 5 && !_tabWins.ContainsKey(6)) _stuff.Deactivated(); // la fenêtre reprend sa taille normale en quittant Stuff (sauf si Stuff a sa propre fenêtre)
            if (i == 7) { _ = _tools.EnsureStartedAsync(); _tools.Activated(); }
            else _tools.Deactivated();
            if (i == 8) { _ = _boss.EnsureStartedAsync(); _boss.Activated(); }
            // sortie de l'onglet : l'Avis reprend sa taille normale ; s'il est dans sa propre fenêtre, il garde sa taille
            if (i != 5 && i != 6 && !_tabWins.ContainsKey(5)) _metamobAvis.Deactivated();
            SyncFloatBar();
        };

        Panel NewPage()
        {
            var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = _pages.Count == 0 };
            _pages.Add(page);
            host.Controls.Add(page);
            return page;
        }

        // ===== Comptes =====
        var pAcc = NewPage();
        var accLayout = NewColumn();
        accLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        accLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        accLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        accLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        accLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        accLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        accLayout.Controls.Add(new SectionLabel("Profil"));
        accLayout.Controls.Add(BuildProfileCard());
        accLayout.Controls.Add(_profList);
        accLayout.Controls.Add(_charList);
        accLayout.Controls.Add(new SectionLabel("Ordre d'initiative"));
        accLayout.Controls.Add(new ScrollHost(_accountList)); // barre de défilement fine aux couleurs du thème
        pAcc.Controls.Add(accLayout);

        // ===== Options : sections dépliables (raccourcis, raccourcis des guides, thème) =====
        var pBinds = NewPage();
        var bindsLayout = NewColumn(scroll: true);
        // toutes les sections fermées à l'ouverture : un clic sur un titre la déplie
        void AddFold(string title, Control body)
        {
            var head = new FoldHeader(title) { Dock = DockStyle.Top, Margin = Theme.Pad(0, 0, 0, 6), Open = false };
            body.Visible = false;
            _folds.Add(head);
            head.Toggled += open => body.Visible = open;
            bindsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bindsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bindsLayout.Controls.Add(head);
            bindsLayout.Controls.Add(body);
        }
        // son : les autres clients Dofus (et les autres streams Moonlight) sont coupés dans le mélangeur de Windows
        bindsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _chkSound.Checked = _cfg.SoundFocus;
        _chkSound.Dock = DockStyle.Fill;
        _chkSound.Margin = Theme.Pad(0, 0, 0, 8);
        _chkSound.CheckedChanged += () => _core.SetSoundFocus(_chkSound.Checked);
        bindsLayout.Controls.Add(_chkSound);
        // PC distants : focus auto au début du tour et copier-coller partagé
        bindsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _chkAuto.Checked = _cfg.AutoFocus;
        _chkAuto.Dock = DockStyle.Fill;
        _chkAuto.Margin = Theme.Pad(0, 0, 0, 8);
        _chkAuto.CheckedChanged += () => SetAutoFocus(_chkAuto.Checked);
        bindsLayout.Controls.Add(_chkAuto);
        bindsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _chkClip.Checked = _cfg.ShareClipboard;
        _chkClip.Dock = DockStyle.Fill;
        _chkClip.Margin = Theme.Pad(0, 0, 0, 10);
        _chkClip.CheckedChanged += () =>
        {
            _cfg.ShareClipboard = _chkClip.Checked; _cfg.Save();
            _log.Write("Presse-papiers partagé avec les PC distants " + (_cfg.ShareClipboard ? "activé." : "coupé."));
        };
        bindsLayout.Controls.Add(_chkClip);
        foreach (var (title, items) in BindNames.Groups)
        {
            var card = new CardPanel { Dock = DockStyle.Top, Height = Theme.Px(40 + items.Length * 46), Padding = Theme.Pad(16, 14, 16, 14), Margin = Theme.Pad(0, 0, 0, 12) };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Theme.Card };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            foreach (var (key, label) in items)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.Px(46)));
                grid.Controls.Add(new Label
                {
                    Text = label, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.Text,
                    BackColor = Theme.Card, Font = Theme.BodyFont(10f)
                });
                var btn = new WoodButton { Text = _cfg.Binds[key].ToString(), Size = Theme.Sz(170, 34), Anchor = AnchorStyles.Right, Icon = Picto.Keyboard, Font = Theme.BodyFont(9.5f, FontStyle.Bold) };
                btn.Click += (_, _) => StartCapture(key, btn);
                _bindButtons[key] = btn;
                grid.Controls.Add(btn);
                var clear = new WoodButton { Icon = Picto.Cross, IconColor = Theme.Red, Size = Theme.Sz(34, 34), Anchor = AnchorStyles.Right, Margin = Theme.Pad(6, 3, 0, 3) };
                clear.Click += (_, _) => SetBind(key, new Bind());
                grid.Controls.Add(clear);
            }
            var gridButtons = items.Select(it => _bindButtons[it.Item1]).ToList();
            grid.Resize += (_, _) => { int bw = Math.Clamp(grid.Width * 2 / 5, Theme.Px(110), Theme.Px(170)); foreach (var b in gridButtons) b.Width = bw; };
            card.Controls.Add(grid);
            AddFold(title, card);
        }
        AddFold("Thème", BuildThemeCard());
        AddFold("Interface", BuildFloatCard());
        pBinds.Controls.Add(new ScrollHost(bindsLayout));
        // ===== PC distants =====
        var pRemote = NewPage();
        var remoteLayout = _remoteLayout = NewColumn();
        // cases « focus auto » et « copier-coller » dans Options : la page tient sans défiler à l'ouverture
        remoteLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        remoteLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        remoteLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        remoteLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0)); // PC distants : hauteur de leurs cartes (FitAgentList)
        remoteLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        remoteLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        remoteLayout.Resize += (_, _) => FitAgentList();

        // Connexion Moonlight : lance le stream (Vibeshine démarre l'agent sur l'autre PC).
        remoteLayout.Controls.Add(new SectionLabel("Connexion Moonlight"));
        FillHosts(_cfg.RemoteHost);
        _hostBox.Picked += t => _appBox.Text = t.App;
        remoteLayout.Controls.Add(BuildConnectCard(_hostBox, _appBox, () => { if (ConnectMoonlight()) AutoPair(); }, ForgetHost, LaunchDofus));
        remoteLayout.Controls.Add(new SectionLabel("PC distants"));
        remoteLayout.Controls.Add(new ScrollHost(_agentList));

        var logHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, BackColor = Theme.Bg, Margin = Theme.Pad(0, 6, 0, 0) };
        logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        logHeader.Controls.Add(new SectionLabel("Journal") { Anchor = AnchorStyles.Left });
        var openLog = new WoodButton { Text = "Ouvrir le fichier", Icon = Picto.Log, Size = Theme.Sz(160, 30), Font = Theme.DisplayFont(10) };
        openLog.Click += (_, _) => OpenLogFile();
        logHeader.Controls.Add(openLog);
        remoteLayout.Controls.Add(logHeader);

        var logCard = new CardPanel { Dock = DockStyle.Fill, BackColor = Theme.Input, Padding = Theme.Pad(10, 8, 6, 8) };
        Theme.DarkScrollBars(_logBox);
        logCard.Controls.Add(new ScrollHost(_logBox));
        remoteLayout.Controls.Add(logCard);
        pRemote.Controls.Add(remoteLayout);

        // ===== Guides (lecteur intégré) =====
        var pGuides = NewPage();
        _guides = new GuidesPanel(_cfg, _log);
        pGuides.Controls.Add(_guides);

        // ===== Route (route de progression intégrée ; chaque étape ouvre son guide GP) =====
        var pRoute = NewPage();
        _route = new RoutePanel(_cfg, _log);
        pRoute.Controls.Add(_route);
        _route.OpenGuide += id => { _side.Selected = 3; _guides.OpenFromElsewhere(id); };

        // ===== Metamob (carnet de progression + suivi de quête ; données gardées sur le PC) =====
        var pMetamob = NewPage();
        _metamob = new MetamobPanel(_cfg, _log);
        _scrap = new ScrapPanel(_cfg, _log);
        _metamobAvis = new MetamobAvisPanel(_metamob, _scrap);
        // même taille que Stuff : dans la hub, ou dans sa fenêtre détachée si l'onglet y est
        _metamobAvis.BigChanged += on =>
        {
            // Metamob + Avis : plus haut que Stuff pour voir toute la liste des blocs et des pierres
            if (_tabWins.TryGetValue(5, out var tw)) tw.SetBig(on, Theme.Sz(880, 900));
            else SetBig(on, _metamobAvis, Theme.Sz(880, 900));
        };
        _metamobAvis.Changed += () => { if (_side.Selected == 5) _nav.Tools = _metamobAvis.Toolbar; };
        pMetamob.Controls.Add(_metamobAvis);
        if (_metamob.HasSyncKey) { _ = _metamob.EnsureStartedAsync(); _metamob.Activated(); } // sans clé : démarré à la première ouverture

        // ===== Outils (XP de métier, liste de crafts ; données gardées sur le PC) =====
        // ===== Stuff (onglet à part, même page que Outils, vue Stuff seule) =====
        var pStuff = NewPage();
        _stuff = new ToolsPanel(_log, "stuff");
        _stuff.BigChanged += on => { if (_tabWins.TryGetValue(6, out var tw)) tw.SetBig(on, Theme.Sz(840, 805)); else SetBig(on, _stuff); };
        pStuff.Controls.Add(_stuff);

        // ===== Outils (XP de métier, liste de crafts ; données gardées sur le PC) =====
        var pTools = NewPage();
        _tools = new ToolsPanel(_log);
        _tools.BigChanged += SetToolsBig;
        pTools.Controls.Add(_tools);

        // ===== Boss (fiches de combat, données publiques) =====
        var pBoss = NewPage();
        _boss = new BossPanel(_cfg, _log);
        pBoss.Controls.Add(_boss);


        // pastille du profil dans la page des guides : les profils se gèrent ici, dans l'onglet Comptes
        _guides.OpenAccounts += () => _side.Selected = 0;
        _guides.ProfileChosen += n => { if (n.Length > 0 && n != _guides.ActiveProfile) { _guides.UseProfile(n); OnProfileSwitched(null); } };
        UpdateProfileCard();
        ShowLists();
    }

    // ---------- Profils (onglet Comptes) ----------

    readonly WoodButton _profPick = new() { Icon = Picto.Down, Size = Theme.Sz(190, 34), Anchor = AnchorStyles.Left | AnchorStyles.Right, Font = Theme.BodyFont(9.5f, FontStyle.Bold) };
    readonly WoodButton _profAdd = new() { Text = "Nouveau", Size = Theme.Sz(104, 34), Anchor = AnchorStyles.Right, Margin = Theme.Pad(8, 3, 0, 3), Font = Theme.BodyFont(9.5f, FontStyle.Bold) };
    readonly WoodButton _profCancel = new() { Icon = Picto.Cross, IconColor = Theme.SubText, Size = Theme.Sz(34, 34), Anchor = AnchorStyles.Right, Margin = Theme.Pad(6, 3, 0, 3), Visible = false };
    readonly WoodButton _charsPick = new() { Icon = Picto.Accounts, Size = Theme.Sz(190, 34), Anchor = AnchorStyles.Left | AnchorStyles.Right, Font = Theme.BodyFont(9.5f, FontStyle.Bold) };
    readonly TextBox _profName = InputBox("Nom du nouveau profil");
    readonly CharList _charList = new() { Dock = DockStyle.Top, Visible = false, Empty = "Aucun perso vu pour l'instant : lance Dofus (ici) ou l'agent (autre PC)." };
    readonly CharList _profList = new() { Dock = DockStyle.Top, Visible = false, Radio = true };
    readonly ThemeTip _profTip = new();
    readonly System.Windows.Forms.Timer _delArm = new() { Interval = 3000 };
    InputField _profField = null!;
    bool _naming;
    string? _delArmed; // profil dont la croix attend le second clic

    List<string> ProfileChars(string profile) => _cfg.ProfileChars.TryGetValue(profile, out var l) ? l : new List<string>();

    string CharsLabel(string profile)
    {
        int n = ProfileChars(profile).Count;
        return n == 0 ? "tous les persos" : n == 1 ? "1 perso" : $"{n} persos";
    }

    CardPanel BuildProfileCard()
    {
        var card = new CardPanel { Dock = DockStyle.Top, Height = Theme.Px(112), Padding = Theme.Pad(16, 12, 16, 12), Margin = Theme.Pad(0, 0, 0, 12) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, BackColor = Theme.Card };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.Px(74)));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        Label FieldLabel(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.SubText, BackColor = Theme.Card, Font = Theme.DisplayFont(11) };

        // ligne 1 : profil actif (liste dépliable), nouveau profil (champ en place, croix pour annuler)
        grid.Controls.Add(FieldLabel("Profil"), 0, 0);
        var slot = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Margin = Padding.Empty };
        _profPick.Dock = DockStyle.Fill;
        _profField = new InputField(_profName) { Dock = DockStyle.Fill, Visible = false };
        slot.Controls.Add(_profPick);
        slot.Controls.Add(_profField);
        grid.Controls.Add(slot, 1, 0);
        grid.Controls.Add(_profAdd, 2, 0);
        grid.Controls.Add(_profCancel, 3, 0);

        // ligne 2 : persos rattachés au profil
        grid.Controls.Add(FieldLabel("Persos"), 0, 1);
        grid.Controls.Add(_charsPick, 1, 1);
        grid.SetColumnSpan(_charsPick, 3);

        _profPick.Click += (_, _) => ToggleList(_profList);
        _charsPick.Click += (_, _) => ToggleList(_charList);
        _profList.Toggled += (name, _) => { DisarmDelete(); if (name != _guides.ActiveProfile) { _guides.UseProfile(name); OnProfileSwitched(null); } }; // la liste reste ouverte : rien ne bouge sous la souris après le choix
        _profList.Removed += DeleteProfile;
        _profList.Rename += name => { DisarmDelete(); SetNaming(true, name); };
        _charList.Toggled += (name, on) => SetProfileChar(_guides.ActiveProfile, name, on);
        _charList.Removed += ForgetChar;
        _charList.SexToggled += ToggleSex;
        ClassIcons.IsFemale = n => _cfg.FemaleChars.Contains(n);
        _profAdd.Click += (_, _) => { if (_naming) CreateProfile(); else SetNaming(true); };
        _profCancel.Click += (_, _) => SetNaming(false);
        _profName.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CreateProfile(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; SetNaming(false); }
        };
        _delArm.Tick += (_, _) => DisarmDelete();
        _profTip.SetToolTip(_profAdd, "Créer un profil (un par perso ou par équipe)");
        _profTip.SetToolTip(_profCancel, "Annuler");
        _profTip.SetToolTip(_charsPick, "Persos rattachés à ce profil : seuls eux apparaissent dans l'ordre d'initiative,\nle cycle des comptes et la roue. Aucun coché = tous les persos.");
        card.Controls.Add(grid);
        return card;
    }

    string? _renameFrom; // profil en cours de renommage (null : création)

    void SetNaming(bool on, string? renameFrom = null)
    {
        _naming = on;
        _renameFrom = on ? renameFrom : null;
        _profField.Visible = on;
        _profPick.Visible = !on;
        _profCancel.Visible = on;
        _profAdd.Text = on ? (renameFrom != null ? "Renommer" : "Créer") : "Nouveau";
        _profAdd.Highlight = on;
        if (on) { _profName.Text = renameFrom ?? ""; _profName.Focus(); _profName.SelectAll(); }
    }

    void CreateProfile()
    {
        string raw = _profName.Text.Trim();
        if (raw.Length == 0) { SetNaming(false); return; }
        if (_renameFrom is { } from) { RenameProfile(from, raw); return; }
        if (_guides.AddProfile(raw) is { } err)
        {
            _profName.SelectAll();
            _profTip.Show(err, _profField, 0, _profField.Height + 2, 2500);
            return;
        }
        SetNaming(false);
        OnProfileSwitched(null);
        _log.Write($"Profil créé : {_guides.ActiveProfile}.");
    }

    void RenameProfile(string from, string raw)
    {
        if (_guides.RenameProfile(from, raw) is { } err)
        {
            _profName.SelectAll();
            _profTip.Show(err, _profField, 0, _profField.Height + 2, 2500);
            return;
        }
        string to = GuideStore.CleanName(raw);
        if (to != from && _cfg.ProfileChars.Remove(from, out var chars)) { _cfg.ProfileChars[to] = chars; _cfg.Save(); }
        SetNaming(false);
        _boss.ProfileRenamed(from, to);
        _metamob.ProfileRenamed(from, to);
        _route.ProfileRenamed(from, to);
        UpdateProfileCard();
    }

    /// Croix d'un profil : premier clic, la ligne demande confirmation (3 s) ; second clic, le profil est supprimé
    /// avec sa progression dans les guides et ses succès. On garde toujours au moins un profil.
    void DeleteProfile(string name)
    {
        if (_delArmed != name)
        {
            _delArmed = name;
            _delArm.Stop(); _delArm.Start();
            FillProfList();
            return;
        }
        DisarmDelete();
        if (!_guides.DeleteProfile(name)) return;
        _log.Write($"Profil supprimé : {name}.");
        OnProfileSwitched(name);
    }

    void DisarmDelete()
    {
        _delArm.Stop();
        if (_delArmed == null) return;
        _delArmed = null;
        FillProfList();
    }

    /// Profil actif changé, ou profil supprimé : guides, succès des boss et liste des persos suivent.
    void OnProfileSwitched(string? deleted)
    {
        if (deleted != null)
        {
            if (_cfg.ProfileChars.Remove(deleted)) _cfg.Save();
            _boss.ProfileDeleted(deleted);
            _metamob.ProfileDeleted(deleted);
            _route.ProfileDeleted(deleted);
        }
        else { _boss.ProfileChanged(); _metamob.ProfileChanged(); }
        _route.ProfileChanged();
        _scrap.ProfileChanged();
        UpdateProfileCard();
        _accountSig = null;
        RefreshView();
    }

    void UpdateProfileCard()
    {
        string cur = _guides.ActiveProfile;
        _profPick.Text = cur;
        _charsPick.Text = CharsLabel(cur);
        _profTip.SetToolTip(_profPick, $"Profil actif : {cur} (aussi utilisé par les onglets Guides et Boss)");
        if (_charOpen) FillCharList();
        FillProfList();
    }

    // Listes sous le bandeau, fermées par défaut : le bouton du profil ouvre les profils, « Persos » ouvre les persos.
    // État gardé à part : Control.Visible vaut false tant que la fenêtre n'est pas affichée.
    bool _profOpen, _charOpen;

    void ToggleList(CharList list)
    {
        if (list == _profList) _profOpen = !_profOpen; else _charOpen = !_charOpen;
        DisarmDelete();
        ShowLists();
    }

    void ShowLists()
    {
        _profList.Visible = _profOpen;
        _charList.Visible = _charOpen;
        _profPick.Icon = _profOpen ? Picto.Up : Picto.Down;
        _profPick.Highlight = _profOpen;
        _profPick.Invalidate();
        _charsPick.Highlight = _charOpen;
        if (_profOpen) FillProfList();
        if (_charOpen) { _charListSig = null; FillCharList(); }
    }

    /// Profils : pastille du profil actif, persos rattachés et guides commencés, croix pour supprimer.
    void FillProfList()
    {
        if (!_profOpen) return;
        string cur = _guides.ActiveProfile;
        var names = _guides.ProfileNames();
        var rows = names.Select(n =>
        {
            int g = _guides.GuideCount(n);
            string sub = n == _delArmed ? "cliquer encore sur × pour supprimer"
                : $"{CharsLabel(n)} · " + (g == 0 ? "aucun guide commencé" : g == 1 ? "1 guide commencé" : $"{g} guides commencés");
            return new CharList.Row(n, sub, n == cur, names.Count > 1, null, n == _delArmed, Renamable: true);
        }).ToList();
        _profList.SetRows("Profils", rows);
    }

    string? _charListSig;

    void FillCharList(List<Account>? all = null)
    {
        string profile = _guides.ActiveProfile;
        var online = (all ?? _core.AllAccounts()).GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First());
        var chosen = ProfileChars(profile);
        var rows = _cfg.Order.Where(n => n.Length > 0).Distinct()
            .Select(n => online.TryGetValue(n, out var a)
                ? new CharList.Row(n, $"{a.Class} · {a.Pc ?? "Ce PC"}", chosen.Contains(n), false, Theme.Green, Female: _cfg.FemaleChars.Contains(n))
                : new CharList.Row(n, "hors ligne", chosen.Contains(n), true, Theme.BorderLight, Female: _cfg.FemaleChars.Contains(n)))
            .ToList();
        string sig = profile + "#" + string.Join("|", rows);
        if (sig == _charListSig) return;
        _charListSig = sig;
        _charList.SetRows($"Persos de « {profile} »", rows);
    }
    /// Oublie un perso hors ligne : retiré de l'ordre, des profils et du rôle de chef. Il revient s'il se reconnecte.
    void ForgetChar(string name)
    {
        if (_core.AllAccounts().Any(a => a.Name == name)) return; // connecté : il serait aussitôt réajouté
        _cfg.Order.Remove(name);
        foreach (var key in _cfg.ProfileChars.Keys.ToList())
            if (_cfg.ProfileChars[key].Remove(name) && _cfg.ProfileChars[key].Count == 0) _cfg.ProfileChars.Remove(key);
        if (_cfg.Leader == name) _cfg.Leader = "";
        _cfg.Save();
        _log.Write($"Perso oublié : {name}.");
        UpdateProfileCard();
        _accountSig = null;
        RefreshView();
    }

    /// Bascule homme / femme : change la tête de classe partout (cartes, roue).
    void ToggleSex(string name)
    {
        if (!_cfg.FemaleChars.Remove(name)) _cfg.FemaleChars.Add(name);
        _cfg.Save();
        _accountSig = null;
        RefreshView();
        FillCharList();
    }

    void SetProfileChar(string profile, string name, bool on)
    {
        var list = ProfileChars(profile);
        if (on && !list.Contains(name)) list.Add(name);
        if (!on) list.Remove(name);
        // rangés dans l'ordre d'initiative
        list = list.Distinct().OrderBy(n => { int i = _cfg.Order.IndexOf(n); return i < 0 ? int.MaxValue : i; }).ToList();
        if (list.Count == 0) _cfg.ProfileChars.Remove(profile); else _cfg.ProfileChars[profile] = list;
        _cfg.Save();
        UpdateProfileCard();
        _accountSig = null;
        RefreshView();
    }

    CardPanel BuildThemeCard()
    {
        var card = new CardPanel { Dock = DockStyle.Top, Height = Theme.Px(72), Padding = Theme.Pad(16, 14, 16, 14), Margin = Theme.Pad(0, 0, 0, 12) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.Card };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(new Label
        {
            Text = "Thème de l'interface", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.Text,
            BackColor = Theme.Card, Font = Theme.BodyFont(10f)
        });
        var pick = new WoodButton { Text = Theme.P.Label, Icon = Picto.Down, Size = Theme.Sz(190, 34), Anchor = AnchorStyles.Right, Font = Theme.BodyFont(9.5f, FontStyle.Bold) };
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true, Font = Theme.BodyFont(10) };
        pick.Click += (_, _) =>
        {
            menu.Items.Clear();
            menu.Renderer = new ToolStripProfessionalRenderer(new HostPicker.DarkMenuColors()) { RoundedEdges = false };
            menu.BackColor = Theme.Input;
            foreach (var p in Theme.All)
            {
                var it = new ToolStripMenuItem(p.Label) { Checked = p == Theme.P, ForeColor = Theme.Text };
                it.Click += (_, _) => SetTheme(p.Name);
                menu.Items.Add(it);
            }
            menu.MinimumSize = new Size(pick.Width, 0);
            menu.Show(pick, new Point(0, pick.Height + 2));
        };
        Theme.Changed += () => pick.Text = Theme.P.Label;
        grid.Controls.Add(pick);
        card.Controls.Add(grid);
        return card;
    }

    CardPanel BuildFloatCard()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Card };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int height = 0;
        void Add(Control c, int h)
        {
            c.Dock = DockStyle.Fill;
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.Px(h)));
            grid.Controls.Add(c);
            height += h;
        }
        Label Text(string t, float size, Color color) =>
            new() { Text = t, ForeColor = color, BackColor = Theme.Card, Font = Theme.BodyFont(size), TextAlign = ContentAlignment.BottomLeft };
        // une ligne de boutons à choix unique, de largeurs égales
        void Choice(string title, string hint, string[] labels, int[] values, Func<int> get, Action<int> set)
        {
            Add(Text(title, 10f, Theme.Text), 24);
            Add(Text(hint, 8f, Theme.SubText), 32);
            var row = new TableLayoutPanel { ColumnCount = labels.Length, RowCount = 1, BackColor = Theme.Card, Margin = Padding.Empty };
            var buttons = new List<WoodButton>();
            for (int i = 0; i < labels.Length; i++)
            {
                int value = values[i];
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / labels.Length));
                var b = new WoodButton { Text = labels[i], Dock = DockStyle.Fill, Margin = Theme.Pad(1, 2, 1, 2), Font = Theme.BodyFont(8.5f, FontStyle.Bold), Highlight = get() == value };
                b.Click += (_, _) =>
                {
                    set(value);
                    _cfg.Save();
                    Theme.SetLook(_cfg.PageZoom, _cfg.GuideZoom, _cfg.Relief, _cfg.GuideFooter);
                    for (int k = 0; k < buttons.Count; k++) buttons[k].Highlight = values[k] == value;
                };
                buttons.Add(b);
                row.Controls.Add(b);
            }
            Add(row, 40);
        }
        int[] sizes = { 85, 100, 115, 130, 150 };
        var percents = sizes.Select(v => v + " %").ToArray();
        Choice("Taille de la police", "Pages du hub (Guides, Boss, Outils...). Comptes et Options gardent leur taille.", percents, sizes, () => _cfg.PageZoom, v => _cfg.PageZoom = v);
        Choice("Taille du texte des guides", "Le texte de l'étape affichée.", percents, sizes, () => _cfg.GuideZoom, v => _cfg.GuideZoom = v);
        Choice("Relief et ombres", "Aucun : tout à plat. Léger : liseré et ombre courte.", new[] { "Aucun", "Léger", "Complet" }, new[] { 0, 1, 2 }, () => _cfg.Relief, v => _cfg.Relief = v);
        var foot = new GoldCheck("Boutons Précédente / Suivante sous le texte") { BackColor = Theme.Card, Checked = _cfg.GuideFooter };
        foot.CheckedChanged += () =>
        {
            _cfg.GuideFooter = foot.Checked;
            _cfg.Save();
            Theme.SetLook(_cfg.PageZoom, _cfg.GuideZoom, _cfg.Relief, _cfg.GuideFooter);
        };
        Add(foot, 34);
        Add(Text("Masqués, on passe d'étape avec les flèches à côté de la barre ou les flèches du clavier.", 8f, Theme.SubText), 24);
        var top = new GoldCheck("Barre toujours au premier plan") { BackColor = Theme.Card, Checked = _cfg.FloatBarTopMost };
        top.CheckedChanged += () =>
        {
            _cfg.FloatBarTopMost = top.Checked;
            _cfg.Save();
            if (_float == null) return; // barre non affichée : pris en compte à son ouverture
            _float.Close(); _float.Dispose(); _float = null;
            ShowFloatBar();
        };
        Add(top, 34);
        var wins = new GoldCheck("Un onglet = une fenêtre (barre flottante)") { BackColor = Theme.Card, Checked = _cfg.FloatBarWindows };
        wins.CheckedChanged += () => { _cfg.FloatBarWindows = wins.Checked; _cfg.Save(); };
        Add(wins, 34);
        Add(Text("Guides, Route, Metamob et Boss s'ouvrent chacun dans leur fenêtre ; un clic sur l'onglet la ferme.", 8f, Theme.SubText), 24);
        Add(Text("La barre s'affiche avec l'épingle, en haut.", 8f, Theme.SubText), 24);
        var quit = new WoodButton { Text = "Quitter LuSoft", Font = Theme.BodyFont(9.5f, FontStyle.Bold) };
        quit.Click += (_, _) => Close(); // comme la croix : ferme tout (barre, fenêtres d'onglet, agent local)
        Add(quit, 40);
        var card = new CardPanel { Dock = DockStyle.Top, Height = Theme.Px(height + 32), Padding = Theme.Pad(16, 14, 16, 14), Margin = Theme.Pad(0, 0, 0, 12) };
        card.Controls.Add(grid);
        return card;
    }

    void SetTheme(string name)
    {
        if (Theme.P.Name == name) return;
        _cfg.Theme = name;
        _cfg.Save();
        Theme.Apply(name);
        _accountSig = _agentSig = null; // cartes recréées avec les nouvelles couleurs
        RefreshView();
        UpdateVersionLines();
    }

    internal static CardPanel BuildConnectCard(HostPicker hostBox, TextBox appBox, Action onConnect, Action onForget, Action onLaunch)
    {
        var card = new CardPanel { Dock = DockStyle.Fill, Height = Theme.Px(108), Padding = Theme.Pad(16, 12, 16, 12), Margin = Theme.Pad(0, 0, 0, 8) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, BackColor = Theme.Card };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.Px(96)));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        Label FieldLabel(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.SubText, BackColor = Theme.Card, Font = Theme.DisplayFont(11) };
        grid.Controls.Add(FieldLabel("PC distant"), 0, 0);
        grid.Controls.Add(hostBox, 1, 0);
        var forget = new WoodButton { Icon = Picto.Cross, IconColor = Theme.Red, Size = Theme.Sz(28, 28), Anchor = AnchorStyles.Left, Margin = Theme.Pad(4, 0, 0, 0) };
        forget.Click += (_, _) => onForget();
        new ThemeTip().SetToolTip(forget, "Oublier ce PC");
        grid.Controls.Add(forget, 2, 0);
        grid.Controls.Add(FieldLabel("Application"), 0, 1);
        grid.Controls.Add(new InputField(appBox), 1, 1);
        var connect = new WoodButton { Text = "Se connecter", Icon = Picto.Play, Size = Theme.Sz(160, 36), Anchor = AnchorStyles.Right, Margin = Theme.Pad(12, 0, 0, 0) };
        connect.Click += (_, _) => onConnect();
        grid.Controls.Add(connect, 3, 0);
        var launch = new WoodButton { Text = "Lancer Dofus", Icon = Picto.Egg, Size = Theme.Sz(160, 36), Anchor = AnchorStyles.Right, Margin = Theme.Pad(12, 0, 0, 0) };
        launch.Click += (_, _) => onLaunch();
        new ThemeTip().SetToolTip(launch, "Lance Dofus sur le PC distant (ouvre d'abord le stream Moonlight si l'agent n'est pas connecté)");
        grid.Controls.Add(launch, 3, 1);
        new ThemeTip().SetToolTip(connect, "Se connecter (stream Moonlight)");
        // fenêtre étroite : boutons réduits à leur icône pour laisser de la place au champ PC distant
        grid.Resize += (_, _) =>
        {
            bool compact = grid.Width < Theme.Px(440);
            connect.Text = compact ? "" : "Se connecter";
            launch.Text = compact ? "" : "Lancer Dofus";
            int bw = compact ? Theme.Px(40) : Math.Clamp(grid.Width / 3, Theme.Px(130), Theme.Px(160));
            connect.Width = bw; launch.Width = bw;
            connect.Margin = launch.Margin = new Padding(Theme.Px(compact ? 8 : 12), 0, 0, 0);
        };
        card.Controls.Add(grid);
        return card;
    }

    void FillHosts(string select)
    {
        _hostBox.Items.Clear();
        _hostBox.Items.AddRange(_cfg.Remotes);
        var sel = _cfg.Remotes.FirstOrDefault(t => t.Host.Equals(select, StringComparison.OrdinalIgnoreCase)) ?? _cfg.Remotes.FirstOrDefault();
        if (sel != null) { _hostBox.Text = sel.Host; _appBox.Text = sel.App; }
        else { _hostBox.Text = ""; _appBox.Text = "Desktop"; }
    }

    void ForgetHost()
    {
        string host = _hostBox.Text.Trim();
        int n = _cfg.Remotes.RemoveAll(t => t.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
        if (n == 0) return;
        _cfg.RemoteHost = _cfg.Remotes.FirstOrDefault()?.Host ?? "";
        _cfg.Save();
        FillHosts(_cfg.RemoteHost);
        _log.Write($"PC distant oublié : {host}");
    }

    internal static TextBox InputBox(string placeholder) => new()
    {
        PlaceholderText = placeholder, BorderStyle = BorderStyle.None, BackColor = Theme.Input,
        ForeColor = Theme.Text, Font = Theme.DisplayFont(10), Anchor = AnchorStyles.Left | AnchorStyles.Right
    };

    static Label Hint(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Theme.SubText, BackColor = Theme.Bg,
        Font = Theme.BodyFont(8.5f), Margin = Theme.Pad(2, 8, 2, 0),
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right // dans un tableau : passe à la ligne au lieu d'élargir la colonne
    };

    void OpenLogFile()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_log.PathOnDisk) { UseShellExecute = true }); }
        catch (Exception ex) { _log.Write("Impossible d'ouvrir le journal : " + ex.Message); }
    }

    void AppendLog(string line)
    {
        if (_logBox.Lines.Length > 300) _logBox.Lines = _logBox.Lines[^200..];
        _logBox.AppendText(line + Environment.NewLine);
    }

    void RefreshView()
    {
        // hub caché ou réduit : les listes ne sont pas reconstruites (elles le seront au réaffichage)
        bool shown = Visible && WindowState != FormWindowState.Minimized;
        var allAccounts = _core.AllAccounts();
        var accounts = _core.ForProfile(allAccounts);
        if (shown && _charOpen) FillCharList(allAccounts); // pastilles connecté / hors ligne à jour
        string sig = string.Join("|", accounts.Select(a => $"{a.Name}/{a.Class}/{a.Pc}")) + "#" + _cfg.Leader;
        if (shown && sig != _accountSig)
        {
            _accountSig = sig;
            _accountList.SuspendLayout();
            foreach (Control c in _accountList.Controls.Cast<Control>().ToList()) c.Dispose();
            if (accounts.Count == 0)
                _accountList.Controls.Add(Hint(ProfileChars(_cfg.GuideProfile).Count > 0
                    ? $"Aucun perso du profil « {_cfg.GuideProfile} » n'est connecté. Coche d'autres persos dans « Persos » ci-dessus, ou décoche-les tous pour voir tout le monde."
                    : "Aucun personnage détecté. Lance Dofus (ici) ou LuSoft-Agent (sur l'autre PC)."));
            for (int i = 0; i < accounts.Count; i++)
            {
                var a = accounts[i];
                var cardCtl = new AccountCard(a, i, a.Name == _cfg.Leader, i == 0, i == accounts.Count - 1);
                cardCtl.LeaderClicked += () => { _core.SetLeader(a.Name); _accountSig = null; RefreshView(); };
                cardCtl.MoveClicked += d => { _core.Move(a.Name, d); _accountSig = null; RefreshView(); };
                _accountList.Controls.Add(cardCtl);
            }
            FitChildren(_accountList);
            _accountList.ResumeLayout();
        }

        var agents = _core.Agents.Values.ToList();
        if (shown) UpdateVersionLines();

        // Aucun PC distant enregistré : on reprend l'IP du premier agent connecté.
        if (_cfg.Remotes.Count == 0 && agents.FirstOrDefault(a => a.Online) is { } first)
        {
            string ip = first.Endpoint.Address.ToString();
            _cfg.Remotes.Add(new RemoteTarget { Host = ip, App = "Desktop" });
            _cfg.RemoteHost = ip;
            _cfg.Save();
            FillHosts(ip);
            _log.Write($"PC distant enregistré automatiquement : {ip} ({first.Pc})");
        }
        if (!shown) return;
        var linked = agents.ToDictionary(a => a, a => _core.ResolveMoonlight(a) != IntPtr.Zero); // une seule recherche de fenêtre par agent
        string asig = string.Join("|", agents.Select(a => $"{a.Pc}/{a.Online}/{a.Endpoint.Address}/{string.Join(",", a.Chars.Select(c => c.Name))}/{linked[a]}/{_core.IsPaired(a.Pc)}"));
        if (asig != _agentSig)
        {
            _agentSig = asig;
            _agentList.SuspendLayout();
            foreach (Control c in _agentList.Controls.Cast<Control>().ToList()) c.Dispose();
            if (agents.Count == 0)
                _agentList.Controls.Add(Hint("Aucun agent connecté pour l'instant.\n" +
                                             "• Lance LuSoft-Agent sur l'autre PC (ou « Se connecter » si Vibeshine le démarre).\n" +
                                             "• S'il tourne déjà : vérifie son IP du hub (clic droit sur son icône) et le pare-feu."));
            foreach (var a in agents)
            {
                var cardCtl = new AgentCard(a, linked[a], _core.IsPaired(a.Pc));
                cardCtl.AssignButton.Click += (_, _) => AssignMoonlight(a.Pc);
                cardCtl.PairButton.Click += (_, _) => ShowPairing(a.Pc);
                _pinTip.SetToolTip(cardCtl.PairButton, "Relie ce PC au hub avec un code : personne d'autre sur le réseau ne peut alors se faire passer pour lui, ni lire le copier-coller");
                cardCtl.PresetsButton.Click += (_, _) => _core.SendPresets(a);
                _pinTip.SetToolTip(cardCtl.PresetsButton, "Copie tes dispositions d'interface Dofus de ce PC sur ce PC distant (Dofus doit y être fermé ; l'ancien fichier est gardé)");
                _agentList.Controls.Add(cardCtl);
            }
            FitChildren(_agentList);
            _agentList.ResumeLayout();
            FitAgentList();
        }
    }

    TableLayoutPanel? _remoteLayout;

    /// Bloc des PC distants à la hauteur de ses cartes : pas de défilement inutile ; au-delà de 60 % de la page, il défile.
    void FitAgentList()
    {
        if (_remoteLayout == null) return;
        // un texte qui passe à la ligne n'a pas encore sa hauteur finale : on la demande
        int h = _agentList.Padding.Vertical + _agentList.Controls.Cast<Control>().Sum(c =>
            (c is Label { AutoSize: true } l ? l.GetPreferredSize(new Size(l.MaximumSize.Width, 0)).Height : c.Height) + c.Margin.Vertical) + 4;
        _remoteLayout.RowStyles[3].Height = Math.Min(h, _remoteLayout.ClientSize.Height * 6 / 10);
    }

    // ---------- Appairage ----------

    PairForm? _pairForm;

    void ShowPairing(string pc)
    {
        _pairForm?.Close();
        string code = _core.StartPairing();
        var f = new PairForm(code, pc);
        _pairForm = f;
        void OnPaired(string who)
        {
            if (!f.IsDisposed) f.Done();
            _agentSig = null;
            // Moonlight trouvé tout seul (titre mémorisé ou fenêtre unique) : pas besoin du clic « Associer Moonlight »
            if (_core.Agents.TryGetValue(who, out var ag) && _core.ResolveMoonlight(ag) == IntPtr.Zero) AssignMoonlight(who);
            RefreshView();
        }
        _core.Paired += OnPaired;
        if (_core.Agents.TryGetValue(pc, out var target)) _core.AskPairCode(target); // l'agent ouvre la case où taper le code
        f.FormClosed += (_, _) => { _core.Paired -= OnPaired; _core.StopPairing(); if (_pairForm == f) _pairForm = null; };
        f.Show(this);
    }

    /// Après la connexion Moonlight : fenêtre d'appairage ouverte d'office si le PC distant n'est pas (bien) appairé.
    async void AutoPair()
    {
        string host = _hostBox.Text.Trim();
        for (int i = 0; i < 45; i++)
        {
            await Task.Delay(1000);
            if (IsDisposed || _pairForm != null) return;
            if (_core.FindAgent(host) is { } a && _core.NeedsPairing(a.Pc)) { ShowPairing(a.Pc); return; }
        }
    }

    // ---------- Raccourcis ----------

    void StartCapture(string key, WoodButton btn)
    {
        btn.Text = "Appuie sur une touche...";
        btn.Highlight = true;
        _hooks.CaptureNext(bind =>
        {
            btn.Highlight = false;
            if (bind == null) { btn.Text = _cfg.Binds[key].ToString(); return; }
            SetBind(key, bind);
        });
    }

    void SetBind(string key, Bind bind)
    {
        if (!bind.IsEmpty)
            foreach (var (other, b) in _cfg.Binds.ToList())
                if (other != key && b.Matches(bind.Vk, bind.Ctrl, bind.Alt, bind.Shift))
                {
                    _cfg.Binds[other] = new Bind();
                    if (_bindButtons.TryGetValue(other, out var ob)) ob.Text = "Aucun";
                }
        _cfg.Binds[key] = bind;
        _bindButtons[key].Text = bind.ToString();
        _cfg.Save();
    }

    void OnBindDown(string name)
    {
        switch (name)
        {
            case BindNames.Next: _core.Step(+1); break;
            case BindNames.Prev: _core.Step(-1); break;
            case BindNames.Leader: _core.FocusLeader(); break;
            case BindNames.GuideNext: _guides.Command("next"); break;
            case BindNames.GuidePrev: _guides.Command("prev"); break;
            case BindNames.GuideTravel: _guides.Command("travel"); break;
            case BindNames.Radial:
                var accounts = _core.Accounts();
                _radial.ShowAt(Cursor.Position, accounts, _core.Current(accounts)?.Name);
                break;
        }
    }

    void OnBindUp(string name)
    {
        if (name == BindNames.Radial && _radial.CloseAndSelect() is { } acc)
            _core.Focus(acc);
    }

    void SetAutoFocus(bool on)
    {
        if (_cfg.AutoFocus == on) return;
        _cfg.AutoFocus = on;
        _cfg.Save();
        _log.Write("Focus auto " + (on ? "activé." : "coupé."));
    }

    // ---------- Moonlight ----------

    /// Lance "Moonlight.exe stream <hôte> <appli>". Sur l'autre PC, Vibeshine démarre l'application
    /// et ses commandes détachées (l'agent) : un seul clic connecte le stream et lance l'agent.
    /// Lance Dofus sur le PC distant. Si son agent n'est pas encore connecté, ouvre d'abord le stream
    /// (Vibeshine démarre l'agent) puis attend l'agent jusqu'à 45 s.
    bool _launching;
    async void LaunchDofus()
    {
        if (_launching) return;
        _launching = true;
        try
        {
            string host = _hostBox.Text.Trim();
            var agent = host.Length > 0 ? _core.FindAgent(host) : _core.Agents.Values.FirstOrDefault(a => a.Online);
            if (agent == null || !agent.Online)
            {
                _log.Write("Lancer Dofus : agent pas encore connecté, ouverture du stream Moonlight...");
                if (!ConnectMoonlight()) return;
                host = _hostBox.Text.Trim();
                for (int i = 0; i < 45 && (agent == null || !agent.Online); i++)
                {
                    await Task.Delay(1000);
                    if (IsDisposed) return;
                    agent = _core.FindAgent(host);
                }
                if (agent == null || !agent.Online)
                {
                    _log.Write("Lancer Dofus : l'agent n'a pas répondu (Vibeshine le lance-t-il au début du stream ?).");
                    return;
                }
            }
            _core.LaunchDofus(agent);
            _log.Write($"Lancer Dofus : demande envoyée à {agent.Pc}.");
        }
        catch (Exception ex) { _log.Write("Lancer Dofus : " + ex.Message); } // async void : une erreur ici arrêterait l'appli
        finally { _launching = false; }
    }

    bool ConnectMoonlight()
    {
        string host = _hostBox.Text.Trim();
        if (host.Length == 0)
        {
            var known = _core.Agents.Values.FirstOrDefault();
            if (known == null) { _log.Write("Connexion : indique le nom ou l'IP du PC distant (celui que Moonlight connaît)."); _hostBox.Focus(); return false; }
            host = known.Endpoint.Address.ToString();
            _hostBox.Text = host;
        }
        string app = _appBox.Text.Trim();
        if (app.Length == 0) { app = "Desktop"; _appBox.Text = app; }
        var target = _cfg.Remotes.FirstOrDefault(t => t.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
        if (target == null) { target = new RemoteTarget { Host = host }; _cfg.Remotes.Add(target); _log.Write($"Nouveau PC distant enregistré : {host}"); }
        target.App = app;
        _cfg.RemoteHost = host;
        _cfg.Save();
        FillHosts(host);

        string? exe = FindMoonlight();
        if (exe == null)
        {
            using var dlg = new OpenFileDialog { Title = "Où se trouve Moonlight.exe ?", Filter = "Moonlight|Moonlight.exe|Programmes|*.exe" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return false;
            exe = dlg.FileName;
            _cfg.MoonlightExe = exe;
            _cfg.Save();
        }

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            psi.ArgumentList.Add("stream");
            psi.ArgumentList.Add("--no-audio-on-host"); // son du PC distant coupé là-bas, il ne sort que sur ce PC
            psi.ArgumentList.Add(host);
            psi.ArgumentList.Add(app);
            System.Diagnostics.Process.Start(psi);
            _log.Write($"Connexion Moonlight : {host} / « {app} ». L'agent démarre avec le stream si Vibeshine est configuré.");
            return true;
        }
        catch (Exception ex) { _log.Write("Impossible de lancer Moonlight : " + ex.Message); return false; }
    }

    string? FindMoonlight()
    {
        if (File.Exists(_cfg.MoonlightExe)) return _cfg.MoonlightExe;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("Moonlight"))
            try { if (p.MainModule?.FileName is { } f && File.Exists(f)) return f; } catch { }
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };
        foreach (var d in dirs)
        {
            if (string.IsNullOrEmpty(d)) continue;
            string f = Path.Combine(d, "Moonlight Game Streaming", "Moonlight.exe");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    async void AssignMoonlight(string pc)
    {
        for (int s = 3; s > 0; s--)
        {
            _log.Write($"Clique sur la fenêtre Moonlight de {pc}... ({s})");
            await Task.Delay(1000);
            if (IsDisposed) return; // hub fermé pendant le compte à rebours
        }
        var fg = Native.GetForegroundWindow();
        if (fg == Handle) { _log.Write("Association annulée : la fenêtre du hub avait encore le focus."); return; }
        try { _core.AssignMoonlight(pc, fg); } catch (Exception ex) { _log.Write("Association Moonlight : " + ex.Message); return; } // async void
        _agentSig = null;
        RefreshView();
    }

    // ---------- Mise à jour ----------

    /// Résultat de la vérification faite au lancement (voir Program.Main).
    static Color StatusColor(string status) =>
        status == "à jour" ? Theme.Green : status == Updater.Checking ? Theme.SubText : Theme.Red;

    bool _checkingUpdates;

    /// Bouton de la barre du haut : vérifie le hub et demande aux agents connectés de vérifier aussi.
    /// S'il y a une mise à jour, même fenêtre de progression qu'au lancement, puis redémarrage.
    async Task CheckUpdatesNow()
    {
        if (_checkingUpdates) return;
        _checkingUpdates = true;
        _nav.UpdateButton.Enabled = false;
        try
        {
            foreach (var a in _core.Agents.Values.Where(a => a.Online))
            {
                if (a.Version != null && _core.IsPaired(a.Pc)) a.UpdateStatus = Updater.Checking;
                _core.RequestUpdate(a);
            }
            _log.Write("Recherche de mises à jour (hub et agent)...");
            var task = Updater.CheckNowAsync("LuSoft-Hub");
            UpdateVersionLines();
            if (await task)
            {
                _log.Write("Hub mis à jour : redémarrage.");
                Close();
                return;
            }
            _log.Write($"Hub v{Version} : {UpdateStatusText()}.");
        }
        finally
        {
            _checkingUpdates = false;
            if (!IsDisposed) { _nav.UpdateButton.Enabled = true; UpdateVersionLines(); }
        }
    }

    static string UpdateStatusText() => Updater.Status.Length > 0 ? Updater.Status : "à jour";

    /// « HUB  v0.7 · à jour » et, en dessous, « AGENT  v0.7 · à jour » (agent en ligne en priorité).
    void UpdateVersionLines()
    {
        var lines = new List<NavBar.VersionLine>
        {
            new("HUB", "v" + Version, UpdateStatusText(), StatusColor(UpdateStatusText()))
        };

        var agent = _core.Agents.Values.OrderByDescending(a => a.Online).ThenByDescending(a => a.LastSeen).FirstOrDefault();
        if (agent == null)
            lines.Add(new("AGENT", "v —", "non connecté", Theme.SubText));
        else if (!agent.Online)
            lines.Add(new("AGENT", agent.Version != null ? "v" + agent.Version : "v —", "hors ligne", Theme.SubText));
        else if (agent.Version == null)
            lines.Add(new("AGENT", "≤ v0.6", "à mettre à jour", Theme.Red));
        else
            lines.Add(new("AGENT", "v" + agent.Version, agent.UpdateStatus ?? "à jour", StatusColor(agent.UpdateStatus ?? "à jour")));

        _nav.Lines = lines;
    }

    // ---------- Barre flottante ----------

    string PinTipText() => _cfg.FloatBar
        ? "Barre flottante activée : la barre et le hub restent au-dessus du jeu. Clic : la retirer"
        : "Afficher une barre flottante toujours au premier plan pour ouvrir le hub d'un clic";

    void SetFloatBar(bool on)
    {
        _cfg.FloatBar = on;
        _cfg.Save();
        _nav.PinButton.Highlight = on;
        _pinTip.SetToolTip(_nav.PinButton, PinTipText());
        if (on) ShowFloatBar();
        else { _float?.Close(); _float?.Dispose(); _float = null; }
        _side.Visible = !on; // la barre flottante sert de menu : pas de doublon des onglets dans le hub
        TopMost = on;        // au-dessus du jeu tant que la barre flottante est là ; se ferme par re-clic sur l'onglet
        _frame?.Sync();
        if (on && Visible && WindowState == FormWindowState.Normal) BringUp(); // hub déjà ouvert : il se recolle à la barre, comme à l'ouverture d'un onglet
        _log.Write(on ? "Barre flottante activée." : "Barre flottante retirée.");
    }

    void ShowFloatBar()
    {
        if (_float == null)
        {
            _float = new FloatBar(_side.Items, _cfg.FloatBarTopMost);
            _float.Picked += OnFloatPicked;
            _float.Moved += p =>
            {
                _cfg.FloatBarX = p.X; _cfg.FloatBarY = p.Y; _cfg.Save();
                // hub ouvert et toujours collé : il suit la barre
                if (Visible && WindowState == FormWindowState.Normal && _dockedAt == Location) Location = (_dockedAt = DockedPlace(Size).to).Value;
            };
            _float.Location = FloatBarStart(_float.Size);
            ClampFloatBar();
            if (!_watchDisplays) // une seule fois : la barre peut être recréée (option « au-dessus »)
            {
                _watchDisplays = true;
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => { if (IsHandleCreated) BeginInvoke(ClampFloatBar); }; // écran débranché ou résolution changée
            }
        }
        SyncFloatBar();
        _float.Show();
    }

    /// La barre entière doit rester dans la zone de travail de son écran (position mémorisée d'un autre écran, résolution changée…).
    void ClampFloatBar()
    {
        if (_float == null || _float.IsDisposed) return;
        var b = _float.BodyBounds;
        var wa = Screen.FromRectangle(b).WorkingArea;
        int dx = b.Left < wa.Left ? wa.Left - b.Left : b.Right > wa.Right ? wa.Right - b.Right : 0;
        int dy = b.Top < wa.Top ? wa.Top - b.Top : b.Bottom > wa.Bottom ? wa.Bottom - b.Bottom : 0;
        if (dx == 0 && dy == 0) return;
        _float.Location = new Point(_float.Left + dx, _float.Top + dy);
        _cfg.FloatBarX = _float.Left; _cfg.FloatBarY = _float.Top; _cfg.Save();
        if (Visible && WindowState == FormWindowState.Normal && _dockedAt == Location) Location = (_dockedAt = DockedPlace(Size).to).Value;
    }

    /// Position mémorisée si elle est encore visible sur un écran, sinon bord droit de l'écran principal, à mi-hauteur.
    Point FloatBarStart(Size size)
    {
        if (_cfg.FloatBarX is int x && _cfg.FloatBarY is int y)
        {
            var r = new Rectangle(x, y, size.Width, size.Height);
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r) && s.WorkingArea.Contains(new Point(x + size.Width / 2, y + 8))))
                return new Point(x, y);
        }
        var wa = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        return new Point(wa.Right - size.Width - 4, wa.Top + (wa.Height - size.Height) / 2);
    }

    /// Onglet surligné dans la barre flottante : celui du hub quand il est affiché.
    void SyncFloatBar()
    {
        if (_float == null) return;
        _float.Selected = Visible && WindowState != FormWindowState.Minimized ? _side.Selected : -1;
        _float.SetOpen(_tabWins.Where(w => w.Value.Visible).Select(w => w.Key)); // fenêtres d'onglet affichées (rangées = pas surlignées)
    }

    /// Clic dans la barre flottante : ouvre le hub sur cet onglet ; re-clic sur l'onglet déjà au premier plan : réduit le hub.
    /// Panneau et libellé d'un onglet qui peut avoir sa propre fenêtre (Outils reste dans le hub : il agrandit sa fenêtre).
    (Control panel, string label)? TabWindowTarget(int i) => i switch
    {
        3 => (_guides, "Guides"), 4 => (_route, "Route"), 5 => (_metamobAvis, "Metamob et Avis"), 6 => (_stuff, "Stuff"), 8 => (_boss, "Boss"), _ => null
    };

    /// Ouvre l'onglet dans sa fenêtre, ou la ferme s'il y est déjà.
    void ToggleTabWindow(int i, Control panel, string label)
    {
        if (_tabWins.TryGetValue(i, out var open))
        {
            if (open.Visible) open.Close();
            else { open.Show(); open.Activate(); } // réduite (cachée) : elle revient
            return;
        }
        var w = new TabWindow(_side.Items[i].Icon, label, panel);
        // grande vue dès la création : la fenêtre est placée à côté de la barre avec sa vraie taille (sinon elle grandit par-dessus)
        if (i == 5) w.SetBig(true, Theme.Sz(880, 900));
        if (i == 6) w.SetBig(true, Theme.Sz(840, 805));
        PlaceTabWindow(w);
        w.FormClosed += (_, _) => { _tabWins.Remove(i); SyncFloatBar(); };
        w.VisibleChanged += (_, _) => SyncFloatBar(); // rangée dans la barre flottante ou ressortie
        _tabWins[i] = w;
        // taille de la grande vue fixée AVANT l'affichage : la fenêtre s'ouvre déjà à la bonne taille, sans saut
        if (i == 5) _metamobAvis.Activated();
        if (i == 6) { _ = _stuff.EnsureStartedAsync(); _stuff.Activated(); }
        w.Show();
        if (i == 3) { _ = _guides.EnsureStartedAsync(); _guides.Activated(); }
        if (i == 4) { _guides.FlushProfile(); _ = _route.EnsureStartedAsync(); _route.Activated(); }
        if (i == 8) { _ = _boss.EnsureStartedAsync(); _boss.Activated(); }
        SyncFloatBar();
    }

    /// Fenêtre d'onglet à côté de la barre flottante ; s'il y en a déjà d'ouvertes (ou le hub), à la suite, plus loin de la barre.
    void PlaceTabWindow(TabWindow w)
    {
        var (to, dir) = _float != null && _float.Visible ? DockedPlace(w.Size) : (new Point(Left, Top), 1);
        var wa = Screen.FromPoint(to).WorkingArea;
        const int gap = 4;
        var used = _tabWins.Values.Select(x => x.Bounds).ToList();
        if (Visible && WindowState == FormWindowState.Normal && _dockedAt == Location) used.Add(Bounds); // le hub compte seulement s'il est collé à la barre
        // première place libre en s'éloignant de la barre : un trou laissé par une fenêtre fermée est réutilisé
        int x;
        if (dir >= 0)
        {
            x = to.X;
            foreach (var r in used.OrderBy(r => r.Left))
            {
                if (r.Right + gap <= x) continue;                // derrière la position cherchée
                if (x + w.Width + gap <= r.Left) break;          // ça rentre avant cette fenêtre
                x = Math.Max(x, r.Right + gap);
            }
        }
        else
        {
            int xr = to.X + w.Width;
            foreach (var r in used.OrderByDescending(r => r.Right))
            {
                if (r.Left - gap >= xr) continue;
                if (xr - w.Width - gap >= r.Right) break;
                xr = Math.Min(xr, r.Left - gap);
            }
            x = xr - w.Width;
        }
        x = Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - w.Width)); // au bout de l'écran : les fenêtres se chevauchent plutôt que de sortir
        int y = Math.Clamp(to.Y, wa.Top, Math.Max(wa.Top, wa.Bottom - w.Height));
        // plus de place : les fenêtres se décalent en cascade au lieu de se superposer exactement
        while (used.Any(r => Math.Abs(r.X - x) < 20 && Math.Abs(r.Y - y) < 20) && (x < wa.Right - w.Width || y < wa.Bottom - w.Height))
        { x = Math.Min(x + 36, Math.Max(wa.Left, wa.Right - w.Width)); y = Math.Min(y + 36, Math.Max(wa.Top, wa.Bottom - w.Height)); }
        w.Location = new Point(x, y);
    }

    void OnFloatPicked(int i)
    {
        if (_cfg.FloatBarWindows && TabWindowTarget(i) is { } t) { ToggleTabWindow(i, t.panel, t.label); return; }
        // au-dessus du jeu (TopMost), le hub est visible même quand le jeu a le focus : un re-clic le ferme quand même
        bool front = Visible && WindowState != FormWindowState.Minimized && (TopMost || Native.GetForegroundWindow() == Handle);
        if (front && _side.Selected == i) { _slide.Stop(); WindowState = FormWindowState.Minimized; return; } // réduit, pas masqué : l'icône reste dans la barre des tâches
        if (_side.Selected != i) _side.Selected = i;
        BringUp(front);
    }

    /// Affiche le hub au premier plan ; avec la barre flottante, collé contre elle (jamais par-dessus).
    void BringUp(bool front = false)
    {
        if (!front && _float != null && _float.Visible)
        {
            // le hub « sort » de la barre : collé à son côté, glissement court vers l'extérieur
            if (Visible && WindowState == FormWindowState.Minimized)
            {
                // réduit : restauré directement à sa place collée à la barre (sinon il se réaffichait encore réduit)
                var size = RestoreBounds.Size;
                var (to, _) = DockedPlace(size);
                _dockedAt = to;
                RestoreTo(new Rectangle(to, size));
                if (WindowState == FormWindowState.Normal && Location != to) Location = to; // SetWindowPlacement peut se tromper d'écran / d'échelle : on force la place collée
            }
            else
            {
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                var (to, dir) = DockedPlace(Size);
                _dockedAt = to;
                SlideTo(to, dir, wasVisible: Visible);
            }
        }
        else
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        }
        Activate();
        Native.SetForegroundWindow(Handle);
        SyncFloatBar();
    }

    // ---------- Hub collé à la barre flottante ----------

    /// Place du hub contre la barre : à droite si la barre est sur la moitié gauche de l'écran, sinon à gauche ;
    /// haut aligné sur la barre, sans sortir de l'écran. dir = sens du glissement (+1 vers la droite).
    (Point to, int dir) DockedPlace(Size sz)
    {
        var bar = _float!.BodyBounds;
        var wa = Screen.FromRectangle(bar).WorkingArea;
        // fenêtre sans bordure : ses limites sont exactement celles qu'on voit (pas de marge invisible à compenser)
        const int gap = 4;
        bool right = bar.Left + bar.Width / 2 < wa.Left + wa.Width / 2;
        int x = right ? bar.Right + gap : bar.Left - gap - sz.Width;
        x = Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - sz.Width));   // jamais hors de l'écran
        int y = Math.Clamp(bar.Top, wa.Top, Math.Max(wa.Top, wa.Bottom - sz.Height));
        return (new Point(x, y), right ? 1 : -1);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct WINDOWPLACEMENT { public int length, flags, showCmd; public Point minPos, maxPos; public int left, top, right, bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);

    /// Restaure la fenêtre réduite directement à l'emplacement voulu (coordonnées « zone de travail » de Windows).
    void RestoreTo(Rectangle r)
    {
        var wp = new WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf<WINDOWPLACEMENT>() };
        GetWindowPlacement(Handle, ref wp);
        var prim = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        int ox = prim.WorkingArea.Left - prim.Bounds.Left, oy = prim.WorkingArea.Top - prim.Bounds.Top;
        wp.left = r.Left - ox; wp.top = r.Top - oy; wp.right = r.Right - ox; wp.bottom = r.Bottom - oy;
        wp.showCmd = 9; // SW_RESTORE
        wp.flags = 0;
        SetWindowPlacement(Handle, ref wp);
    }

    readonly System.Windows.Forms.Timer _slide = new() { Interval = 10 };
    EventHandler? _slideTick;
    Point? _dockedAt; // dernière place collée à la barre (le hub ne suit la barre que s'il y est encore)
    void SlideTo(Point to, int dir, bool wasVisible)
    {
        _slide.Stop();
        StartPosition = FormStartPosition.Manual; // sinon le premier affichage recentre la fenêtre
        const int dist = 36, steps = 6;
        var from = new Point(to.X - dir * dist, to.Y);
        Location = wasVisible && Math.Abs(Left - to.X) < 2 && Math.Abs(Top - to.Y) < 2 ? to : from;
        if (!Visible) Show();
        if (Location == to) return;
        int k = 0;
        if (_slideTick != null) _slide.Tick -= _slideTick;
        _slideTick = (_, _) =>
        {
            k++;
            double p = 1 - Math.Pow(1 - (double)k / steps, 3); // ralenti en fin de course
            Location = new Point(from.X + (int)Math.Round((to.X - from.X) * p), to.Y);
            if (k >= steps) { _slide.Stop(); Location = to; }
        };
        _slide.Tick += _slideTick;
        _slide.Start();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Padding = WindowState == FormWindowState.Maximized ? Padding.Empty : new Padding(Grip);
        _nav.PerformLayout(); // icône agrandir / restaurer
        SyncFloatBar();
        Invalidate();
    }

    /// Contour fin couleur d'accent autour de la fenêtre (comme la maquette). Même tracé que le cadre lissé :
    /// dans les coins, découpés par la région, c'est le trait du cadre qui prend le relais.
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (WindowState == FormWindowState.Maximized || _resizing != Edge.None) return;
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var path = Theme.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), (Theme.Win11 ? Theme.Px(8) : RoundFrame.Radius) - .5f); // Windows 11 : coins natifs de 8 px, le contour doit les suivre
        using var pen = new Pen(Theme.Outline, 1f);
        e.Graphics.DrawPath(pen, path);
    }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); SyncFloatBar(); if (Visible && IsHandleCreated) RefreshView(); }

    // ---------- Fermeture : la croix quitte LuSoft (pour le garder ouvert : le réduire) ----------

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _guides.FlushProfile(); // progression des guides en attente d'écriture
        _float?.Close();
        _float?.Dispose();
        _hooks.Dispose();
        _core.Dispose();
        base.OnFormClosing(e);
    }
}
