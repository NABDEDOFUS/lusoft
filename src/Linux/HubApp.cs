using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Le hub Linux : fenêtre GTK (barre latérale + onglets web), comptes, profils, options, mise à jour.
public sealed class HubApp
{
    readonly HubConfig _cfg = HubConfig.Load();
    readonly FileLog _log = new("linux.log");
    readonly LinuxCore _core;
    readonly Gtk.Application _app;
    Gtk.ApplicationWindow _win = null!;
    readonly Gtk.Stack _stack = Gtk.Stack.New();
    readonly MouseButtons _mouse = new();
    string? _mouseLearn;                 // action en attente d'un bouton (mode « Assigner »)
    string _mouseMsg = "";
    static readonly string[] MouseActions = { "prev", "next", "leader", "radial", "bar", "guidePrev", "guideNext", "guideTravel" };

    readonly GuidesPanel _guides;
    readonly BossPanel _boss;
    readonly RoutePanel _route;
    readonly MetamobPanel _metamob;
    readonly ToolsPanel _tools;
    readonly ScrapPanel _avis;
    readonly PagePanel _nav, _accounts, _options, _bar, _radial;
    Gtk.ApplicationWindow? _barWin, _radialWin;
    (Gdk.Device? Dev, uint Time, double X, double Y)? _barPress;
    static bool BarChars => WebHost.PrefBool("barChars") ?? true; // têtes des persos dans la barre flottante
    bool _hubMin;                        // hub masqué : pas encore ouvert, ou re-clic sur son onglet dans la barre
    readonly Dictionary<string, WebTabPanel> _tabs = new();
    string _active = "";
    string? _lastNamed;
    string _updateText = "", _updateOk = "";
    (int W, int H)? _sizeBeforeBig;      // taille normale pendant l'agrandissement (Stuff, Metamob, Avis)
    bool _toolsBig;

    public HubApp()
    {
        ApplyTheme();
        // avant les onglets : le profil actif est lu par GuidesPanel à sa création
        try { if (GanymedeImport.Run(new GuideStore(), _cfg) is { } msg) _log.Write(msg); } catch (Exception ex) { _log.Write("Ganymède : " + ex.Message); }
        _core = new LinuxCore(_cfg, _log);
        _app = Gtk.Application.New("org.lusoft.Hub", Gio.ApplicationFlags.NonUnique);

        _guides = new GuidesPanel(_cfg, _log);
        _route = new RoutePanel(_cfg, _log);
        _metamob = new MetamobPanel(_cfg, _log);
        _metamob.SyncState += o => _options?.Send(o); // _options est créé plus bas
        _mouse.Pressed += code => WebHost.Run(() => OnMouse(code));
        _tools = new ToolsPanel(_log);
        _tools.BigChanged += on => { _toolsBig = on; WebHost.Run(ApplyBig); };
        _avis = new ScrapPanel(_cfg, _log);
        _boss = new BossPanel(_cfg, _log);
        _nav = new PagePanel(_log, "nav.html", "Navigation", OnNav);
        _accounts = new PagePanel(_log, "accounts.html", "Comptes", OnAccounts);
        _options = new PagePanel(_log, "options.html", "Options", OnOptions);
        _bar = new PagePanel(_log, "bar.html", "Barre", OnFloat);
        _radial = new PagePanel(_log, "radial.html", "Roue", OnFloat);
        _core.UiShortcut += name => WebHost.Run(() => { if (name == "radial") ShowRadial(); else if (name == "bar") ToggleBar(!_cfg.FloatBar); else if (name.StartsWith("guide")) { if (GuidesShown) _guides.Command(name[5..].ToLowerInvariant()); } else if (name.StartsWith("show:")) { _hubMin = false; _win.SetStartupId(name[5..]); _win.Present(); } });
        _tabs["accounts"] = _accounts; _tabs["guides"] = _guides; _tabs["route"] = _route;
        _tabs["metamob"] = _metamob; _tabs["avis"] = _avis; _tabs["tools"] = _tools; _tabs["boss"] = _boss; _tabs["options"] = _options;

        _route.OpenGuide += id => { Select("guides"); _guides.OpenFromElsewhere(id); };
        _guides.OpenAccounts += () => Select("accounts");
        _guides.ProfileChosen += n => { if (n.Length > 0 && n != _guides.ActiveProfile) { _guides.UseProfile(n); OnProfileSwitched(null); } };
        _log.Line += line => { Console.WriteLine(line); _options.Send(new JsonObject { ["t"] = "log", ["line"] = line }); };
        _core.Changed += () => WebHost.Run(() => { PushAccounts(); PushRemote(); });
        WebTabPanel.Copied += _core.Remote.PushClip; // copie depuis un guide : prête aussi sur le PC distant
        _core.Kwin.BarPos = () => _cfg.FloatBarX is { } bx && _cfg.FloatBarY is { } by ? $"{bx},{by}" : "";
        _core.Kwin.WinGet = key => key == "barTop" ? (_cfg.FloatBarTopMost ? "1" : "0") : key == "barHidden" ? (_barHidden && BarFollow ? "1" : "0") : key == "-" ? (_cfg.FloatBar ? "bar" : "") : WebHost.PrefString("win." + key) ?? ""; // "-" : le hub demande si une barre va apparaître
        _core.Kwin.WinSaved = (key, geo) => WebHost.Run(() => WebHost.SetPref("win." + key, geo)); // appelés par D-Bus : réglages écrits sur le fil GTK seulement
        _core.Kwin.BarMoved = (x, y) => WebHost.Run(() => { _cfg.FloatBarX = x; _cfg.FloatBarY = y; _cfg.Save(); _barDrag = false; HideBarLater(500); });
        foreach (var (id, p) in _tabs)
            foreach (var b in p.Tools) b.Changed += () => WebHost.Run(PushNav);
        foreach (var p in new WebTabPanel[] { _nav, _bar, _radial }.Concat(_tabs.Values)) p.PageState += err => { if (err != null) _log.Write(err); };
    }

    public int Run()
    {
        _app.OnActivate += (_, _) => Activate();
        // rien de nos arguments pour GTK : il prend « --updated <pid> » pour un fichier à ouvrir et quitte (LuSoft ne se relançait pas après une mise à jour)
        return _app.RunWithSynchronizationContext(Array.Empty<string>());
    }

    void Activate()
    {
        try { Activate2(); } catch (Exception ex) { Console.WriteLine("ERREUR Activate : " + ex); throw; }
    }

    void Activate2()
    {
        Gtk.Window.SetDefaultIconName("lusoft"); // icône installée dans ~/.local/share/icons (voir org.lusoft.Hub.desktop)
        _win = Gtk.ApplicationWindow.New(_app);
        _win.SetTitle("LuSoft");
        _win.SetDecorated(false); // pas de barre de titre KDE (Meta+glisser pour déplacer)
        _win.OnNotify += (w, e) => { if (e.Pspec.GetName() == "is-active" && _win.IsActive) { _hubMin = false; if (_barWin != null) WebHost.Run(PushAccounts); } }; // rouvert depuis la barre des tâches
        // fenêtre : taille et état du dernier lancement
        int ww = int.TryParse(WebHost.PrefString("winW"), out var w0) ? w0 : 1180, wh = int.TryParse(WebHost.PrefString("winH"), out var h0) ? h0 : 780;
        if (_cfg.FloatBar) { ww = 440; wh = 640; } // avec la barre flottante : colonne étroite à côté du jeu, comme sous Windows
        _win.SetDefaultSize(Math.Clamp(ww, 360, 4000), Math.Clamp(wh, 300, 3000));
        if (WebHost.PrefBool("winMax") == true && !_cfg.FloatBar) _win.Maximize();
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        // la WebView garde sa plus grande largeur demandée : on la loge dans un conteneur de largeur fixe pour pouvoir re-réduire
        _navHost = Gtk.ScrolledWindow.New();
        _navHost.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Never);
        _navHost.SetPropagateNaturalWidth(false);
        _navHost.SetChild(_nav.Widget);
        _navHost.SetSizeRequest(_navCompact ? NavNarrow : NavWide, -1);
        _navHost.Hexpand = false;
        row.Append(_navHost);
        _stack.Hexpand = true;
        row.Append(_stack);
        foreach (var (id, p) in _tabs) _stack.AddNamed(p.Widget, id);
        _navHost.SetVisible(!_cfg.FloatBar);
        _win.SetChild(row);
        _win.OnCloseRequest += (_, _) => { SaveWindow(); foreach (var d in _detached.Values.ToList()) d.Close(); Shutdown(); _app.Quit(); return false; }; // Quit : la barre et la roue, même masquées, garderaient le processus en vie
        _hubMin = _cfg.FloatBar; // la barre flottante sert de menu : le hub attend qu'on l'ouvre depuis elle (ou en relançant LuSoft)
        if (!_hubMin) { Console.WriteLine("fenêtre présentée"); _win.Present(); }

        _ = _nav.EnsureStartedAsync();
        Select(!_hubMin && WebHost.PrefString("lastTab") is { } lt && _tabs.ContainsKey(lt) ? lt : "accounts"); // onglet du dernier lancement
        if (Environment.GetEnvironmentVariable("LUSOFT_NOKWIN") != "1") _ = StartCoreAsync();
        if (WebHost.PrefBool("mouseOn") == true) StartMouse();
        if (Environment.GetEnvironmentVariable("LUSOFT_SNAPSHOT") is { } snap && snap.Split('=', 2) is { Length: 2 } sp && _tabs.TryGetValue(sp[0], out var tp))
        {
            Select(sp[0]);
            GLib.Functions.TimeoutAdd(0, 12000, () => { Console.WriteLine("timer 12s"); _ = tp.InspectAsync().ContinueWith(t => { Console.WriteLine("actif=" + _active + " pile=" + _stack.GetVisibleChildName() + " | inspect " + sp[0] + " : " + (t.Exception?.GetBaseException().Message ?? t.Result)); Environment.Exit(0); }); return false; });
        }
        if (Environment.GetEnvironmentVariable("LUSOFT_CLICK") is { } click)
            GLib.Functions.TimeoutAdd(0, 5000, () => { _nav.Eval($"document.querySelector('[data-t={click}]').click()"); return false; });
        if (Environment.GetEnvironmentVariable("LUSOFT_DETACH") is { } dt)
            GLib.Functions.TimeoutAdd(0, 5000, () => { Detach(dt); Console.WriteLine("détaché=" + string.Join(",", _detached.Keys) + " actif=" + _active); GLib.Functions.TimeoutAdd(0, 2000, () => { _detached[dt].Close(); Console.WriteLine("refermé : détachés=" + _detached.Count + " pile contient=" + (_stack.GetChildByName(dt) != null)); Environment.Exit(0); return false; }); return false; });
        if (Environment.GetEnvironmentVariable("LUSOFT_NAVTEST") == "1")
        {
            GLib.Functions.TimeoutAdd(0, 4000, () => { Console.WriteLine("w0=" + _navHost!.GetWidth() + " compact=" + _navCompact); _nav.Eval("document.querySelector('.logo').click()"); return false; });
            GLib.Functions.TimeoutAdd(0, 6000, () => { Console.WriteLine("w1=" + _navHost!.GetWidth() + " compact=" + _navCompact); _nav.Eval("document.querySelector('.logo').click()"); return false; });
            GLib.Functions.TimeoutAdd(0, 8000, () => { Console.WriteLine("w2=" + _navHost!.GetWidth() + " compact=" + _navCompact); Environment.Exit(0); return false; });
        }
        if (Environment.GetEnvironmentVariable("LUSOFT_EVALACC") is { } js)
            GLib.Functions.TimeoutAdd(0, 5000, () => { _accounts.Eval(js); return false; });
        if (Environment.GetEnvironmentVariable("LUSOFT_REPORT") == "1")
            GLib.Functions.TimeoutAdd(0, 9000, () => { Console.WriteLine("actif=" + _active + " pile=" + _stack.GetVisibleChildName() + " chef=" + _cfg.Leader + " comptes=" + string.Join(",", _core.AllAccounts().Select(a => a.Name + "/" + a.Class))); Environment.Exit(0); return false; });
        _ = UpdateAsync();
        if (_cfg.FloatBar) ToggleBar(true);
    }

    async Task StartCoreAsync()
    {
        try { await _core.StartAsync(); }
        catch (Exception ex) { _log.Write("KWin : " + ex.Message); }
    }

    /// Stuff, Metamob et Avis : hub agrandi pour les voir sans défiler (tailles des pages Windows) ; taille normale reprise en les quittant.
    void ApplyBig()
    {
        if (_active is not ("metamob" or "avis") && !(_active == "tools" && _toolsBig))
        {
            if (_sizeBeforeBig is var (nw, nh)) _win.SetDefaultSize(nw, nh);
            _sizeBeforeBig = null;
            return;
        }
        int w = _win.GetWidth(), h = _win.GetHeight();
        if (w == 0) { GLib.Functions.TimeoutAdd(0, 200, () => { ApplyBig(); return false; }); return; } // démarrage : fenêtre pas encore affichée
        if (_win.IsMaximized()) return;
        var (bw, bh) = _sizeBeforeBig ??= (w, h);
        var (cw, ch) = _active == "tools" ? (840, 805) : BigPage;
        // ce qui entoure la page (barre latérale, marges) garde sa taille
        _win.SetDefaultSize(Math.Max(bw, w - _stack.GetWidth() + cw), Math.Max(bh, h - _stack.GetHeight() + ch));
    }
    static readonly (int W, int H) BigPage = (880, 900);

    /// Guides à l'écran (dans le hub ou dans leur fenêtre) : sinon leurs raccourcis restent au jeu, comme sous Windows.
    bool GuidesShown => _active == "guides" || _detached.ContainsKey("guides");

    void SaveWindow()
    {
        if (_cfg.FloatBar) return; // la taille étroite du mode barre flottante ne remplace pas la taille normale
        bool max = _win.IsMaximized();
        WebHost.SetPref("winMax", max);
        // taille normale : pendant le Stuff, celle d'avant l'agrandissement
        var (sw, sh) = _sizeBeforeBig ?? (_win.GetWidth(), _win.GetHeight());
        if (!max) { WebHost.SetPref("winW", sw); WebHost.SetPref("winH", sh); } // maximisée : on garde la dernière taille normale
    }

    void Shutdown()
    {
        _guides.FlushProfile();
        foreach (var p in _tabs.Values) p.Dispose();
        _core.Dispose();
    }

    // ---------- Onglets ----------

    // ---------- Fenêtres détachées (double-clic ou clic droit sur un onglet) ----------
    readonly Dictionary<string, Gtk.Window> _detached = new();

    void Detach(string id)
    {
        if (!_tabs.TryGetValue(id, out var panel)) return;
        if (_detached.TryGetValue(id, out var open)) { open.Present(); return; }
        _stack.Remove(panel.Widget);
        var w = Gtk.Window.New();
        w.SetApplication(_app);
        w.SetTitle("LuSoft · " + panel.Name);
        w.SetDecorated(false);
        if (id is "metamob" or "avis") w.SetDefaultSize(BigPage.W, BigPage.H);
        else w.SetDefaultSize(id == "accounts" ? 420 : _cfg.FloatBarWindows ? 440 : 760, _cfg.FloatBarWindows ? 640 : 720); // colonne étroite à côté du jeu comme sous Windows
        w.SetChild(panel.Widget);
        w.OnCloseRequest += (_, _) =>
        {
            // fermer la fenêtre = remettre l'onglet dans le hub
            w.SetChild(null);
            _stack.AddNamed(panel.Widget, id);
            _detached.Remove(id);
            if (_active == id) Select("accounts");
            _core.Kwin.GuideKeys(GuidesShown);
            WebHost.Run(PushAccounts);
            return false;
        };
        _detached[id] = w;
        w.Present();
        panel.Visible = true;
        _ = panel.EnsureStartedAsync();
        Activated(id);
        if (_active == id) Select(id == "accounts" ? "guides" : "accounts");
        _core.Kwin.GuideKeys(GuidesShown);
        PushAccounts();
    }

    void Select(string id)
    {
        if (_detached.TryGetValue(id, out var dw)) { dw.Present(); return; }
        if (id == "guides" && _active == "guides") _tabs["guides"].Eval("window.showList&&showList()"); // re-clic sur Guides : retour à l'accueil
        _active = id;
        WebHost.SetPref("lastTab", id);
        _stack.SetVisibleChildName(id);
        foreach (var (k, p) in _tabs) p.Visible = k == id || _detached.ContainsKey(k);
        var panel = _tabs[id];
        _ = panel.EnsureStartedAsync();
        Activated(id);
        if (id != "tools") _tools.Deactivated();
        WebHost.Run(ApplyBig);
        _core.Kwin.GuideKeys(GuidesShown);
        PushNav();
        if (_barWin != null) WebHost.Run(PushAccounts); // différé : la fenêtre est alors présentée
    }

    /// Onglet affiché (dans le hub ou dans sa propre fenêtre) : il recharge ses données.
    void Activated(string id)
    {
        switch (id)
        {
            case "guides": _guides.Activated(); break;
            case "route": _guides.FlushProfile(); _route.Activated(); break; // progression des guides écrite avant de la lire
            case "metamob": _metamob.Activated(); break;
            case "tools": _tools.Activated(); break;
            case "boss": _boss.Activated(); break;
        }
    }

    /// Clic sur un onglet de la barre flottante : sa fenêtre s'ouvre (ou se ferme), ou le hub s'ouvre sur cet onglet.
    void ToggleTab(string id)
    {
        if (!_tabs.ContainsKey(id)) return;
        // Comptes, Outils et Options restent dans le hub (comme sous Windows)
        if (!_cfg.FloatBarWindows || id is "accounts" or "tools" or "options")
        {
            // re-clic sur l'onglet déjà affiché : le hub se réduit (comme sous Windows)
            // (l'état « réduit » de GTK n'est pas fiable sous KWin : on le suit nous-mêmes)
            if (!_hubMin && _win.IsVisible() && _active == id && !_detached.ContainsKey(id)) { _hubMin = true; _win.SetVisible(false); PushAccounts(); return; }
            _hubMin = false; Select(id); _win.Present(); return;
        }
        if (_detached.TryGetValue(id, out var open)) open.Close(); else Detach(id);
    }

    Gtk.ScrolledWindow? _navHost;
    bool _navCompact = WebHost.PrefBool("navCompact") ?? true; // barre latérale réduite (icônes seules) ; clic sur le logo pour l'agrandir
    const int NavWide = 84, NavNarrow = 40;

    void PushNav()
    {
        var tools = new JsonArray();
        if (_tabs.TryGetValue(_active, out var p))
            foreach (var b in p.Tools.Where(b => b.Visible)) tools.Add(new JsonObject { ["icon"] = b.Icon.ToString(), ["tip"] = b.Tip });
        _nav.Send(new JsonObject
        {
            ["t"] = "nav", ["active"] = _active, ["tools"] = tools, ["version"] = Updater.Short,
            ["update"] = _updateText, ["ok"] = _updateOk == "ok", ["compact"] = _navCompact,
        });
    }

    Task OnNav(string t, JsonElement m)
    {
        WebHost.Run(() =>
        {
            switch (t)
            {
                case "ready": PushNav(); break;
                case "detach": WebHost.Run(() => Detach(m.GetProperty("id").GetString() ?? "")); break;
                case "navToggle":
                    WebHost.Run(() => { _navCompact = !_navCompact; WebHost.SetPref("navCompact", _navCompact); _navHost!.SetSizeRequest(_navCompact ? NavNarrow : NavWide, -1); PushNav(); });
                    break;
                case "tab":
                {   // onglet déjà dans sa propre fenêtre : re-clic = la ferme (comme la barre flottante)
                    string id = m.GetProperty("id").GetString() ?? "accounts";
                    if (_detached.TryGetValue(id, out var dw)) dw.Close(); else Select(id);
                    break;
                }
                case "tool":
                    if (_tabs.TryGetValue(_active, out var p) && m.GetProperty("i").TryGetInt32(out int i))
                    {
                        var visible = p.Tools.Where(b => b.Visible).ToList();
                        if (i >= 0 && i < visible.Count) visible[i].Press();
                    }
                    break;
                case "refreshUpdate": _ = UpdateAsync(); break;
            }
        });
        return Task.CompletedTask;
    }

    // ---------- Mise à jour ----------

    async Task UpdateAsync()
    {
        _updateText = "vérification…"; _updateOk = "";
        PushNav(); PushOptions();
        var progress = new Progress<(long done, long total)>(p =>
        {
            _updateText = $"téléchargement {(int)(p.done * 100 / Math.Max(1, p.total))} %";
            PushNav(); PushOptions();
        });
        bool restart = await Updater.CheckNowAsync(progress);
        _updateText = Updater.Status; _updateOk = Updater.UpToDate ? "ok" : "";
        PushNav(); PushOptions();
        if (restart) { Shutdown(); _app.Quit(); }
    }

    // ---------- Options ----------

    // "system" : palette lue dans ~/.config/kdeglobals (voir KdeTheme)
    void ApplyTheme() => WebHost.SetTheme(_cfg.Theme is "calm" or "gold" or "galaxy" or "monochrome" or "system" ? _cfg.Theme : "calm");

    JsonObject MouseBinds() { var o = new JsonObject(); foreach (var a in MouseActions) o[a] = (int)WebHost.PrefNum("mouse." + a, 0); return o; }
    static JsonObject MouseNames() { var o = new JsonObject(); foreach (var (k, v) in MouseButtons.Names) o[k.ToString()] = v; return o; }

    void StartMouse()
    {
        int n = _mouse.Start();
        _mouseMsg = n > 0 ? n + " souris détectée" + (n > 1 ? "s" : "") + "." : "Aucune souris accessible : il faut être dans le groupe « input » (sudo usermod -aG input $USER, puis se reconnecter).";
    }

    void OnMouse(int code)
    {
        if (_mouseLearn is { } a)
        {
            foreach (var other in MouseActions) if (other != a && (int)WebHost.PrefNum("mouse." + other, 0) == code) WebHost.SetPref("mouse." + other, 0); // un bouton = une action
            WebHost.SetPref("mouse." + a, code); _mouseLearn = null; PushOptions(); return;
        }
        foreach (var act in MouseActions) if ((int)WebHost.PrefNum("mouse." + act, 0) == code) { _core.RunShortcut(act); return; }
    }

    // raccourcis réellement attribués dans KDE (~/.config/kglobalshortcutsrc, section du composant LuSoft) : action -> touches
    static JsonObject KdeKeys()
    {
        var o = new JsonObject();
        try
        {
            string f = Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "kglobalshortcutsrc");
            bool inSec = false;
            foreach (var l in File.ReadLines(f))
            {
                if (l.StartsWith('[')) { inSec = l == "[org.lusoft.Hub]"; continue; }
                int i = l.IndexOf('=');
                if (!inSec || i < 1) continue;
                string cur = l[(i + 1)..].Split(',')[0];
                var keys = cur.Split('\t', StringSplitOptions.RemoveEmptyEntries).Where(k => k != "none");
                o[l[..i]] = string.Join(" · ", keys);
            }
        }
        catch { }
        return o;
    }

    void PushOptions() => _options.Send(new JsonObject { ["t"] = "state", ["theme"] = WebHost.ThemeName, ["sys"] = _cfg.Theme == "system", ["rel"] = WebHost.Relief, ["foot"] = WebHost.GuideFooter, ["font"] = WebHost.FontPx, ["gpx"] = WebHost.GuidePx, ["version"] = Updater.Short, ["update"] = _updateText, ["updOk"] = _updateOk == "ok", ["bar"] = _cfg.FloatBar, ["barTop"] = _cfg.FloatBarTopMost, ["barWin"] = _cfg.FloatBarWindows, ["barHide"] = BarHide, ["barFollow"] = BarFollow, ["barChars"] = BarChars, ["mouseOn"] = _mouse.Running, ["mouse"] = MouseBinds(), ["mouseNames"] = MouseNames(), ["mouseLearn"] = _mouseLearn, ["mouseMsg"] = _mouseMsg, ["keys"] = KdeKeys() });

    Task OnOptions(string t, JsonElement m)
    {
        WebHost.Run(() =>
        {
            switch (t)
            {
                case "ready": PushOptions(); PushRemote(); break;
                case "theme":
                    string name = m.GetProperty("name").GetString() ?? "calm";
                    if (name is "calm" or "gold" or "galaxy" or "monochrome") { _cfg.Theme = name; _lastNamed = name; /* choix manuel = fin du suivi système */ _cfg.Save(); WebHost.SetTheme(name); PushOptions(); }
                    break;
                case "sysTheme": _cfg.Theme = m.GetProperty("on").GetBoolean() ? "system" : (_lastNamed ?? "gold"); _cfg.Save(); ApplyTheme(); PushOptions(); break;
                case "scale": WebHost.SetSizes(m.TryGetProperty("font", out var fv) ? fv.GetDouble() : null, m.TryGetProperty("guide", out var gv) ? gv.GetDouble() : null); PushOptions(); break;
                case "guideFooter": WebHost.SetGuideFooter(m.GetProperty("on").GetBoolean()); PushOptions(); break;
                case "relief": WebHost.SetRelief(m.GetProperty("mode").GetString() ?? "full"); PushOptions(); break;
                case "barTop": _cfg.FloatBarTopMost = m.GetProperty("on").GetBoolean(); _cfg.Save(); _core.Kwin.RefreshTop(); PushOptions(); break;
                case "bar": ToggleBar(m.GetProperty("on").GetBoolean()); break;
                case "barChars": WebHost.SetPref("barChars", m.GetProperty("on").GetBoolean()); PushOptions(); PushAccounts(); break;
                case "barHide": WebHost.SetPref("barHide", m.GetProperty("on").GetBoolean()); ShowBar(true); HideBarLater(500); PushOptions(); break;
                case "barFollow": WebHost.SetPref("barFollow", m.GetProperty("on").GetBoolean()); _core.Kwin.RefreshTuck(); PushOptions(); break;
                case "barWin": _cfg.FloatBarWindows = m.GetProperty("on").GetBoolean(); _cfg.Save(); PushOptions(); break;
                case "refreshUpdate": _ = UpdateAsync(); _core.Remote.RequestUpdates(); break;
                case "syncGet" or "syncSave" or "syncTest" or "syncNow": _ = _metamob.SyncMessage(m.Clone()); break;
                case "mouseOn":
                    if (m.GetProperty("on").GetBoolean()) StartMouse(); else { _mouse.Stop(); _mouseMsg = ""; _mouseLearn = null; }
                    WebHost.SetPref("mouseOn", m.GetProperty("on").GetBoolean()); PushOptions(); break;
                case "mouseLearn": _mouseLearn = m.GetProperty("action").GetString(); PushOptions(); break;
                case "mouseClear": WebHost.SetPref("mouse." + m.GetProperty("action").GetString(), 0); _mouseLearn = null; PushOptions(); break;
                case "refresh": PushOptions(); break;
                case "remote": OnRemote(m); break;
                case "quit": SaveWindow(); foreach (var d in _detached.Values.ToList()) d.Close(); Shutdown(); _app.Quit(); break;
                case "kdeKeys": try { System.Diagnostics.Process.Start("systemsettings", "kcm_keys"); } catch { } break;
            }
        });
        return Task.CompletedTask;
    }

    // ---------- PC distants (Moonlight) et son ----------

    void PushRemote()
    {
        var agents = new JsonArray();
        foreach (var a in _core.Remote.Agents.Values)
            agents.Add(new JsonObject
            {
                ["pc"] = a.Pc, ["online"] = a.Online, ["ip"] = a.Endpoint.Address.ToString(), ["chars"] = string.Join(", ", a.Chars.Select(c => c.Name)),
                ["paired"] = !_core.Remote.NeedsPairing(a.Pc), ["linked"] = _core.Remote.Resolve(a).Length > 0, ["ver"] = a.Version, ["upd"] = a.UpdateStatus,
            });
        _options.Send(new JsonObject
        {
            ["t"] = "remote", ["host"] = _cfg.RemoteHost, ["hosts"] = new JsonArray(_cfg.Remotes.Select(r => (JsonNode)new JsonObject { ["host"] = r.Host, ["app"] = r.App }).ToArray()),
            ["agents"] = agents, ["auto"] = _cfg.AutoFocus, ["clip"] = _cfg.ShareClipboard, ["sound"] = SoundFocus.Wanted,
        });
    }

    void OnRemote(JsonElement m)
    {
        string S(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        bool on = m.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
        string pc = S("pc"), host = S("host");
        switch (S("act"))
        {
            case "connect": if (_core.Remote.Connect(host, S("app"))) AutoPair(host); break;
            case "launch": _ = _core.Remote.LaunchDofus(host, S("app")); break;
            case "forget": _core.Remote.Forget(host); break;
            case "pair": ShowPairing(pc); break;
            case "assign": _ = _core.Remote.AssignAsync(pc); break;
            case "presets": _core.Remote.SendPresets(pc); break;
            case "auto": _cfg.AutoFocus = on; _cfg.Save(); _log.Write("Focus auto " + (on ? "activé." : "coupé.")); break;
            case "clip": _cfg.ShareClipboard = on; _cfg.Save(); _log.Write("Presse-papiers partagé avec les PC distants " + (on ? "activé." : "coupé.")); break;
            case "sound": WebHost.SetPref("soundFocus", on); _core.Sound.Set(on); break;
        }
        PushRemote();
    }

    Gtk.Window? _pairWin;

    /// Fenêtre du code à taper sur le PC distant (2 minutes). Le script KWin la garde au-dessus : elle se lit à côté du stream.
    void ShowPairing(string pc)
    {
        _pairWin?.Close();
        string code = _core.Remote.StartPairing(pc);
        var until = DateTime.Now.AddMinutes(2);
        var w = _pairWin = Gtk.Window.New();
        w.SetApplication(_app);
        w.SetTitle("LuSoft Appairage");
        w.SetResizable(false);
        var label = Gtk.Label.New(null);
        label.SetJustify(Gtk.Justification.Center);
        label.SetSizeRequest(420, 170); // fenêtre non redimensionnable : elle prend la taille de son contenu
        w.SetChild(label);
        bool done = false;
        bool Draw()
        {
            if (_pairWin != w) return false;
            if (!done && !_core.Remote.Pairing) { w.Close(); return false; } // expiré, ou annulé après 3 codes faux
            int left = Math.Max(0, (int)(until - DateTime.Now).TotalSeconds);
            label.SetMarkup(done ? "<span size='xx-large' weight='bold'>✓</span>\nAppairage réussi."
                : $"<span size='300%' weight='bold'>{code[..3]} {code[3..]}</span>\n\nTape ce code sur {GLib.Functions.MarkupEscapeText(pc, -1)}.\nValable {left / 60}:{left % 60:00}.");
            return !done;
        }
        void Paired(string who) { done = true; Draw(); GLib.Functions.TimeoutAdd(0, 1200, () => { if (_pairWin == w) w.Close(); return false; }); }
        _core.Remote.Paired += Paired;
        w.OnCloseRequest += (_, _) => { _core.Remote.Paired -= Paired; if (_pairWin == w) { _pairWin = null; _core.Remote.StopPairing(); } return false; };
        Draw();
        GLib.Functions.TimeoutAdd(0, 1000, Draw);
        w.Present();
    }

    /// Après la connexion Moonlight : le code s'affiche tout seul si le PC distant n'est pas (bien) appairé.
    async void AutoPair(string host)
    {
        for (int i = 0; i < 45 && _pairWin == null; i++)
        {
            await Task.Delay(1000);
            if (_pairWin == null && _core.Remote.Find(host.Trim()) is { Online: true } a && _core.Remote.NeedsPairing(a.Pc)) { ShowPairing(a.Pc); return; }
        }
    }

    // ---------- Barre flottante et roue ----------
    // Fenêtres sans bordure : Wayland ne laisse pas une appli se placer, c'est le script KWin (lusoft-kwin.js) qui les met
    // au premier plan et qui centre la roue sous la souris, d'après leur titre.

    static bool _cssDone;

    Gtk.ApplicationWindow NewFloat(string title, PagePanel page, int w, int h)
    {
        if (!_cssDone)
        {
            _cssDone = true;
            var css = Gtk.CssProvider.New();
            css.LoadFromString("window.lusoft-float, window.lusoft-float > * { background: transparent; box-shadow: none; }");
            Gtk.StyleContext.AddProviderForDisplay(Gdk.Display.GetDefault()!, css, 800);
        }
        var win = Gtk.ApplicationWindow.New(_app);
        win.SetTitle(title);
        win.SetDecorated(false);
        win.SetResizable(false); // KWin ne propose ni pavage aux bords de l'écran ni redimensionnement
        win.SetDefaultSize(w, h);
        win.AddCssClass("lusoft-float");
        page.SetTransparent();
        win.SetChild(page.Widget);
        _ = page.EnsureStartedAsync();
        return win;
    }

    // Option « Cacher la barre » : loin de la souris il n'en reste qu'une fine ligne, qui la ramène au survol.
    bool _barHover, _barDrag, _barHidden;
    uint _barTimer;
    const int BarEdge = 6; // px sensibles au survol quand elle est cachée (LINE dans lusoft-kwin.js)
    static bool BarHide => WebHost.PrefBool("barHide") ?? false;
    static bool BarFollow => WebHost.PrefBool("barFollow") ?? true;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct RectInt { public int X, Y, W, H; }
    [System.Runtime.InteropServices.DllImport("libcairo.so.2")] static extern nint cairo_region_create_rectangle(ref RectInt r);
    [System.Runtime.InteropServices.DllImport("libcairo.so.2")] static extern void cairo_region_destroy(nint region);
    [System.Runtime.InteropServices.DllImport("libgtk-4.so.1")] static extern void gdk_surface_set_input_region(nint surface, nint region);

    /// La souris est partie (ou la barre vient de s'afficher) : cachée après un court délai, sauf si la souris y revient.
    void HideBarLater(uint ms)
    {
        if (_barTimer != 0) { GLib.Functions.SourceRemove(_barTimer); _barTimer = 0; }
        if (!BarHide) return;
        _barTimer = GLib.Functions.TimeoutAdd(0, ms, () => { _barTimer = 0; if (BarHide && !_barHover && !_barDrag) ShowBar(false); return false; });
    }

    void ShowBar(bool shown)
    {
        if (_barWin?.GetSurface() is not { } surface) return;
        // la ligne est du côté du bord d'écran le plus proche
        bool left = false;
        if (_cfg.FloatBarX is { } bx && Gdk.Display.GetDefault()?.GetMonitorAtSurface(surface) is { } mon) { mon.GetGeometry(out var area); left = bx + 26 < area.X + area.Width / 2; }
        _bar.Send(new JsonObject { ["t"] = "hide", ["on"] = !shown, ["left"] = left });
        // cachée, elle ne reçoit la souris que sur sa ligne : les clics à côté vont au jeu
        nint region = 0;
        if (!shown) { var r = new RectInt { X = left ? 0 : _barWin.GetWidth() - BarEdge, W = BarEdge, H = _barWin.GetHeight() }; region = cairo_region_create_rectangle(ref r); }
        gdk_surface_set_input_region(surface.Handle.DangerousGetHandle(), region); // 0 : toute la fenêtre
        _barWin.QueueDraw(); // la zone est transmise avec l'image suivante
        if (region != 0) cairo_region_destroy(region);
        if (_barHidden == shown) { _barHidden = !shown; _core.Kwin.RefreshTuck(); }
    }

    int _barH;
    /// Taille de la barre : une fenêtre non redimensionnable ne rétrécit pas toute seule, on la rend redimensionnable le temps du changement.
    void ResizeBar(int h)
    {
        if (_barWin == null || h == _barH) return;
        _barH = h;
        _barWin.SetResizable(true);
        _barWin.SetSizeRequest(52, h);
        _barWin.SetDefaultSize(52, h);
        GLib.Functions.TimeoutAdd(0, 150, () => { _barWin?.SetResizable(false); return false; });
        ShowBar(true); // la ligne suit la nouvelle hauteur
        HideBarLater(1500);
    }

    void ToggleBar(bool on)
    {
        _cfg.FloatBar = on; _cfg.Save();
        if (_win != null && !_win.IsMaximized())
        {   // barre activée : hub en colonne étroite ; désactivée : taille normale mémorisée
            int ww = int.TryParse(WebHost.PrefString("winW"), out var w0) ? w0 : 1180, wh = int.TryParse(WebHost.PrefString("winH"), out var h0) ? h0 : 780;
            if (on) _win.SetDefaultSize(440, 640); else _win.SetDefaultSize(Math.Clamp(ww, 360, 4000), Math.Clamp(wh, 300, 3000));
        }
        _navHost?.SetVisible(!on); // la barre flottante sert de menu : pas de doublon des onglets dans le hub
        if (on)
        {
            if (_barWin == null)
            {
                _barWin = NewFloat("LuSoft Barre", _bar, 52, 300);
                var press = Gtk.GestureClick.New();
                press.SetButton(1);
                press.SetPropagationPhase(Gtk.PropagationPhase.Capture);
                press.OnPressed += (g, a) => _barPress = (g.GetCurrentEventDevice(), g.GetCurrentEventTime(), a.X, a.Y);
                _barWin.AddController(press);
                var hover = Gtk.EventControllerMotion.New();
                hover.OnEnter += (_, _) => { _barHover = true; _barDrag = false; ShowBar(true); };
                hover.OnLeave += (_, _) => { _barHover = false; HideBarLater(500); };
                _barWin.AddController(hover);
                // fermée (croix ou option décochée) : simplement masquée, sa page web ne peut pas passer dans une nouvelle fenêtre
                _barWin.OnCloseRequest += (_, _) => { ToggleBar(false); return true; };
            }
            _barWin.Present();
            PushAccounts();
            ShowBar(true); // elle a pu être fermée cachée
            HideBarLater(1500);
        }
        else
        {
            _barWin?.SetVisible(false);
            if (_hubMin) { _hubMin = false; _win?.Present(); } // hub masqué depuis la barre : sans elle, plus rien ne le ramènerait
        }
        PushOptions();
    }

    void ShowRadial()
    {
        if (_radialWin == null)
        {
            _radialWin = NewFloat("LuSoft Roue", _radial, 400, 400);
            // la roue se ferme dès qu'elle perd le focus
            _radialWin.OnNotify += (w, e) => { if (e.Pspec.GetName() == "is-active" && !_radialWin!.IsActive) _radialWin.SetVisible(false); };
        }
        PushAccounts();
        _radialWin.Present();
    }

    Task OnFloat(string t, JsonElement m)
    {
        WebHost.Run(() =>
        {
            switch (t)
            {
                case "ready": PushAccounts(); break;
                case "focus":
                    string name = m.GetProperty("name").GetString() ?? "";
                    if (_core.AllAccounts().FirstOrDefault(a => a.Name == name) is { } acc) _core.Focus(acc);
                    break;
                case "close": _radialWin?.SetVisible(false); break;
                case "showHub": _win.Present(); break;
                case "drag": // déplacement natif de la fenêtre (Wayland : seul le compositeur la déplace)
                    if (_barPress is var (dev, time, px, py) && _barWin?.GetSurface() is Gdk.Toplevel top && dev != null) { _barDrag = true; top.BeginMove(dev, 1, px, py, time); } // KWin tient la souris pendant le déplacement : la barre reste visible
                    break;
                case "size": // hauteur du contenu de la barre (px CSS) -> px de la fenêtre
                    if (m.GetProperty("iw").GetDouble() is > 0 and var iw) ResizeBar((int)Math.Ceiling(m.GetProperty("h").GetDouble() * 52 / iw));
                    break;
                case "tab": ToggleTab(m.GetProperty("id").GetString() ?? ""); break;
            }
        });
        return Task.CompletedTask;
    }

    // ---------- Comptes et profils (même logique que MainForm du Hub Windows) ----------

    List<string> ProfileChars(string profile) => _cfg.ProfileChars.TryGetValue(profile, out var l) ? l : new List<string>();

    static string CharsLabel(int n) => n == 0 ? "tous les persos" : n == 1 ? "1 perso" : $"{n} persos";

    bool _profileChanged;

    void PushAccounts()
    {
        var all = _core.AllAccounts();
        string profile = _guides.ActiveProfile;
        var chosen = ProfileChars(profile);
        var online = all.GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First());
        var cur = _core.Current(_core.ForProfile(all));

        var profiles = new JsonArray();
        foreach (var n in _guides.ProfileNames())
        {
            int g = _guides.GuideCount(n);
            profiles.Add(new JsonObject
            {
                ["name"] = n, ["cur"] = n == profile,
                ["sub"] = $"{CharsLabel(ProfileChars(n).Count)} · " + (g == 0 ? "aucun guide commencé" : g == 1 ? "1 guide commencé" : $"{g} guides commencés"),
            });
        }
        var chars = new JsonArray();
        foreach (var n in _cfg.Order.Where(n => n.Length > 0).Distinct())
            chars.Add(new JsonObject
            {
                ["name"] = n, ["on"] = chosen.Contains(n), ["online"] = online.ContainsKey(n), ["female"] = _cfg.FemaleChars.Contains(n),
                ["sub"] = online.TryGetValue(n, out var a) ? $"{a.Class} · {a.Pc ?? "Ce PC"}" : "hors ligne",
            });
        var accounts = new JsonArray();
        foreach (var a in _core.ForProfile(all))
        {
            bool female = _cfg.FemaleChars.Contains(a.Name);
            int hue = a.Class.Sum(c => c) * 47 % 360; // pas GetHashCode : il change à chaque lancement
            accounts.Add(new JsonObject
            {
                ["name"] = a.Name, ["cls"] = a.Class, ["pc"] = a.Pc, ["leader"] = a.Name == _cfg.Leader, ["active"] = cur?.Name == a.Name,
                ["female"] = female, ["head"] = WebTabPanel.ClassKey(a.Class) + (female ? "-f" : ""), ["editable"] = a.Key.Length > 0, ["color"] = $"hsl({hue},40%,48%)",
            });
        }
        string hint = chosen.Count > 0
            ? $"Aucun perso du profil « {profile} » n'est connecté. Coche d'autres persos dans « Persos », ou décoche-les tous pour voir tout le monde."
            : "Aucun compte Dofus détecté. Lance Dofus : chaque fenêtre apparaît ici. Dofus Linux ne donne ni pseudo ni classe : renomme-les avec ✎ (retenu par compte).";
        _accounts.Send(new JsonObject
        {
            ["t"] = "state", ["profile"] = profile, ["profiles"] = profiles, ["chars"] = chars, ["accounts"] = accounts, ["hint"] = hint, ["profileChanged"] = _profileChanged,
        });
        _profileChanged = false;
        string floatJson = new JsonObject { ["t"] = "state", ["accounts"] = JsonNode.Parse(accounts.ToJsonString()), ["chars"] = BarChars, ["open"] = new JsonArray((!_hubMin && _win.IsVisible() ? _detached.Keys.Append(_active) : _detached.Keys).Select(k => (JsonNode?)k).ToArray()) }.ToJsonString();
        _bar.SendRaw(floatJson);
        _radial.SendRaw(floatJson);
        
    }

    void OnProfileSwitched(string? deleted)
    {
        if (deleted != null)
        {
            if (_cfg.ProfileChars.Remove(deleted)) _cfg.Save();
            _boss.ProfileDeleted(deleted);
            _metamob.ProfileDeleted(deleted);
            _route.ProfileDeleted(deleted);
            try { File.Delete(AvisFile(deleted)); } catch { }
        }
        else { _boss.ProfileChanged(); _metamob.ProfileChanged(); }
        _route.ProfileChanged();
        _avis.ProfileChanged();
        _profileChanged = true;
        PushAccounts();
    }

    /// Avis cochés par ce profil (même fichier que ScrapPanel).
    static string AvisFile(string profile) => Path.Combine(AppPaths.Dir, "avis-captures", GuideStore.CleanName(profile) + ".json");

    Task OnAccounts(string t, JsonElement m)
    {
        WebHost.Run(() =>
        {
            string S(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            string name = S("name");
            switch (t)
            {
                case "ready": PushAccounts(); break;
                case "focus":
                    if (_core.AllAccounts().FirstOrDefault(a => a.Name == name) is { } acc) _core.Focus(acc);
                    break;
                case "edit":
                    if (_core.EditAccount(name, S("newName"), S("cls")) is { } e) _accounts.Send(new JsonObject { ["t"] = "err", ["text"] = e });
                    else
                    {
                        string nn = S("newName").Trim().Length > 0 ? S("newName").Trim() : name;
                        _cfg.FemaleChars.Remove(name); _cfg.FemaleChars.Remove(nn);
                        if (m.TryGetProperty("female", out var fv) && fv.ValueKind == JsonValueKind.True) _cfg.FemaleChars.Add(nn);
                        _cfg.Save(); PushAccounts();
                    }
                    break;
                case "move": _core.Move(name, m.GetProperty("d").GetInt32()); PushAccounts(); break;
                case "leader": _core.SetLeader(name); PushAccounts(); break;
                case "sex":
                    if (!_cfg.FemaleChars.Remove(name)) _cfg.FemaleChars.Add(name);
                    _cfg.Save(); PushAccounts();
                    break;
                case "forget":
                    if (_core.AllAccounts().Any(a => a.Name == name)) break; // connecté : il serait aussitôt réajouté
                    _cfg.Order.Remove(name);
                    foreach (var key in _cfg.ProfileChars.Keys.ToList())
                        if (_cfg.ProfileChars[key].Remove(name) && _cfg.ProfileChars[key].Count == 0) _cfg.ProfileChars.Remove(key);
                    if (_cfg.Leader == name) _cfg.Leader = "";
                    _cfg.Save(); _log.Write($"Perso oublié : {name}."); PushAccounts();
                    break;
                case "attach":
                {
                    string profile = _guides.ActiveProfile;
                    var list = ProfileChars(profile);
                    if (!list.Remove(name)) list.Add(name);
                    list = list.Distinct().OrderBy(n => { int i = _cfg.Order.IndexOf(n); return i < 0 ? int.MaxValue : i; }).ToList(); // ordre d'initiative
                    if (list.Count == 0) _cfg.ProfileChars.Remove(profile); else _cfg.ProfileChars[profile] = list;
                    _cfg.Save(); PushAccounts();
                    break;
                }
                case "useProfile":
                    if (name != _guides.ActiveProfile) { _guides.UseProfile(name); OnProfileSwitched(null); }
                    break;
                case "newProfile":
                    if (_guides.AddProfile(name) is { } err) _accounts.Send(new JsonObject { ["t"] = "err", ["text"] = err });
                    else { _log.Write($"Profil créé : {_guides.ActiveProfile}."); OnProfileSwitched(null); }
                    break;
                case "renameProfile":
                {
                    string from = S("from"), raw = S("to");
                    if (_guides.RenameProfile(from, raw) is { } err2) { _accounts.Send(new JsonObject { ["t"] = "err", ["text"] = err2 }); break; }
                    string to = GuideStore.CleanName(raw);
                    if (to != from && _cfg.ProfileChars.Remove(from, out var chars)) { _cfg.ProfileChars[to] = chars; _cfg.Save(); }
                    WebTabPanel.RenameNotes(from, to);
                    _guides.Eval($"window.renameNotes&&renameNotes({JsonSerializer.Serialize(from)},{JsonSerializer.Serialize(to)})"); // la page garde ses notes en mémoire
                    _boss.ProfileRenamed(from, to); _metamob.ProfileRenamed(from, to); _route.ProfileRenamed(from, to);
                    if (to != from) try { File.Move(AvisFile(from), AvisFile(to), true); } catch { } // aucun avis coché : pas de fichier
                    _avis.ProfileChanged();
                    _profileChanged = true; PushAccounts();
                    break;
                }
                case "delProfile":
                    if (_guides.DeleteProfile(name)) { _log.Write($"Profil supprimé : {name}."); OnProfileSwitched(name); }
                    break;
            }
        });
        return Task.CompletedTask;
    }
}
