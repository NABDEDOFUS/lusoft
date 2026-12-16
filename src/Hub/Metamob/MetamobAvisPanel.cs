using System.Drawing.Drawing2D;

namespace DofusTurnFocus.Hub;

/// Un seul onglet de la barre pour Metamob et les avis de recherche : deux sous-onglets en haut.
/// Le sous-onglet Avis agrandit la fenêtre comme Stuff ; Metamob reste à la taille normale.
public sealed class MetamobAvisPanel : Panel
{
    readonly MetamobPanel _metamob;
    readonly ScrapPanel _avis;
    readonly SubTabs _tabs;

    /// Le sous-onglet affiché a changé (la barre d'outils suit).
    public event Action? Changed;

    public MetamobAvisPanel(MetamobPanel metamob, ScrapPanel avis)
    {
        _metamob = metamob;
        _avis = avis;
        Dock = DockStyle.Fill;
        metamob.Dock = DockStyle.Fill;
        avis.Dock = DockStyle.Fill;
        _tabs = new SubTabs("Metamob", "Avis de recherche") { Dock = DockStyle.Top, Height = Theme.Px(38) };
        _tabs.Picked += Show;
        // le contenu d'abord, la barre ensuite : elle se pose en haut
        Controls.Add(metamob);
        Controls.Add(avis);
        Controls.Add(_tabs);
        avis.Visible = false; // sous-onglet Metamob choisi, sans démarrer sa page : elle démarre à l'ouverture (ou au lancement si une clé API est renseignée)
    }

    /// Barre d'outils du sous-onglet affiché (Metamob a son bouton de rechargement).
    public Control Toolbar => _tabs.Selected == 0 ? _metamob.Toolbar : _avis.Toolbar;

    /// L'onglet de la barre vient d'être affiché : le sous-onglet courant reprend son affichage.
    public void Activated() => Show(_tabs.Selected);

    /// Agrandissement comme Stuff (true) ou taille normale (false), pour les deux sous-onglets.
    public event Action<bool>? BigChanged;

    /// Quitte l'onglet : la fenêtre reprend sa taille normale.
    public void Deactivated()
    {
        _avis.Deactivated();
        BigChanged?.Invoke(false);
    }

    void Show(int i)
    {
        _tabs.Selected = i;
        _metamob.Visible = i == 0;
        _avis.Visible = i == 1;
        if (i == 0)
        {
            _ = _metamob.EnsureStartedAsync();
            _metamob.Activated();
            _avis.Deactivated();
        }
        else
        {
            _ = _avis.EnsureStartedAsync();
            _avis.Activated(); // fenêtre agrandie comme Stuff
        }
        BigChanged?.Invoke(true); // Metamob et Avis : même taille que Stuff
        Changed?.Invoke();
    }

    /// Deux sous-onglets texte, le choisi souligné en or.
    sealed class SubTabs : Control
    {
        readonly string[] _labels;
        int _selected;

        public event Action<int>? Picked;

        public SubTabs(params string[] labels)
        {
            _labels = labels;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Theme.Changed += Repaint;
            Disposed += (_, _) => Theme.Changed -= Repaint;
        }

        public int Selected
        {
            get => _selected;
            set { _selected = value; Invalidate(); }
        }

        void Repaint() => Invalidate();

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = Math.Clamp((int)(e.X / (Width / (float)_labels.Length)), 0, _labels.Length - 1);
            if (i != _selected) { _selected = i; Invalidate(); Picked?.Invoke(i); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            float w = Width / (float)_labels.Length;
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            for (int i = 0; i < _labels.Length; i++)
            {
                var r = new RectangleF(i * w, 0, w, Height);
                bool on = i == _selected;
                using var br = new SolidBrush(on ? Theme.Gold : Theme.SubText);
                g.DrawString(_labels[i], on ? Theme.DisplayFont(11f) : Theme.BodyFont(10.5f), br, r, sf);
                if (on) g.FillRectangle(br, r.X + Theme.Px(24), Height - Theme.Px(3), r.Width - Theme.Px(48), Theme.Px(3));
            }
        }
    }
}
