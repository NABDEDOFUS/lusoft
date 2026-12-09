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
        TextRenderer.DrawText(g, (_index + 1).ToString(), Theme.DisplayFont(12), new Rectangle(4, 0, 22, Height), Theme.GoldDark,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        // tête de classe dans un médaillon
        var medal = new Rectangle(38, (Height - 48) / 2, 48, 48);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Theme.Input)) g.FillEllipse(bg, medal);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        // la tête est coupée au rond du médaillon, puis l'anneau est tracé par-dessus
        using (var clipPath = new System.Drawing.Drawing2D.GraphicsPath())
        {
            clipPath.AddEllipse(RectangleF.Inflate(medal, -1, -1));
            var old = g.Clip;
            g.SetClip(clipPath, System.Drawing.Drawing2D.CombineMode.Intersect);
            g.DrawImage(ClassIcons.Get(_acc.Class, 44, _acc.Name), medal.X + 2, medal.Y + 2, 44, 44);
            g.Clip = old;
        }
        using (var ring = new Pen(Theme.Border, 2)) g.DrawEllipse(ring, medal);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.Default;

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
    readonly bool _moonlightOk, _paired;
    public readonly WoodButton AssignButton, PresetsButton, PairButton;

    public AgentCard(AgentState agent, bool moonlightOk, bool paired)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _agent = agent; _moonlightOk = moonlightOk; _paired = paired;
        Height = 104;
        Margin = new Padding(0, 0, 0, 8);
        BackColor = Theme.Bg;
        AssignButton = new WoodButton { Text = "Associer Moonlight", Icon = Picto.Link, Size = new Size(170, 30), Font = Theme.DisplayFont(10) };
        // dispositions d'interface Dofus de ce PC copiées sur le PC distant
        PresetsButton = new WoodButton { Text = "Copier interfaces", Icon = Picto.Menu, Size = new Size(170, 30), Font = Theme.DisplayFont(10) };
        // appairage : échanges signés, copier-coller et interfaces chiffrés
        PairButton = new WoodButton { Text = paired ? "Réappairer" : "Appairer", Icon = Picto.Link, Size = new Size(130, 30), Font = Theme.DisplayFont(10), Highlight = !paired };
        Controls.Add(AssignButton);
        Controls.Add(PresetsButton);
        Controls.Add(PairButton);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (AssignButton == null || PresetsButton == null || PairButton == null) { base.OnLayout(e); return; } // appelé pendant le constructeur
        AssignButton.Location = new Point(Width - AssignButton.Width - 14, Height - AssignButton.Height - 12);
        PresetsButton.Location = new Point(Width - PresetsButton.Width - 14, 12);
        PairButton.Location = new Point(AssignButton.Left - PairButton.Width - 8, AssignButton.Top);
        base.OnLayout(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Theme.PaintCard(g, ClientRectangle, Theme.Card);

        Pictos.Draw(g, Picto.Monitor, new RectangleF(16, 14, 30, 30), Theme.Gold);
        const TextFormatFlags clip = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        int beside = Math.Max(20, PairButton.Left - 26), top = Math.Max(20, PresetsButton.Left - 80);
        TextRenderer.DrawText(g, _agent.Pc, Theme.DisplayFont(14), new Rectangle(56, 12, Math.Max(20, PresetsButton.Left - 66), 24), Theme.Text, clip);

        bool online = _agent.Online;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var dot = new SolidBrush(online ? Theme.Green : Theme.Red)) g.FillEllipse(dot, 57, 41, 8, 8);
        var sub = Theme.BodyFont(8.5f);
        string st = (online ? "Connecté" : "Hors ligne") + $"  ·  {_agent.Endpoint.Address}  ·  ";
        TextRenderer.DrawText(g, st, sub, new Rectangle(70, 37, top, 18), Theme.SubText, clip);
        int px = 70 + TextRenderer.MeasureText(g, st, sub, Size.Empty, TextFormatFlags.NoPadding).Width;
        if (px < 70 + top - 20)
            TextRenderer.DrawText(g, _paired ? "Appairé" : "Non appairé", sub, new Rectangle(px, 37, 70 + top - px, 18), _paired ? Theme.Green : Theme.Gold, clip);

        string chars = _agent.Chars.Count > 0 ? string.Join(", ", _agent.Chars.Select(c => c.Name)) : "aucun personnage";
        TextRenderer.DrawText(g, chars, sub, new Rectangle(16, 60, Width - 30, 18), Theme.Text, clip);
        TextRenderer.DrawText(g, _moonlightOk ? "Moonlight OK" : "Moonlight non associée", sub, new Rectangle(16, 78, beside, 18),
            _moonlightOk ? Theme.Green : Theme.Red, clip);
    }
}

/// Fenêtre du code d'appairage : le code à taper sur le PC distant, valable 2 minutes.
public sealed class PairForm : Form
{
    readonly Label _code = new() { Dock = DockStyle.Top, Height = 70, TextAlign = ContentAlignment.MiddleCenter };
    readonly Label _info = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopCenter, Padding = new Padding(16, 4, 16, 0) };
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    readonly DateTime _until = DateTime.Now.AddMinutes(2);

    readonly string _pc;

    public PairForm(string code, string pc)
    {
        _pc = pc;
        Text = "Appairer " + pc;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(440, 230);
        BackColor = Theme.Bg;
        _code.Text = code[..3] + " " + code[3..];
        _code.Font = Theme.DisplayFont(30);
        _code.ForeColor = Theme.Gold;
        _info.Font = Theme.BodyFont(9.5f);
        _info.ForeColor = Theme.Text;
        var close = new WoodButton { Text = "Annuler", Size = new Size(120, 32), Font = Theme.DisplayFont(10), Anchor = AnchorStyles.Bottom };
        close.Location = new Point((ClientSize.Width - close.Width) / 2, ClientSize.Height - close.Height - 14);
        close.Click += (_, _) => Close();
        Controls.Add(close);
        Controls.Add(_info);
        Controls.Add(_code);
        _tick.Tick += (_, _) => Refresh2();
        _tick.Start();
        Refresh2();
        FormClosed += (_, _) => _tick.Dispose();
    }

    void Refresh2()
    {
        int left = (int)Math.Ceiling((_until - DateTime.Now).TotalSeconds);
        if (left <= 0) { Close(); return; }
        _info.Text = $"Sur {_pc} : clic droit sur l'icône de LuSoft-Agent → « Appairer avec le hub... », puis tape ce code.\n\n" +
                     $"Valable encore {left / 60}:{left % 60:00}. Une fois appairés, les échanges sont signés et le copier-coller et les interfaces sont chiffrés.";
    }

    /// Appairage réussi : affiche la confirmation puis se ferme.
    public void Done()
    {
        _tick.Stop();
        _code.Text = "✓";
        _code.ForeColor = Theme.Green;
        _info.Text = "Appairage réussi.";
        var t = new System.Windows.Forms.Timer { Interval = 1200 };
        t.Tick += (_, _) => { t.Dispose(); Close(); };
        t.Start();
    }
}

/// Liste en carte dépliée sous le bandeau Profil : une ligne par élément, case à cocher (ou pastille de choix
/// si Radio), pastille d'état facultative, détail en gris, croix à droite pour retirer l'élément.
/// Sert aux persos rattachés au profil et à la liste des profils.
public sealed class CharList : Control
{
    public sealed record Row(string Name, string Sub, bool On, bool Removable, Color? Dot = null, bool Warn = false, bool Renamable = false, bool? Female = null);

    public bool Radio { get; init; }
    public string Hint { get; init; } = "";
    public string Empty { get; init; } = "";

    const int Inset = 6, Head = 40, RowH = 36, PadX = 14;
    List<Row> _rows = new();
    string _title = "";
    int _hover = -1;
    bool _hoverCross, _hoverPen, _hoverSex;

    public event Action<string, bool>? Toggled;
    public event Action<string>? Removed;
    public event Action<string>? Rename;
    public event Action<string>? SexToggled;

    public CharList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        Margin = new Padding(0, 0, 0, 10);
    }

    public void SetRows(string title, List<Row> rows)
    {
        _title = title; _rows = rows; _hover = -1;
        Height = Inset * 2 + Head + Math.Max(1, rows.Count) * RowH + 8;
        Invalidate();
    }

    Rectangle RowRect(int i) => new(Inset + 8, Inset + Head + i * RowH, Width - Inset * 2 - 16, RowH - 2);
    Rectangle CrossRect(int i) { var r = RowRect(i); return new Rectangle(r.Right - 30, r.Y + (r.Height - 22) / 2, 22, 22); }
    Rectangle PenRect(int i) { var c = CrossRect(i); return new Rectangle(c.X - 28, c.Y, 22, 22); }

    // bouton homme / femme : toujours dans la même colonne, à gauche de la place de la croix (et du crayon)
    Rectangle SexRect(int i) { var c = CrossRect(i); int x = c.X - 32 - (_rows[i].Renamable ? 28 : 0); return new Rectangle(x, c.Y, 26, 22); }

    (int row, bool cross, bool pen, bool sex) HitTest(Point p)
    {
        for (int i = 0; i < _rows.Count; i++)
            if (RowRect(i).Contains(p))
                return (i, _rows[i].Removable && CrossRect(i).Contains(p), _rows[i].Renamable && PenRect(i).Contains(p),
                        _rows[i].Female != null && SexRect(i).Contains(p));
        return (-1, false, false, false);
    }

    void SetHover(Point p)
    {
        var (h, cross, pen, sex) = HitTest(p);
        if (h != _hover || cross != _hoverCross || pen != _hoverPen || sex != _hoverSex)
        { _hover = h; _hoverCross = cross; _hoverPen = pen; _hoverSex = sex; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseMove(MouseEventArgs e) => SetHover(e.Location);

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; _hoverCross = _hoverPen = _hoverSex = false; Invalidate(); base.OnMouseLeave(e); }

    // La ligne visée est recalculée au clic (la liste est redessinée après chaque clic : sans ça, un second clic
    // sans bouger la souris ne faisait rien). Double-clic Windows gardé : un rebond de souris ne compte pas deux fois.
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var (i, cross, pen, sex) = HitTest(e.Location);
        if (i < 0) return;
        var row = _rows[i];
        if (cross) Removed?.Invoke(row.Name);
        else if (pen) Rename?.Invoke(row.Name);
        else if (sex) SexToggled?.Invoke(row.Name);
        else Toggled?.Invoke(row.Name, !row.On);
        if (!IsDisposed) SetHover(PointToClient(Cursor.Position));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Theme.PaintCard(g, ClientRectangle, Theme.Card);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        const TextFormatFlags one = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;

        int x = Inset + PadX, w = Width - Inset * 2 - PadX * 2;
        string hint = Hint;
        var hf = Theme.BodyFont(8.5f);
        int hw = hint.Length > 0 ? TextRenderer.MeasureText(hint, hf).Width : 0;
        TextRenderer.DrawText(g, _title, Theme.BodyFont(9.5f, FontStyle.Bold), new Rectangle(x, Inset + 6, Math.Max(20, w - hw - 12), Head - 10), Theme.Text, one);
        if (hw > 0) TextRenderer.DrawText(g, hint, hf, new Rectangle(x + w - hw, Inset + 6, hw, Head - 10), Theme.SubText, one);
        using (var sep = new Pen(Color.FromArgb(Theme.Light ? 28 : 40, Theme.Light ? Color.Black : Color.White)))
            g.DrawLine(sep, x, Inset + Head - 2, x + w, Inset + Head - 2);

        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, Empty, hf, RowRect(0), Theme.SubText, one | TextFormatFlags.HorizontalCenter);
            return;
        }
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var r = RowRect(i);
            if (i == _hover)
                using (var hp = Theme.Rounded(r, 10)) using (var hb = new SolidBrush(Theme.Input)) g.FillPath(hb, hp);

            // case à cocher arrondie
            var box = new RectangleF(r.X + 8, r.Y + (r.Height - 18) / 2f, 18, 18);
            if (Radio)
            {
                using (var rb = new SolidBrush(Theme.Input)) g.FillEllipse(rb, box);
                using (var rp = new Pen(row.On || i == _hover ? Theme.Gold : Theme.BorderLight, 1.4f)) g.DrawEllipse(rp, box);
                if (row.On) { using var db = new SolidBrush(Theme.Gold); g.FillEllipse(db, RectangleF.Inflate(box, -4.5f, -4.5f)); }
            }
            else using (var bp = Theme.Rounded(box, 5))
            {
                if (row.On) { using var fb = new SolidBrush(Theme.Gold); g.FillPath(fb, bp); }
                else { using var bb = new SolidBrush(Theme.Input); g.FillPath(bb, bp); using var pen = new Pen(i == _hover ? Theme.Gold : Theme.BorderLight, 1.4f); g.DrawPath(pen, bp); }
            }
            if (row.On && !Radio)
            {
                using var ck = new Pen(Theme.OnAccent, 2f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
                g.DrawLines(ck, new[] { new PointF(box.X + 4.5f, box.Y + 9.5f), new PointF(box.X + 7.8f, box.Y + 12.8f), new PointF(box.X + 13.5f, box.Y + 5.8f) });
            }

            // pastille d'état, nom, puis classe · PC (ou hors ligne)
            int tx = (int)box.Right + 12;
            if (row.Dot is { } dc) { using (var dot = new SolidBrush(dc)) g.FillEllipse(dot, tx, r.Y + r.Height / 2 - 4, 8, 8); tx += 16; }
            int end = row.Female != null ? SexRect(i).X - 8 : row.Renamable ? PenRect(i).X - 8 : row.Removable ? CrossRect(i).X - 8 : r.Right - 10;
            var nf = Theme.DisplayFont(11);
            int nw = Math.Min(TextRenderer.MeasureText(row.Name, nf).Width, Math.Max(20, end - tx));
            TextRenderer.DrawText(g, row.Name, nf, new Rectangle(tx, r.Y, nw, r.Height), row.On ? Theme.Text : Theme.Text, one);
            if (end - tx - nw > 30)
                TextRenderer.DrawText(g, "·  " + row.Sub, hf, new Rectangle(tx + nw + 8, r.Y, end - tx - nw - 8, r.Height), row.Warn ? Theme.Red : Theme.SubText, one);

            if (row.Female is bool fem)
            {
                // pastille ♂ / ♀ : bleu pour un homme, rose pour une femme ; plus vive au survol
                var sr = SexRect(i);
                bool hot = i == _hover && _hoverSex;
                Color tint = fem ? Color.FromArgb(222, 104, 160) : Color.FromArgb(86, 148, 222);
                using (var sp = Theme.Rounded(sr, 8))
                {
                    using (var sb = new SolidBrush(Color.FromArgb(hot ? 70 : 38, tint))) g.FillPath(sb, sp);
                    using (var spen = new Pen(Color.FromArgb(hot ? 230 : 140, tint), 1.2f)) g.DrawPath(spen, sp);
                }
                using var sf = new Font("Segoe UI Symbol", 10.5f, FontStyle.Bold, GraphicsUnit.Point);
                TextRenderer.DrawText(g, fem ? "♀" : "♂", sf, sr, tint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            if (row.Renamable)
                Pictos.Draw(g, Picto.Pencil, RectangleF.Inflate(PenRect(i), -3, -3), i == _hover && _hoverPen ? Theme.Gold : Theme.SubText);
            if (row.Removable)
                Pictos.Draw(g, Picto.Cross, RectangleF.Inflate(CrossRect(i), -3, -3), i == _hover && _hoverCross || row.Warn ? Theme.Red : Theme.SubText);
        }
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
