using DofusTurnFocus;
using DofusTurnFocus.Hub;

static class Program
{
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();
        Updater.FinishPendingUpdate(args);
        // GirCore : chaque bibliothèque native doit être déclarée avant son premier usage
        GObject.Module.Initialize(); GLib.Module.Initialize(); Gio.Module.Initialize(); Gdk.Module.Initialize();
        Gtk.Module.Initialize(); JavaScriptCore.Module.Initialize(); Soup.Module.Initialize(); WebKit.Module.Initialize();
        return new HubApp().Run(args);
    }
}
