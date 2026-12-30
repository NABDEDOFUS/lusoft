using DofusTurnFocus;
using DofusTurnFocus.Hub;

static class Program
{
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();
        Updater.FinishPendingUpdate(args);
        // un seul hub : deux écriraient les mêmes réglages et se prendraient le script KWin. Le verrou tombe avec le processus.
        FileStream only;
        try { only = new FileStream(Path.Combine(AppPaths.Dir, "hub.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { Console.WriteLine("LuSoft est déjà lancé."); KWinLink.ShowRunning(); return 0; }
        using var keep = only;
        // GirCore : chaque bibliothèque native doit être déclarée avant son premier usage
        GObject.Module.Initialize(); GLib.Module.Initialize(); Gio.Module.Initialize(); Gdk.Module.Initialize();
        Gtk.Module.Initialize(); JavaScriptCore.Module.Initialize(); Soup.Module.Initialize(); WebKit.Module.Initialize();
        return new HubApp().Run();
    }
}
