namespace DofusTurnFocus.Hub;

// Hub : tourne sur le PC principal (celui où tu joues, avec Moonlight).
// Gère les raccourcis, la roue et le focus des fenêtres (Dofus local ou Moonlight).
// Il ne fait que changer la fenêtre active : il n'envoie jamais de touche ni de clic au jeu.

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Updater.FinishPendingUpdate(args);
        using var mutex = new Mutex(true, "DofusTurnFocus.Hub", out bool first);
        if (!first)
        {
            MessageBox.Show("Le hub est déjà lancé (voir la barre des tâches).", "LuSoft");
            return;
        }
        ApplicationConfiguration.Initialize();
        if (Updater.RunAtStartup("LuSoft-Hub")) return; // nouvelle version lancée
        var look = HubConfig.Load();
        Theme.SetLook(look.PageZoom, look.GuideZoom, look.Relief, look.GuideFooter);
        Theme.Apply(look.Theme); // avant de créer les contrôles : ils prennent les couleurs du thème
        Application.Run(new MainForm());
    }
}
