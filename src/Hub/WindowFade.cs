namespace DofusTurnFocus.Hub;

/// Apparition en fondu d'une fenêtre (~180 ms) : elle part invisible et devient opaque à son affichage.
public static class WindowFade
{
    public static void Attach(Form f)
    {
        f.Opacity = 0;
        f.Shown += (_, _) =>
        {
            int i = 0;
            var t = new System.Windows.Forms.Timer { Interval = 15 };
            t.Tick += (_, _) =>
            {
                i++;
                f.Opacity = Math.Min(1, i / 12.0);
                if (i >= 12) { t.Stop(); t.Dispose(); }
            };
            t.Start();
        };
    }
}
