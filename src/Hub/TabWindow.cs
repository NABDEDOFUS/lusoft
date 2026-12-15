namespace DofusTurnFocus.Hub;

/// <summary>Onglet du hub ouvert dans sa propre fenêtre (depuis la barre flottante) : le panneau est prêté à cette fenêtre,
/// puis rendu à sa page du hub quand elle se ferme.</summary>
sealed class TabWindow : Form
{
    readonly Control _content;
    readonly Control _home;

    public TabWindow(string title, Control content)
    {
        _content = content;
        _home = content.Parent ?? throw new InvalidOperationException("panneau sans page");
        Text = "LuSoft · " + title;
        Icon = AppIcon.Get();
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Size = Theme.Sz(520, 640);
        MinimumSize = Theme.Sz(380, 420);
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true; // comme le hub avec la barre flottante : visible au-dessus du jeu
        _home.Controls.Remove(content);
        content.Dock = DockStyle.Fill;
        Controls.Add(content);
        HandleCreated += (_, _) => Theme.TitleBar(this);
        FormClosing += (_, _) => { Controls.Remove(_content); _home.Controls.Add(_content); _content.Dock = DockStyle.Fill; };
    }
}
