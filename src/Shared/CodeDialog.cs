using System.Drawing.Drawing2D;

namespace DofusTurnFocus;

/// Petite fenêtre de saisie aux couleurs de l'app (code d'appairage, IP du hub) : remplace la boîte grise de Windows.
public sealed class CodeDialog : Form
{
    readonly UpdateForm.Look _l = UpdateForm.CurrentLook();
    readonly TextBox _box;

    public string Value => _box.Text.Trim();

    CodeDialog(string title, string text, string value, string ok, bool code, bool input = true)
    {
        Text = title;
        Icon = AppIcon.Get();
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        BackColor = _l.Card;
        ClientSize = new Size(420, 200);
        Padding = new Padding(1);

        var head = new Label { Text = title.Replace("LuSoft - ", ""), Font = new Font("Segoe UI Semibold", 12.5f), ForeColor = _l.Text, AutoSize = true, Location = new Point(22, 16) };
        var body = new Label { Text = text, Font = new Font("Segoe UI", 9.5f), ForeColor = _l.Sub, Location = new Point(22, 48), Size = new Size(376, 54) };
        _box = new TextBox
        {
            Text = value, BorderStyle = BorderStyle.FixedSingle, BackColor = _l.Track, ForeColor = _l.Text,
            Font = code ? new Font("Segoe UI Semibold", 16f) : new Font("Segoe UI", 11f),
            TextAlign = code ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            Location = new Point(22, 106), Width = 376, MaxLength = code ? 9 : 64,
        };
        var okB = Btn(ok, true, new Point(280, 152));
        var noB = Btn("Annuler", false, new Point(162, 152));
        okB.DialogResult = DialogResult.OK; noB.DialogResult = DialogResult.Cancel;
        AcceptButton = okB; CancelButton = noB;
        Controls.AddRange(new Control[] { head, body, _box, okB, noB });
        if (!input) // simple message : texte et OK
        {
            _box.Visible = noB.Visible = false;
            body.Height = TextRenderer.MeasureText(text, body.Font, new Size(body.Width, 0), TextFormatFlags.WordBreak).Height + 4; // hauteur du texte
            okB.Location = new Point(280, body.Bottom + 14);
            ClientSize = new Size(420, okB.Bottom + 18);
            CancelButton = okB;
        }

        // fenêtre sans bordure : on la déplace en la saisissant n'importe où hors des champs
        foreach (Control c in new Control[] { this, head, body })
            c.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); } };
    }

    Button Btn(string text, bool accent, Point at)
    {
        var b = new Button
        {
            Text = text, Location = at, Size = new Size(118, 32), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            Font = new Font("Segoe UI Semibold", 10f), BackColor = accent ? _l.Accent : _l.Track, ForeColor = accent ? _l.OnAccent : _l.Text,
        };
        b.FlatAppearance.BorderColor = accent ? _l.Accent : Color.FromArgb(_l.Light ? 70 : 90, _l.Accent);
        b.FlatAppearance.MouseOverBackColor = accent ? ControlPaint.Light(_l.Accent, .25f) : _l.Card;
        return b;
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); if (_box.Visible) { _box.Focus(); _box.SelectAll(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.None;
        using var pen = new Pen(Color.FromArgb(_l.Light ? 110 : 140, _l.Accent));
        e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    /// Texte saisi, ou null si la fenêtre a été fermée sans valider.
    public static string? Ask(string title, string text, string value = "", string ok = "Valider", bool code = false)
    {
        using var d = new CodeDialog(title, text, value, ok, code);
        return d.ShowDialog() == DialogResult.OK ? d.Value : null;
    }

    /// Message aux couleurs de LuSoft (à la place de la boîte Windows).
    public static void Notice(string text, string title = "LuSoft")
    {
        using var d = new CodeDialog(title, text, "", "OK", false, input: false);
        d.ShowDialog();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);
}
