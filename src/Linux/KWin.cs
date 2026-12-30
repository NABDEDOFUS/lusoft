using System.Diagnostics;
using System.Text.Json;
using Tmds.DBus.Protocol;

namespace DofusTurnFocus.Hub;

public record WinInfo(string Id, string Title, int Pid, bool Moonlight = false);

/// Lien avec KWin (Plasma 6, Wayland). Un script KWin (lusoft-kwin.js) liste les fenêtres Dofus et Moonlight, active celle qu'on lui indique
/// et relaie les raccourcis ; il parle au hub par D-Bus (service org.lusoft.Hub). Le hub ne touche jamais au jeu lui-même.
public sealed class KWinLink : IPathMethodHandler, IDisposable
{
    [System.Runtime.InteropServices.DllImport("libc")] static extern uint getuid();

    public const string Service = "org.lusoft.Hub", ObjectPath = "/org/lusoft/Hub", Plugin = "lusoft";

    public string Path => ObjectPath;
    public bool HandlesChildPaths => false;

    readonly object _lock = new();
    List<WinInfo> _windows = new();
    string _active = "";
    string _pending = "";
    DBusConnection? _conn;

    /// Fenêtres Dofus, Moonlight et fenêtre active : changent à chaque événement KWin.
    public event Action? Changed;
    /// Raccourci appuyé (prev, next, leader, radial, bar, guideNext…) : renvoie l'id de la fenêtre à activer, ou "".
    public Func<string, string>? OnShortcut;
    /// Position mémorisée de la barre flottante (« x,y » ou "") et déplacement fini.
    public Func<string>? BarPos;
    public Action<int, int>? BarMoved;
    /// Place mémorisée d'une fenêtre du hub (clé = titre) : « x,y,l,h » ou "" ; et sa mémorisation.
    public Func<string, string>? WinGet;
    public Action<string, string>? WinSaved;

    public List<WinInfo> Windows { get { lock (_lock) return _windows.Where(w => !w.Moonlight).ToList(); } }
    public List<WinInfo> Moonlights { get { lock (_lock) return _windows.Where(w => w.Moonlight).ToList(); } }
    public string Active { get { lock (_lock) return _active; } }

    Action<string>? _log;
    public async Task StartAsync(Action<string> log)
    {
        _log = log;
        string addr = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is { Length: > 0 } a ? a : $"unix:path=/run/user/{Environment.GetEnvironmentVariable("UID") ?? getuid().ToString()}/bus";
        _conn = new DBusConnection(addr);
        await _conn.ConnectAsync();
        
        _conn.AddMethodHandler(this);
        await _conn.RequestNameAsync(Service, RequestNameOptions.ReplaceExisting | RequestNameOptions.AllowReplacement);

        string dir = System.IO.Path.Combine(AppPaths.Dir, "kwin");
        Directory.CreateDirectory(dir);
        string file = System.IO.Path.Combine(dir, "lusoft-kwin.js");
        using (var s = typeof(KWinLink).Assembly.GetManifestResourceStream("lusoft-kwin.js")!)
        using (var f = File.Create(file)) s.CopyTo(f);

        // Un script resté chargé (arrêt brutal précédent) est remplacé : jamais deux copies.
        await Gdbus("/Scripting", "org.kde.kwin.Scripting.unloadScript", Plugin);
        string? r = await Gdbus("/Scripting", "org.kde.kwin.Scripting.loadScript", file, Plugin);
        var m = r == null ? null : System.Text.RegularExpressions.Regex.Match(r, @"\d+");
        if (m is not { Success: true }) { log("KWin : impossible de charger le script (KWin absent ou session non KDE)."); return; }
        await Gdbus("/Scripting/Script" + m.Value, "org.kde.kwin.Script.run");
        await RegisterShortcuts(log);
    }

    // ---------- raccourcis globaux : composant « LuSoft » de KGlobalAccel (visible dans Configuration du système → Raccourcis) ----------

    const string Component = "org.lusoft.Hub";
    Process? _monitor;

    async Task RegisterShortcuts(Action<string> log)
    {
        foreach (var (n, title, key) in Acts)
        {
            string id = ActionId(n, title), keys = key == 0 ? "@ai []" : $"[{key}]";
            await Gdbus("/kglobalaccel", "org.kde.KGlobalAccel.doRegister", id, dest: "org.kde.kglobalaccel");
            // défaut (8) puis présent (2) : une touche choisie par l'utilisateur, déjà enregistrée, reste prioritaire
            foreach (int flags in new[] { 8, 2 })
                if (await Gdbus("/kglobalaccel", "org.kde.KGlobalAccel.setShortcut", id, keys, dest: "org.kde.kglobalaccel", arg3: flags.ToString()) == null)
                { log("Raccourcis : kglobalaccel indisponible."); return; }
        }
        _registered = true;
        GuideKeys(_guideKeys);
        try
        {
            var psi = new ProcessStartInfo("dbus-monitor") { RedirectStandardOutput = true, UseShellExecute = false };
            psi.ArgumentList.Add("--session");
            psi.ArgumentList.Add("type='signal',interface='org.kde.kglobalaccel.Component',member='globalShortcutPressed'");
            _monitor = Process.Start(psi)!;
            _ = Task.Run(() =>
            {
                string? line;
                while ((line = _monitor.StandardOutput.ReadLine()) != null)
                {
                    // le signal porte (composant, action, horodatage) : les deux premières chaînes
                    if (!line.Contains($"\"{Component}\"")) continue;
                    string? act = _monitor.StandardOutput.ReadLine()?.Trim();
                    if (act == null || !act.StartsWith("string \"")) continue;
                    // sur le fil GTK, comme le reste : la liste des comptes et les réglages ne sont pas protégés entre fils
                    WebHost.Run(() => Activate(OnShortcut?.Invoke(act[8..^1]) ?? ""));
                }
            });
        }
        catch (Exception ex) { log("Raccourcis : " + ex.Message); }
    }

    static string ActionId(string name, string title) => $"['{Component}','{name}','LuSoft','{title}']";

    /// (action, libellé, touche par défaut : Meta | F1..F5 en codes Qt ; 0 = aucune, à choisir dans KDE)
    static readonly (string Name, string Title, int Key)[] Acts =
    {
        ("prev", "Compte précédent", 0x11000030), ("next", "Compte suivant", 0x11000031), ("leader", "Chef de groupe", 0x11000032),
        ("radial", "Roue", 0x11000033), ("bar", "Barre flottante", 0x11000034),
        ("guidePrev", "Guides : étape précédente", 0), ("guideNext", "Guides : étape suivante", 0), ("guideTravel", "Guides : copier la position (/travel)", 0),
    };

    /// Rend la touche aux autres applis ; KDE garde celle choisie pour la prochaine fois.
    static Task Release(string name, string title) => Gdbus("/kglobalaccel", "org.kde.KGlobalAccel.setInactive", ActionId(name, title), dest: "org.kde.kglobalaccel");

    bool _guideKeys, _registered;
    Task _guideTask = Task.CompletedTask;

    /// Guides affichés ou non : leurs raccourcis ne sont pris que quand ils servent, sinon la touche reste au jeu (comme sous Windows).
    public void GuideKeys(bool on)
    {
        _guideKeys = on;
        if (!_registered) return; // appliqué à la fin de l'enregistrement
        _guideTask = _guideTask.ContinueWith(async _ => // l'un après l'autre : l'état demandé en dernier gagne
        {
            foreach (var (n, title, _) in Acts.Where(a => a.Name.StartsWith("guide")))
                if (_guideKeys) await Gdbus("/kglobalaccel", "org.kde.KGlobalAccel.setShortcut", ActionId(n, title), "@ai []", dest: "org.kde.kglobalaccel", arg3: "2"); // « présent » : reprend la touche choisie
                else await Release(n, title);
        }).Unwrap();
    }

    /// L'option « barre au premier plan » vient de changer : le script relit le réglage.
    public void RefreshTop() => _ = Gdbus("/component/kwin", "org.kde.kglobalaccel.Component.invokeShortcut", "LuSoft-top", dest: "org.kde.kglobalaccel");

    /// La barre vient de se cacher ou de revenir : le script décale les fenêtres collées à elle.
    public void RefreshTuck() => _ = Gdbus("/component/kwin", "org.kde.kglobalaccel.Component.invokeShortcut", "LuSoft-tuck", dest: "org.kde.kglobalaccel");

    /// Demande à KWin d'activer cette fenêtre (via le raccourci interne « activate » du script).
    public void Activate(string id)
    {
        if (id.Length == 0) return;
        lock (_lock) _pending = id;
        _ = Gdbus("/component/kwin", "org.kde.kglobalaccel.Component.invokeShortcut", "LuSoft-activate", dest: "org.kde.kglobalaccel");
    }

    /// LuSoft relancé alors qu'il tourne déjà : le premier hub affiche sa fenêtre (jeton du lanceur : KWin la laisse passer devant).
    public static void ShowRunning() =>
        Gdbus(ObjectPath, Service + ".Shortcut", "show:" + Environment.GetEnvironmentVariable("XDG_ACTIVATION_TOKEN"), dest: Service).Wait(3000);

    static async Task<string?> Gdbus(string obj, string method, string? arg1 = null, string? arg2 = null, string dest = "org.kde.KWin", string? arg3 = null)
    {
        try
        {
            var psi = new ProcessStartInfo("gdbus") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in new[] { "call", "--session", "--dest", dest, "--object-path", obj, "--method", method }) psi.ArgumentList.Add(a);
            if (arg1 != null) psi.ArgumentList.Add(arg1);
            if (arg2 != null) psi.ArgumentList.Add(arg2);
            if (arg3 != null) psi.ArgumentList.Add(arg3);
            using var p = Process.Start(psi)!;
            string o = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? o : null;
        }
        catch { return null; }
    }

    // ---------- service D-Bus appelé par le script ----------

    public async ValueTask HandleMethodAsync(MethodContext ctx)
    {
        var req = ctx.Request;
        try
        {
            switch (req.MemberAsString)
            {
                case "Windows":
                    ApplyWindows(req.GetBodyReader().ReadString());
                    Reply(ctx, null);
                    break;
                case "Shortcut":
                {
                    string name = req.GetBodyReader().ReadString();
                    string id;
                    if (name == "wait") { await Task.Delay(150); id = ""; } // minuterie pour le script (KWin n'en a pas)
                    else if (name == "activate") { lock (_lock) { id = _pending; _pending = ""; } }
                    else if (name.StartsWith("dbg:")) { _log?.Invoke("kwin " + name[4..]); id = ""; }
                    else if (name.StartsWith("winget:")) id = WinGet?.Invoke(name[7..]) ?? "";
                    else if (name.StartsWith("winpos:") && name.IndexOf('|') is int bar && bar > 7) { WinSaved?.Invoke(name[7..bar], name[(bar + 1)..]); id = ""; }
                    else if (name == "barget") id = BarPos?.Invoke() ?? "";
                    else if (name.StartsWith("barpos:")) { var xy = name[7..].Split(','); if (xy.Length == 2 && int.TryParse(xy[0], out int bx) && int.TryParse(xy[1], out int by)) BarMoved?.Invoke(bx, by); id = ""; }
                    else id = OnShortcut?.Invoke(name) ?? "";
                    Reply(ctx, id);
                    break;
                }
                default:
                    ctx.ReplyUnknownMethodError();
                    break;
            }
        }
        catch (Exception ex) { ctx.ReplyError("org.lusoft.Error", ex.Message); }
    }

    static void Reply(MethodContext ctx, string? text)
    {
        using var w = ctx.CreateReplyWriter(text == null ? null : "s");
        if (text != null) w.WriteString(text);
        ctx.Reply(w.CreateMessage());
    }

    internal void ApplyWindows(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = root.GetProperty("windows").EnumerateArray()
            .Select(e => new WinInfo(e.GetProperty("id").GetString() ?? "", e.GetProperty("title").GetString() ?? "", e.TryGetProperty("pid", out var pid) && pid.TryGetInt32(out int n) ? n : 0, e.TryGetProperty("ml", out var ml) && ml.GetBoolean())).ToList();
        lock (_lock) { _windows = list; _active = root.GetProperty("active").GetString() ?? ""; }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        // à la fermeture, le script est déchargé et les touches sont rendues (KDE les garderait prises, muettes pour le jeu)
        bool release = _registered;
        _registered = false; // GuideKeys ne reprend plus rien
        try { Task.Run(async () => { await _guideTask; await Task.WhenAll((release ? Acts : []).Select(a => Release(a.Name, a.Title)).Append(Gdbus("/Scripting", "org.kde.kwin.Scripting.unloadScript", Plugin))); }).Wait(2000); } catch { } // Task.Run : attendu sur le fil GTK, il se bloquerait lui-même 2 s
        try { _monitor?.Kill(); } catch { }
        _conn?.Dispose();

    }
}
