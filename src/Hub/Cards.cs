namespace DofusTurnFocus.Hub;

/// Carte d'un compte : numéro, tête de classe, pseudo, classe · PC, étoile de chef, flèches d'ordre.
public sealed class AccountCard : Control
{
    readonly Account _acc;
    readonly int _index;
    readonly bool _leader, _first, _last;
    Rectangle _star, _up, _down;
    string _hover = "";

    public event Action? LeaderClicked;
    public event Action<int>? MoveClicked;

    public AccountCard(Account acc, int index, bool leader, bool first, bool last)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _acc = acc; _index = index; _leader = leader; _first = first; _last = last;
        Height = 66;
        Margin = new Padding(0, 0, 0, 8);
        BackColor = Theme.Bg;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        string h = _star.Contains(e.Location) ? "star" : _up.Contains(e.Location) && !_first ? "up" : _down.Contains(e.Location) && !_last ? "down" : "";
        if (h != _hover) { _hover = h; Cursor = h.Length > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = ""; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (_star.Contains(e.Location)) LeaderClicked?.Invoke();
        else if (_up.Contains(e.Location) && !_first) MoveClicked?.Invoke(-1);
        else if (_down.Contains(e.Location) && !_last) MoveClicked?.Invoke(+1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Theme.PaintCard(g, ClientRectangle, Theme.Card);

        // numéro d'initiative
        TextRenderer.DrawText(g, (_index + 1).ToString(), Theme.DisplayFont(16), new Rectangle(8, 0, 26, Height), Theme.GoldDark,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        // tête de classe dans un médaillon
        var medal = new Rectangle(38, (Height - 48) / 2, 48, 48);
        using (var bg = new SolidBrush(Theme.Input)) g.FillEllipse(bg, medal);
        using (var ring = new Pen(Theme.Border, 2)) g.DrawEllipse(ring, medal);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.DrawImage(ClassIcons.Get(_acc.Class, 44), medal.X + 2, medal.Y + 2, 44, 44);

        // flèches et étoile, à droite
        int s = 22, right = Width - 14;
        _down = new Rectangle(right - s, (Height - s) / 2, s, s);
        _up = new Rectangle(_down.X - s - 6, _down.Y, s, s);
        _star = new Rectangle(_up.X - s - 18, _down.Y - 1, s + 2, s + 2);

        // pseudo + classe · PC (coupés par « … » avant l'étoile si la carte est étroite)
        int tx = medal.Right + 12, tw = Math.Max(20, _star.X - 14 - tx);
        const TextFormatFlags clip = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, _acc.Name, Theme.DisplayFont(15), new Rectangle(tx, 11, tw, 26), Theme.Text, clip);
        TextRenderer.DrawText(g, $"{_acc.Class}  ·  {_acc.Pc ?? "Ce PC"}", Theme.BodyFont(8.5f), new Rectangle(tx, 38, tw, 18), Theme.SubText, clip);

        Color arrow(string id, bool disabled) => disabled ? Theme.BorderLight : _hover == id ? Theme.Gold : Theme.GoldDark;
        Pictos.Draw(g, Picto.Up, _up, arrow("up", _first));
        Pictos.Draw(g, Picto.Down, _down, arrow("down", _last));
        Pictos.Draw(g, _leader ? Picto.Star : Picto.StarEmpty, _star, _leader || _hover == "star" ? Theme.Gold : Theme.SubText);
        if (_leader)
            TextRenderer.DrawText(g, "CHEF", Theme.BodyFont(7.5f), new Rectangle(_star.X - 10, _star.Bottom, _star.Width + 20, 14), Theme.Gold, TextFormatFlags.HorizontalCenter);
    }
}

/// Carte d'un PC distant : nom, état, IP, personnages, fenêtre Moonlight + bouton d'association.
public sealed class AgentCard : Control
{
    readonly AgentState _agent;
    readonly bool _moonlightOk;
    public readonly WoodButton AssignButton;

    public AgentCard(AgentState agent, bool moonlightOk)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _agent = agent; _moonlightOk = moonlightOk;
        Height = 104;
        Margin = new Padding(0, 0, 0, 8);
        BackColor = Theme.Bg;
        AssignButton = new WoodButton { Text = "Associer Moonlight", Icon = Picto.Link, Size = new Size(170, 30), Font = Theme.DisplayFont(10) };
        Controls.Add(AssignButton);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (AssignButton == null) { base.OnLayout(e); return; } // appelé pendant le constructeur
        AssignButton.Location = new Point(Width - AssignButton.Width - 14, Height - AssignButton.Height - 12);
        base.OnLayout(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Theme.PaintCard(g, ClientRectangle, Theme.Card);

        Pictos.Draw(g, Picto.Monitor, new RectangleF(16, 14, 30, 30), Theme.Gold);
        const TextFormatFlags clip = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        int full = Width - 70, beside = Math.Max(20, AssignButton.Left - 26);
        TextRenderer.DrawText(g, _agent.Pc, Theme.DisplayFont(14), new Rectangle(56, 12, full, 24), Theme.Text, clip);

        bool online = _agent.Online;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var dot = new SolidBrush(online ? Theme.Green : Theme.Red)) g.FillEllipse(dot, 57, 41, 8, 8);
        var sub = Theme.BodyFont(8.5f);
        TextRenderer.DrawText(g, (online ? "Connecté" : "Hors ligne") + $"  ·  {_agent.Endpoint.Address}", sub, new Rectangle(70, 37, Width - 84, 18), Theme.SubText, clip);

        string chars = _agent.Chars.Count > 0 ? string.Join(", ", _agent.Chars.Select(c => c.Name)) : "aucun personnage";
        TextRenderer.DrawText(g, chars, sub, new Rectangle(16, 60, Width - 30, 18), Theme.Text, clip);
        TextRenderer.DrawText(g, _moonlightOk ? "Moonlight OK" : "Moonlight non associée", sub, new Rectangle(16, 78, beside, 18),
            _moonlightOk ? Theme.Green : Theme.Red, clip);
    }
}

/// Champ texte façon maquette : fond arrondi en creux, texte sans bordure Windows, police de l'app.
public sealed class InputField : Control
{
    public readonly TextBox Box;
    const int Radius = 11, PadX = 11;

    public InputField(TextBox box)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Box = box;
        Box.BorderStyle = BorderStyle.None;
        Box.Anchor = AnchorStyles.None;
        Height = 32;
        Anchor = box.Anchor == AnchorStyles.None ? AnchorStyles.Left | AnchorStyles.Right : box.Anchor;
        Margin = new Padding(3, 2, 3, 2); // même marge que le champ PC distant : bords alignés
        Cursor = Cursors.IBeam;
        Controls.Add(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Theme.Changed += OnTheme;
    }

    void OnTheme() { Box.BackColor = Theme.Input; Box.ForeColor = Theme.Text; Invalidate(); }
    protected override void Dispose(bool disposing) { if (disposing) Theme.Changed -= OnTheme; base.Dispose(disposing); }

    public override string Text { get => Box.Text; set => Box.Text = value; }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Box.Focus(); Box.SelectionStart = Box.TextLength; }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Box == null) return;
        Box.SetBounds(PadX, (Height - Box.PreferredHeight) / 2 + 1, Math.Max(10, Width - PadX * 2), Box.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var r = new RectangleF(1, 1, Width - 2.5f, Height - 2.5f);
        using (var path = Theme.Rounded(r, Radius))
        {
            using var fill = new SolidBrush(Theme.Input);
            g.FillPath(fill, path);
            // creux : ombre intérieure en haut à gauche, reflet en bas à droite
            var clip = g.Clip; g.SetClip(path);
            for (int i = 1; i <= 3; i++)
            {
                using var sh = new Pen(Color.FromArgb((Theme.Light ? 22 : 60) / i, 0, 0, 0), 1.6f);
                using var p1 = Theme.Rounded(new RectangleF(r.X + i - 1, r.Y + i - 1, r.Width + 6, r.Height + 6), Radius);
                g.DrawPath(sh, p1);
            }
            g.Clip = clip;
            using var edge = new Pen(Box.Focused ? Color.FromArgb(150, Theme.Gold) : Color.FromArgb(Theme.Light ? 40 : 30, Theme.Light ? Color.Black : Color.White), Box.Focused ? 1.4f : 1f);
            g.DrawPath(edge, path);
        }
    }
}

/// Champ texte + flèche ouvrant la liste des PC enregistrés (remplace la ComboBox Windows, impossible à thémer).
public sealed class HostPicker : Control
{
    public readonly TextBox Box;
    readonly InputField _field;
    readonly WoodButton _arrow;
    readonly ContextMenuStrip _menu = new()
    {
        ShowImageMargin = false, BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.DisplayFont(10), Padding = new Padding(2, 4, 2, 4),
        Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors())
    };
    public List<RemoteTarget> Items { get; } = new();
    public event Action<RemoteTarget>? Picked;

    public HostPicker()
    {
        BackColor = Theme.Card;
        Height = 34;
        Box = MainForm.InputBox("ex : 100.x.x.x ou nom du PC");
        _field = new InputField(Box) { Anchor = AnchorStyles.None, Margin = Padding.Empty };
        _arrow = new WoodButton { Icon = Picto.Down, Size = new Size(30, 30) };
        _arrow.Click += (_, _) => ShowMenu();
        Controls.Add(_field);
        Controls.Add(_arrow);
    }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text
    {
        get => Box?.Text ?? "";
        set { if (Box != null) Box.Text = value; }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_arrow == null) return; // appelé pendant le constructeur
        _field.SetBounds(0, (Height - 32) / 2, Math.Max(40, Width - 36), 32);
        _arrow.SetBounds(Width - 31, (Height - 30) / 2, 30, 30);
    }

    void ShowMenu()
    {
        _menu.Items.Clear();
        _menu.BackColor = Theme.Input; // suit le thème choisi depuis
        foreach (var t in Items)
        {
            var item = new ToolStripMenuItem($"{t.Host}   ·   {t.App}") { ForeColor = Theme.Text, Font = Theme.DisplayFont(10), Padding = new Padding(4, 3, 4, 3) };
            item.Click += (_, _) => { Box.Text = t.Host; Picked?.Invoke(t); };
            _menu.Items.Add(item);
        }
        if (Items.Count == 0) _menu.Items.Add(new ToolStripMenuItem("Aucun PC enregistré") { Enabled = false });
        _menu.MinimumSize = new Size(Width, 0);
        _menu.Show(this, new Point(0, Height + 2));
    }

    internal sealed class DarkMenuColors : ProfessionalColorTable
    {
        static Color Hover => Theme.CardHover;
        public override Color ToolStripDropDownBackground => Theme.Input;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Theme.Border;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color ImageMarginGradientBegin => Theme.Input;
        public override Color ImageMarginGradientMiddle => Theme.Input;
        public override Color ImageMarginGradientEnd => Theme.Input;
        public override Color CheckBackground => Theme.CardHover;
        public override Color CheckSelectedBackground => Theme.CardHover;
        public override Color CheckPressedBackground => Theme.CardHover;
    }
}

/// Case à cocher (couleur d'accent).
public sealed class GoldCheck : Control
{
    bool _checked, _hover;
    public event Action? CheckedChanged;

    public GoldCheck(string text)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Text = text;
        Font = Theme.BodyFont(10);
        ForeColor = Theme.Text;
        BackColor = Theme.Bg;
        Height = 30;
        Cursor = Cursors.Hand;
    }

    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(); }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnMouseClick(MouseEventArgs e) => Checked = !Checked;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var box = new Rectangle(2, (Height - 20) / 2, 20, 20);
        using (var path = Theme.Rounded(box, 6))
        {
            using var fill = new SolidBrush(_checked ? Theme.Gold : Theme.Input);
            g.FillPath(fill, path);
            using var pen = new Pen(_checked || _hover ? Theme.Gold : Theme.BorderLight, 1.5f);
            g.DrawPath(pen, path);
        }
        if (_checked)
        {
            using var tick = new Pen(Theme.OnAccent, 2.4f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            g.DrawLines(tick, new[] { new Point(box.X + 5, box.Y + 10), new Point(box.X + 9, box.Y + 14), new Point(box.X + 15, box.Y + 6) });
        }
        TextRenderer.DrawText(g, Text, Font, new Point(box.Right + 10, (Height - Font.Height) / 2), ForeColor, TextFormatFlags.NoPadding);
    }
}
