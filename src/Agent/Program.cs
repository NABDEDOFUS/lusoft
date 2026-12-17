using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace DofusTurnFocus.Agent;

// Agent : tourne sur le PC distant (celui streamé par Moonlight).
// Quand le hub signale que tu as quitté la fenêtre Moonlight, il pose une petite fenêtre
// "leurre" au premier plan. Au début du tour, l'autofocus de Dofus passe devant le leurre
// (ou, si Windows le lui refuse, la fenêtre Dofus clignote) : l'agent le voit et prévient
// le hub, qui affiche alors la fenêtre Moonlight.
// L'agent ne fait que gérer le focus : il n'envoie jamais de touche ni de clic au jeu.

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Updater.FinishPendingUpdate(args);
        using var mutex = new Mutex(true, "DofusTurnFocus.Agent", out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        // erreur imprévue : écrite dans agent.log au lieu d'une boîte d'erreur ou d'un arrêt sans trace
        static void Crash(string kind, Exception? ex) { try { new FileLog("agent.log").Write($"Erreur {kind} : {ex}"); } catch { } }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Crash("interface", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash("fatale", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Crash("tâche", e.Exception); e.SetObserved(); };
        if (Updater.RunAtStartup("LuSoft-Agent")) return; // nouvelle version lancée
        Application.Run(new AgentContext());
    }
}

class AgentConfig
{
    public string HubIp { get; set; } = "";   // vide = découverte automatique (broadcast)
    public string Token { get; set; } = "";   // optionnel, doit être identique sur le hub
    public string DofusPath { get; set; } = ""; // programme lancé par « Lancer Dofus » (vide = Ankama Launcher)
    public string HubName { get; set; } = "";   // PC du hub appairé
    public string HubKey { get; set; } = "";    // clé d'appairage (base64) : messages signés, copier-coller et interfaces chiffrés
    public string Theme { get; set; } = "";     // thème du hub (reçu avec l'accusé) : fenêtre de mise à jour assortie

    static string FilePath => Path.Combine(AppPaths.Dir, "agent.json");

    public static AgentConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        var cfg = new AgentConfig();
        cfg.Save();
        return cfg;
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); } catch { }
    }
}

/// Petite fenêtre quasi invisible (1 px, presque transparente) qui prend le focus entre les tours.
class DecoyForm : Form
{
    public DecoyForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(0, 0);
        Size = new Size(1, 1);
        MinimumSize = new Size(1, 1);
        Opacity = 0.01;
        Text = "DTF-Decoy";
        BackColor = Color.Black;
    }

    protected override bool ShowWithoutActivation => false;
}

/// Fenêtre cachée qui reçoit les messages du shell : clignotements et activations de fenêtres.
sealed class ShellWatcher : NativeWindow, IDisposable
{
    const int HSHELL_FLASH = 0x8006;
    readonly uint _shellMsg;
    public event Action<IntPtr>? Flash;

    public ShellWatcher()
    {
        CreateHandle(new CreateParams { Caption = "DTF-ShellWatcher" });
        _shellMsg = RegisterWindowMessage("SHELLHOOK");
        RegisterShellHookWindow(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (_shellMsg != 0 && m.Msg == (int)_shellMsg && (int)m.WParam.ToInt64() == HSHELL_FLASH)
            Flash?.Invoke(m.LParam);
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        DeregisterShellHookWindow(Handle);
        DestroyHandle();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint RegisterWindowMessage(string msg);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterShellHookWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DeregisterShellHookWindow(IntPtr hwnd);
}

class AgentContext : ApplicationContext
{
    readonly AgentConfig _cfg = AgentConfig.Load();
    readonly FileLog _log = new("agent.log");
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _status;
    readonly DecoyForm _decoy = new();
    readonly ShellWatcher _shell = new();
    readonly ClipWatcher _clip = new();
    readonly Control _ui = new();
    readonly UdpClient _udp;
    readonly Dedup _dedup = new();
    readonly Native.WinEventDelegate _fgProc;
    readonly IntPtr _fgHook;
    readonly System.Windows.Forms.Timer _helloTimer = new() { Interval = 2000 };

    IPEndPoint? _hub;
    bool _armed;
    DateTime _armedAt;
    DateTime _lastHubContact = DateTime.MinValue;

    public AgentContext()
    {
        _ui.CreateControl();
        _ = _ui.Handle;
        _decoy.Show();
        _decoy.Hide();

        _status = new ToolStripMenuItem("Hub : recherche...") { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Appairer avec le hub", null, (_, _) => StartPairing(""));
        menu.Items.Add("Appairer avec un code...", null, (_, _) => AskPairCode());
        menu.Items.Add("IP du hub...", null, (_, _) => AskHubIp());
        menu.Items.Add("Programme Dofus...", null, (_, _) => AskDofusPath());
        var startup = new ToolStripMenuItem("Démarrer avec Windows") { Checked = StartupEnabled(), CheckOnClick = true };
        startup.CheckedChanged += (_, _) => SetStartup(startup.Checked);
        menu.Items.Add(startup);
        menu.Items.Add("Rechercher les mises à jour", null, (_, _) => _ = CheckUpdates());
        menu.Items.Add("Ouvrir le journal", null, (_, _) => OpenLog());
        menu.Items.Add("Quitter", null, (_, _) => ExitThread());
        _tray = new NotifyIcon { Icon = AppIcon.Get(small: true), Text = "LuSoft - Agent", ContextMenuStrip = menu, Visible = true };

        _udp = Protocol.Listen(Protocol.AgentPort);
        ApplyHubIp();
        _ = ReceiveLoop();

        _fgProc = OnForeground;
        _fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
                                         IntPtr.Zero, _fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        _shell.Flash += OnFlash;

        // texte copié ici (Ctrl+C dans le stream) : envoyé au hub tant qu'il répond
        _clip.Copied += text =>
        {
            // seulement vers le hub appairé, chiffré (sinon un appareil du réseau pourrait le lire)
            if (_hub == null || HubKey is not { } key || DateTime.Now - _lastHubContact > TimeSpan.FromSeconds(10)) return;
            var cm = NewMsg("clip");
            cm.Text = Secure.Seal(key, text);
            Secure.Sign(cm, key);
            _ = Protocol.SendAsync(_udp, cm, _hub, repeat: 2);
        };

        _helloTimer.Tick += (_, _) => SendHello();
        _helloTimer.Start();        SendHello();

        _log.Write($"Agent v{Updater.Current} ({Updater.Status}) démarré sur {Environment.MachineName}. IP du hub : {(_hub != null ? _hub.Address.ToString() : "automatique")}. Journal : {_log.PathOnDisk}");
    }

    void ApplyHubIp()
    {
        _hub = IPAddress.TryParse(_cfg.HubIp, out var ip) ? new IPEndPoint(ip, Protocol.HubPort) : null;
    }

    void AskHubIp()
    {
        string? asked = CodeDialog.Ask("LuSoft - IP du hub",
            "Adresse IP du PC qui fait tourner le hub (ex : son IP Tailscale 100.x.x.x). Laisse vide pour la recherche automatique sur le réseau local.",
            _cfg.HubIp);
        if (asked == null) return; // Annuler : on garde l'adresse actuelle
        string value = asked;
        if (value.Length > 0 && !IPAddress.TryParse(value, out _))
        {
            MessageBox.Show("Adresse IP invalide.", "LuSoft");
            return;
        }
        _cfg.HubIp = value;
        _cfg.Save();
        ApplyHubIp();
        _log.Write($"IP du hub : {(value.Length > 0 ? value : "automatique")}");
        SendHello();
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "LuSoft-Agent";

    static bool StartupEnabled()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(RunName) is string;
    }

    void SetStartup(bool on)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) k.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue(RunName, false);
            _log.Write(on ? $"Démarrage avec Windows activé ({Environment.ProcessPath})." : "Démarrage avec Windows désactivé.");
        }
        catch (Exception ex) { _log.Write("Démarrage avec Windows : " + ex.Message); }
    }

    void OpenLog()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_log.PathOnDisk) { UseShellExecute = true }); } catch { }
    }

    Msg NewMsg(string type) => new() { T = type, Pc = Environment.MachineName, Token = _cfg.Token };

    /// Clé d'appairage avec le hub, ou null si l'agent n'est pas appairé.
    byte[]? HubKey
    {
        get
        {
            try { var b = Convert.FromBase64String(_cfg.HubKey); return b.Length == 32 ? b : null; } catch { return null; }
        }
    }

    /// Envoie au hub (signé si appairé) : à son adresse connue, sinon sur tout le réseau local.
    void SendToHub(Msg m, int repeat, bool alsoBroadcast)
    {
        if (HubKey is { } key) Secure.Sign(m, key);
        if (_hub != null) _ = Protocol.SendAsync(_udp, m, _hub, repeat);
        if (_hub == null || alsoBroadcast) _ = Protocol.BroadcastAsync(_udp, m, Protocol.HubPort, repeat);
    }

    // ---------- Appairage ----------

    ECDiffieHellman? _pairKeys;
    string? _pairCode, _pairPub, _pairId;
    DateTime _pairUntil;

    void AskPairCode()
    {
        string? value = CodeDialog.Ask("LuSoft - Appairer avec le hub",
            "Sur le PC du hub : onglet PC distants → bouton « Appairer » sur la carte de ce PC. Tape ici le code à 6 chiffres affiché.",
            ok: "Appairer", code: true);
        if (string.IsNullOrWhiteSpace(value)) return;
        if (Secure.CleanCode(value) is not { } code) { MessageBox.Show("Le code doit faire 6 chiffres.", "LuSoft"); return; }
        StartPairing(code);
    }

    internal void StartPairing(string code)
    {
        _pairKeys?.Dispose();
        _pairKeys = Secure.NewKeyPair();
        _pairCode = code;
        _pairPub = Secure.PublicKey(_pairKeys);
        bool click = code.Length == 0; // sans code : l'utilisateur accepte sur le hub (le hub coupe à 55 s)
        int wait = click ? 60 : 30;
        _pairUntil = DateTime.Now.AddSeconds(wait);
        var m = NewMsg("pair1");
        _pairId = m.Id;
        m.Text = _pairPub;
        m.Port = Protocol.AgentPort;
        m.Char = Secure.Proof(code, "pair1", m.Pc, _pairPub, m.Id);
        // envoyé à l'adresse du hub connue et sur le réseau local : le hub qui affiche ce code répond
        if (_hub != null) _ = Protocol.SendAsync(_udp, m, _hub, repeat: 3);
        _ = Protocol.BroadcastAsync(_udp, m, Protocol.HubPort, repeat: 3);
        string fp = Secure.Fingerprint(_pairPub);
        _log.Write(click ? $"Appairage : demande envoyée (code de comparaison {fp}), accepte-la sur le PC du hub si le même code y est affiché..."
                         : "Appairage : code envoyé au hub, en attente de sa réponse...");
        if (click) _tray.ShowBalloonTip(15000, "LuSoft", $"Code de comparaison : {fp}\nSur le PC du hub, clique « Accepter » seulement s'il affiche ce code (1 minute).", ToolTipIcon.Info);
        string id = m.Id;
        var t = new System.Windows.Forms.Timer { Interval = wait * 1000 };
        t.Tick += (_, _) =>
        {
            t.Dispose();
            if (_pairId != id) return; // déjà appairé (avec code), ou une autre demande a pris le relais
            bool done = _pairedPub != null; // en un clic : appairé, la surveillance des réponses en double s'arrête
            ClearPairing();
            if (done) return;
            _log.Write(click ? "Appairage : pas de réponse du hub (refusé, pas vu, ou hub pas à jour)." : "Appairage : pas de réponse du hub (code faux ou expiré ?).");
            _tray.ShowBalloonTip(5000, "LuSoft", click ? "Appairage échoué : la demande n'a pas été acceptée sur le hub." : "Appairage échoué : vérifie le code affiché par le hub et recommence.", ToolTipIcon.Warning);
        };
        t.Start();
    }

    void ClearPairing()
    {
        _pairKeys?.Dispose();
        _pairKeys = null;
        _pairCode = _pairPub = _pairId = _pairedPub = null;
    }

    string? _pairedPub; // en un clic : clé publique du hub retenue, pour repérer une 2e réponse différente

    /// Réponse du hub : sa clé publique + preuve qu'il connaît le même code.
    void HandlePair2(Msg m, IPAddress from)
    {
        if (_pairKeys == null || _pairCode == null || _pairPub == null || DateTime.Now > _pairUntil) return;
        string hubPub = m.Text ?? "";
        if (hubPub.Length is 0 or > 400 || string.IsNullOrEmpty(m.Pc)) return;
        if (!Secure.ProofOk(m.Char, _pairCode, "pair2", m.Pc, hubPub, _pairPub)) return;
        bool click = _pairCode.Length == 0;
        if (_pairedPub != null)
        {
            // sans code, n'importe quel appareil du réseau peut répondre : deux hubs différents ont répondu,
            // impossible de savoir lequel est le vrai, donc aucun n'est gardé
            if (hubPub == _pairedPub) return;
            _cfg.HubKey = _cfg.HubName = "";
            _cfg.Save();
            ClearPairing();
            _log.Write($"Appairage annulé : deux hubs différents ont répondu (dont {from}). Recommence avec « Appairer avec un code... ».");
            _tray.ShowBalloonTip(8000, "LuSoft", "Conflit d'appairage : deux hubs ont répondu. Recommence avec « Appairer avec un code... ».", ToolTipIcon.Warning);
            return;
        }
        var key = Secure.SharedKey(_pairKeys, hubPub, _pairCode);
        if (key == null) return;
        _cfg.HubKey = Convert.ToBase64String(key);
        _cfg.HubName = m.Pc.Length > 64 ? m.Pc[..64] : m.Pc;
        _cfg.Save();
        if (click) _pairedPub = hubPub; // on garde l'écoute jusqu'à la fin du délai
        else ClearPairing();
        if (string.IsNullOrEmpty(_cfg.HubIp)) _hub = new IPEndPoint(from, Protocol.HubPort);
        _log.Write($"Appairé avec le hub {_cfg.HubName} ({from}) : échanges signés, copier-coller et interfaces chiffrés.");
        _tray.ShowBalloonTip(4000, "LuSoft", $"Appairé avec le hub {_cfg.HubName}.", ToolTipIcon.Info);
        SendHello();
    }

    DateTime _lastRefusedLog = DateTime.MinValue;

    void SendHello()
    {
        var chars = DofusWindows.Find().Select(c => new CharInfo { Name = c.Name, Class = c.Class }).ToList();
        var m = NewMsg("hello");
        m.Chars = chars;
        m.Port = Protocol.AgentPort;
        m.Ver = Updater.Short;
        m.Upd = Updater.Status.Length > 0 ? Updater.Status : "à jour";
        SendToHub(m, 1, alsoBroadcast: true);
        _charCount = chars.Count;
        UpdateStatus();
    }

    int _charCount;

    void UpdateStatus()
    {
        bool connected = DateTime.Now - _lastHubContact < TimeSpan.FromSeconds(10);
        string text = connected ? $"Hub : connecté ({_hub?.Address})"
                    : _hub != null ? $"Hub : pas de réponse de {_hub.Address}" : "Hub : recherche sur le réseau local...";
        text += $" - {_charCount} perso(s)";
        _status.Text = text;
        _tray.Text = text.Length > 63 ? text[..63] : text;
    }

    async Task ReceiveLoop()
    {
        while (true)
        {
            UdpReceiveResult r;
            try { r = await _udp.ReceiveAsync(); }
            catch (ObjectDisposedException) { return; } // agent en cours de fermeture
            catch { await Task.Delay(500); continue; }
            var m = Protocol.Decode(r.Buffer);
            if (m == null || m.Token != _cfg.Token || !_dedup.IsNew(m.Id)) continue;
            var from = r.RemoteEndPoint.Address;
            if (m.T == "pair2") { _ui.BeginInvoke(() => HandlePair2(m, from)); continue; }
            if (m.T is not ("arm" or "disarm" or "launch" or "update" or "ack" or "clip" or "presets")) continue;

            // Appairé : seuls les messages signés par le hub appairé comptent (sinon un appareil du réseau
            // pourrait se faire passer pour lui : détourner le copier-coller, écraser les interfaces...).
            var key = HubKey;
            string? refused = key == null ? null : m.Pc != _cfg.HubName ? "ce n'est pas le hub appairé" : Secure.Check(m, key);
            if (refused != null)
            {
                if (DateTime.Now - _lastRefusedLog > TimeSpan.FromSeconds(60))
                {
                    _lastRefusedLog = DateTime.Now;
                    _ui.BeginInvoke(() => _log.Write($"Message refusé de {from} : {refused}. S'il s'agit bien de ton hub, réappaire l'agent."));
                }
                continue;
            }
            // pas encore appairé : aucun ordre accepté (focus, lancement, mise à jour), seulement l'accusé de réception
            if (key == null && m.T != "ack") continue;
            if (m.T == "presets")
            {
                // dispositions d'interface Dofus du PC du hub : posées ici (Dofus fermé), réponse dans le journal du hub.
                // Seulement d'un hub appairé, chiffrées.
                if (key != null && m.Text is { Length: > 0 and <= 64_000 } sealedPresets && Secure.Open(key, sealedPresets) is { } packed)
                    _ui.BeginInvoke(() => Info(DofusPresets.Install(packed)));
                else if (key == null)
                    _ui.BeginInvoke(() => Info("Interfaces Dofus refusées : appaire d'abord l'agent avec le hub."));
                continue;
            }
            if (m.T == "clip")
            {
                // texte copié sur le PC du hub : posé ici, Ctrl+V dans le stream le colle. Seulement d'un hub appairé, chiffré.
                if (key != null && m.Text is { Length: > 0 and <= 16_000 } sealedClip
                    && Secure.Open(key, sealedClip) is { Length: > 0 and <= ClipWatcher.MaxChars } text)
                    _ui.BeginInvoke(() => { if (!_clip.Write(text)) _log.Write("Copier-coller : presse-papiers occupé par une autre appli, texte du hub non posé (recopie-le)."); });
                continue;
            }

            if (string.IsNullOrEmpty(_cfg.HubIp)) _hub = new IPEndPoint(r.RemoteEndPoint.Address, Protocol.HubPort);
            bool wasConnected = DateTime.Now - _lastHubContact < TimeSpan.FromSeconds(10);
            _lastHubContact = DateTime.Now;
            if (m.T == "ack")
            {
                bool sound = m.Text == "son"; // option du hub : son seulement pour le Dofus au premier plan
                if (sound != AudioFocus.Enabled) _ui.BeginInvoke(() => AudioFocus.SetEnabled(sound, withMoonlight: false));
                if (m.Char is "calm" or "gold" or "galaxy" or "monochrome" && m.Char is { } theme && theme != _cfg.Theme) _ui.BeginInvoke(() => { _cfg.Theme = theme; _cfg.Save(); });
                if (!wasConnected) _ui.BeginInvoke(() => { _log.Write($"Relié au hub ({r.RemoteEndPoint.Address})."); UpdateStatus(); });
                continue;
            }
            _ui.BeginInvoke(() =>
            {
                if (m.T == "arm") Arm();
                else if (m.T == "launch") LaunchDofus();
                else if (m.T == "update") _ = CheckUpdates();
                else Disarm(m.Char);
            });
        }
    }

    // ---------- Mises à jour à la demande (menu ou bouton du hub) ----------

    bool _checking;

    async Task CheckUpdates()
    {
        if (_checking) return;
        _checking = true;
        try
        {
            Info("Recherche de mise à jour de l'agent...");
            var task = Updater.CheckNowAsync("LuSoft-Agent");
            SendHello(); // le hub affiche « vérification… »
            if (await task)
            {
                Info("Agent mis à jour : redémarrage.");
                ExitThread();
                return;
            }
            Info($"Agent v{Updater.Short} : {Updater.Status}.");
            SendHello();
        }
        finally { _checking = false; }
    }

    // ---------- Lancement de Dofus (demandé par le hub) ----------

    void Info(string text)
    {
        _log.Write(text);
        var m = NewMsg("info");
        m.Text = text;
        SendToHub(m, 2, alsoBroadcast: false);
    }

    static string? FindDofusProgram(string configured)
    {
        if (File.Exists(configured)) return configured;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("Ankama Launcher"))
            try { if (p.MainModule?.FileName is { } f && File.Exists(f)) return f; } catch { }
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var f in new[]
        {
            Path.Combine(pf, "Ankama", "Ankama Launcher", "Ankama Launcher.exe"),
            Path.Combine(pf86, "Ankama", "Ankama Launcher", "Ankama Launcher.exe"),
            Path.Combine(local, "Programs", "Ankama Launcher", "Ankama Launcher.exe"),
            Path.Combine(local, "Programs", "zaap", "Ankama Launcher.exe"),
        })
            if (File.Exists(f)) return f;
        return null;
    }

    void LaunchDofus()
    {
        var running = DofusWindows.Find();
        if (running.Count > 0)
        {
            Native.ForceForeground(running[0].Hwnd);
            Info($"Dofus est déjà lancé ({running[0].Name}).");
            return;
        }
        string? path = FindDofusProgram(_cfg.DofusPath);
        if (path == null)
        {
            Info("Programme Dofus introuvable. Sur ce PC : clic droit sur l'icône LuSoft - Agent → « Programme Dofus... ».");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! });
            Info($"Lancement de {Path.GetFileNameWithoutExtension(path)}.");
        }
        catch (Exception ex) { Info($"Impossible de lancer {path} : {ex.Message}"); }
    }

    void AskDofusPath()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Programme à lancer pour Dofus (Ankama Launcher, Dofus.exe ou un raccourci)",
            Filter = "Programmes et raccourcis|*.exe;*.lnk|Tous les fichiers|*.*",
            DereferenceLinks = false,
        };
        if (File.Exists(_cfg.DofusPath)) dlg.FileName = _cfg.DofusPath;
        if (dlg.ShowDialog() != DialogResult.OK) return;
        _cfg.DofusPath = dlg.FileName;
        _cfg.Save();
        _log.Write($"Programme Dofus : {dlg.FileName}");
    }

    void Arm()
    {
        var chars = DofusWindows.Find();
        if (chars.Count == 0) { _log.Write("ARM ignoré : aucune fenêtre Dofus."); return; }

        _decoy.Show();
        bool ok = false;
        for (int i = 0; i < 5 && !ok; i++)
        {
            ok = Native.ForceForeground(_decoy.Handle);
            if (!ok) Thread.Sleep(40);
        }
        _armed = ok;
        _armedAt = DateTime.Now;
        _log.Write(ok ? "ARM : leurre au premier plan, en attente de l'autofocus Dofus." : "ARM : impossible de mettre le leurre au premier plan.");
        if (!ok) _decoy.Hide();
    }

    void Disarm(string? charName)
    {
        bool wasArmed = _armed;
        _armed = false;
        _decoy.Hide();
        var chars = DofusWindows.Find();
        var target = chars.FirstOrDefault(c => c.Name == charName) ?? chars.FirstOrDefault();
        if (target != null && Native.GetForegroundWindow() != target.Hwnd)
            Native.ForceForeground(target.Hwnd);
        string waited = wasArmed ? $" (leurre posé pendant {(DateTime.Now - _armedAt).TotalSeconds:0} s sans signal de Dofus)" : "";
        _log.Write($"DISARM : focus rendu à {target?.Name ?? "(aucun Dofus)"}.{waited}");
    }

    static string? DofusName(IntPtr hwnd) =>
        Native.ClassName(hwnd) == "UnityWndClass" ? DofusWindows.Parse(Native.Title(hwnd))?.name : null;

    void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        AudioFocus.OnForeground(hwnd); // son : seulement le Dofus au premier plan (si le hub l'a demandé)
        if (!_armed || hwnd == _decoy.Handle) return;
        var name = DofusName(hwnd);
        if (name == null)
        {
            _log.Write($"  (leurre posé) premier plan -> \"{Native.Title(hwnd)}\" [{Native.ClassName(hwnd)}]");
            return;
        }
        Turn(name, "passé au premier plan");
    }

    void OnFlash(IntPtr hwnd)
    {
        var name = DofusName(hwnd);
        if (name == null) return;
        if (_armed) Turn(name, "clignote (Windows lui a refusé le premier plan)");
        else _log.Write($"  {name} clignote (leurre non posé, ignoré).");
    }

    void Turn(string name, string how)
    {
        _armed = false;
        _decoy.Hide();
        _log.Write($"TOUR : {name} {how}. Hub prévenu.");

        var m = NewMsg("turn");
        m.Char = name;
        // Envoi direct au hub d'abord (plus rapide), diffusion ensuite au cas où.
        SendToHub(m, 3, alsoBroadcast: true);
    }

    protected override void ExitThreadCore()
    {
        if (_fgHook != IntPtr.Zero) Native.UnhookWinEvent(_fgHook);
        AudioFocus.SetEnabled(false, withMoonlight: false); // agent fermé : chaque Dofus retrouve son son
        _shell.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _udp.Dispose();
        base.ExitThreadCore();
    }
}
