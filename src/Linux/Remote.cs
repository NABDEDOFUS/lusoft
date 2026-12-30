using System.Net;
using System.Net.Sockets;

namespace DofusTurnFocus.Hub;

/// Un PC distant : LuSoft-Agent (Windows) tourne dessus, son écran arrive ici par Moonlight.
public sealed class AgentState
{
    public string Pc = "";
    public IPEndPoint Endpoint = new(IPAddress.Loopback, Protocol.AgentPort);
    public List<CharInfo> Chars = new();
    public DateTime LastSeen;
    public string Moonlight = "";         // id KWin de sa fenêtre Moonlight ("" : pas trouvée)
    public string? LastChar;
    public string? Version, UpdateStatus; // envoyés par l'agent
    public string? ClipSent;              // dernier texte du presse-papiers que ce PC a déjà (envoyé ou reçu)
    public bool ClipWarned;
    public bool Online => DateTime.Now - LastSeen < TimeSpan.FromSeconds(8);
}

/// PC distants : même protocole et mêmes règles que Hub/HubCore.cs (Windows), les fenêtres Moonlight venant de KWin.
/// Tout s'exécute sur le fil GTK ; seule l'attente des paquets est ailleurs.
public sealed class Remote : IDisposable
{
    readonly HubConfig _cfg;
    readonly FileLog _log;
    readonly KWinLink _kwin;
    // doublons retenus seulement après la signature : de faux messages ne peuvent pas vider la liste pour rejouer un vrai
    readonly Dedup _dedup = new(), _pairDedup = new();
    UdpClient? _udp;
    string _sig = "";

    public Dictionary<string, AgentState> Agents { get; } = new();
    /// Un PC distant apparaît, disparaît ou change (persos, appairage, fenêtre Moonlight).
    public event Action? Changed;
    public event Action<string>? Paired;

    public Remote(HubConfig cfg, FileLog log, KWinLink kwin) { _cfg = cfg; _log = log; _kwin = kwin; }

    /// Écoute les agents (UDP 47810) ; port refusé : le reste du hub marche quand même.
    public void Start()
    {
        try { _udp = Protocol.Listen(Protocol.HubPort); }
        catch (SocketException ex) { _log.Write($"PC distants : port UDP {Protocol.HubPort} indisponible ({ex.Message})."); return; }
        _ = ReceiveLoop(_udp);
        GLib.Functions.TimeoutAdd(0, 2000, () => { if (_udp != null) Refresh(); return _udp != null; }); // un agent qui se tait passe hors ligne
    }

    public void Dispose() { _udp?.Dispose(); _udp = null; }

    /// Persos des PC distants connectés.
    public IEnumerable<(string Pc, CharInfo Char)> Chars() =>
        Agents.Values.Where(a => a.Online).SelectMany(a => a.Chars.Select(c => (a.Pc, c)));

    void Refresh()
    {
        // aucun PC distant enregistré : on reprend l'IP du premier agent connecté
        if (_cfg.Remotes.Count == 0 && Agents.Values.FirstOrDefault(a => a.Online) is { } first)
        {
            string ip = first.Endpoint.Address.ToString();
            _cfg.Remotes.Add(new RemoteTarget { Host = ip });
            _cfg.RemoteHost = ip;
            _cfg.Save();
            _log.Write($"PC distant enregistré automatiquement : {ip} ({first.Pc})");
        }
        string sig = string.Join("|", Agents.Values.Select(a => $"{a.Pc}/{a.Online}/{a.Endpoint.Address}/{string.Join(",", a.Chars.Select(c => c.Name + c.Class))}/{Resolve(a)}/{NeedsPairing(a.Pc)}/{a.Version}/{a.UpdateStatus}"));
        if (sig == _sig) return;
        _sig = sig;
        Changed?.Invoke();
    }

    // ---------- Fenêtres Moonlight ----------

    /// Fenêtre Moonlight de ce PC distant : celle déjà connue, sinon celle au titre mémorisé, sinon la seule ouverte. "" si aucune.
    public string Resolve(AgentState agent)
    {
        var windows = _kwin.Moonlights;
        if (windows.Any(w => w.Id == agent.Moonlight)) return agent.Moonlight;
        agent.Moonlight = "";
        if (_cfg.MoonlightTitleByPc.TryGetValue(agent.Pc, out var title)) agent.Moonlight = windows.FirstOrDefault(w => w.Title == title)?.Id ?? "";
        if (agent.Moonlight.Length == 0 && windows.Count == 1 && Agents.Values.Count(a => a.Online) <= 1) agent.Moonlight = windows[0].Id;
        return agent.Moonlight;
    }

    /// Associe à ce PC la seule fenêtre Moonlight ouverte, sinon celle sur laquelle on clique dans les 3 secondes.
    public async Task AssignAsync(string pc)
    {
        for (int s = 3; s > 0 && _kwin.Moonlights.Count > 1; s--)
        {
            _log.Write($"Clique sur la fenêtre Moonlight de {pc}... ({s})");
            await Task.Delay(1000);
        }
        var all = _kwin.Moonlights;
        var w = all.Count == 1 ? all[0] : all.FirstOrDefault(x => x.Id == _kwin.Active);
        if (w == null || !Agents.TryGetValue(pc, out var agent)) { _log.Write("Association annulée : aucune fenêtre Moonlight au premier plan."); return; }
        agent.Moonlight = w.Id;
        _cfg.MoonlightTitleByPc[pc] = w.Title;
        _cfg.Save();
        _log.Write($"Fenêtre « {w.Title} » associée à {pc}.");
        Refresh();
    }

    /// Perso distant dont la fenêtre Moonlight est au premier plan.
    public (string Pc, string? Char)? Front()
    {
        string active = _kwin.Active;
        return Agents.Values.FirstOrDefault(a => a.Online && Resolve(a) is { Length: > 0 } ml && ml == active) is { } agent ? (agent.Pc, agent.LastChar) : null;
    }

    /// Fenêtre Moonlight à activer pour jouer ce perso ; null si elle est déjà devant (on change juste de perso là-bas) ou introuvable.
    public string? Focus(string pc, string name)
    {
        if (!Agents.TryGetValue(pc, out var agent)) return null;
        agent.LastChar = name;
        string ml = Resolve(agent);
        if (ml.Length == 0) { _log.Write($"Fenêtre Moonlight introuvable pour {pc}. Options → PC distants → « Associer Moonlight »."); return null; }
        if (_kwin.Active != ml) return ml; // le suivi du premier plan enverra « disarm »
        Send(agent, new Msg { T = "disarm", Char = name });
        return null;
    }

    int _frontPid; // processus Moonlight au premier plan (0 : une autre fenêtre)

    /// Fenêtre active changée : l'agent rend le focus à Dofus quand on arrive sur son stream, et pose son leurre quand on le quitte.
    public void OnWindows()
    {
        string now = _kwin.Active;
        var windows = _kwin.Moonlights;
        int pid = windows.FirstOrDefault(w => w.Id == now)?.Pid ?? 0;
        foreach (var agent in Agents.Values.Where(a => a.Online))
        {
            // Moonlight a deux fenêtres (liste des PC et stream) : passer de l'une à l'autre, c'est rester sur ce PC
            string ml = Resolve(agent);
            if (windows.FirstOrDefault(w => w.Id == ml) is not { } mw) continue;
            bool isNow = pid != 0 && pid == mw.Pid, wasPrev = _frontPid != 0 && _frontPid == mw.Pid;
            if (isNow) agent.Moonlight = now;
            if (isNow == wasPrev) continue;
            if (!IsPaired(agent.Pc))
            {
                if (_keyMissingWarned.Add(agent.Pc)) _log.Write($"Focus auto impossible avec {agent.Pc} : PC non appairé (Options → PC distants → « Appairer »).");
                continue;
            }
            if (isNow)
            {
                Send(agent, new Msg { T = "disarm", Char = agent.LastChar });
                _log.Write($"Moonlight ({agent.Pc}) au premier plan -> DISARM envoyé.");
                if (_cfg.ShareClipboard) _ = SendCurrentClip(agent); // ce qui est copié ici est prêt pour Ctrl+V là-bas
            }
            else if (_cfg.AutoFocus)
            {
                Send(agent, new Msg { T = "arm" });
                _log.Write($"Moonlight ({agent.Pc}) quittée -> ARM envoyé.");
            }
        }
        _frontPid = pid;
    }

    // ---------- Presse-papiers partagé ----------

    async Task SendCurrentClip(AgentState agent) => SendClip(agent, await ClipWatcher.ReadAsync());

    /// Envoie le texte copié ici, s'il ne l'a pas déjà. Seulement vers un PC appairé, et chiffré.
    void SendClip(AgentState agent, string? text)
    {
        if (!_cfg.ShareClipboard || text is not { Length: > 0 and <= ClipWatcher.MaxChars } || text == agent.ClipSent) return;
        if (KeyOf(agent.Pc) is not { } key)
        {
            if (!agent.ClipWarned) { agent.ClipWarned = true; _log.Write($"Copier-coller avec {agent.Pc} bloqué : appaire d'abord ce PC."); }
            return;
        }
        agent.ClipSent = text;
        Send(agent, new Msg { T = "clip", Text = Secure.Seal(key, text) });
    }

    /// Copie faite dans un onglet du hub : renvoyée même si ce PC l'avait déjà, tout de suite si son stream est devant (sinon au retour dessus).
    public void PushClip(string text)
    {
        foreach (var agent in Agents.Values.Where(a => a.Online))
        {
            agent.ClipSent = null;
            if (Resolve(agent) is { Length: > 0 } ml && ml == _kwin.Active) SendClip(agent, text);
        }
    }

    // ---------- Appairage et signature ----------

    byte[]? KeyOf(string pc)
    {
        if (!_cfg.AgentKeys.TryGetValue(pc, out var k)) return null;
        try { var b = Convert.FromBase64String(k); return b.Length == 32 ? b : null; } catch { return null; }
    }

    public bool IsPaired(string pc) => KeyOf(pc) != null;

    readonly HashSet<string> _badKey = new(); // PC dont les signatures ne passent plus : clés différentes des deux côtés
    readonly HashSet<string> _keyMissingWarned = new();
    public bool NeedsPairing(string pc) => !IsPaired(pc) || _badKey.Contains(pc);

    string? _pairCode;
    DateTime _pairUntil;
    int _pairFails;

    /// Un code est affiché et encore valable.
    public bool Pairing => _pairCode != null && DateTime.Now < _pairUntil;

    /// Nouveau code valable 2 minutes, pour un seul PC ; l'agent ouvre la case où le taper (le code ne passe jamais par le réseau).
    public string StartPairing(string pc)
    {
        _pairCode = Secure.NewCode();
        _pairUntil = DateTime.Now.AddMinutes(2);
        _pairFails = 0;
        _log.Write("Appairage : code affiché 2 minutes, à taper sur le PC distant.");
        if (_udp != null && Agents.TryGetValue(pc, out var agent))
            _ = Protocol.SendAsync(_udp, new Msg { T = "pairask", Pc = Environment.MachineName, Token = _cfg.Token }, agent.Endpoint, repeat: 2);
        return _pairCode;
    }

    public void StopPairing() => _pairCode = null;

    /// Demande d'appairage d'un agent : clé publique + preuve qu'il connaît le code.
    void HandlePair(Msg m, IPAddress from)
    {
        string pc = Cap(m.Pc, MaxName) ?? "", agentPub = m.Text ?? "";
        if (pc.Length == 0 || agentPub.Length is 0 or > 400 || _pairCode is not { } code) return;
        if (!Pairing) { _log.Write("Appairage : code expiré, recommence."); StopPairing(); return; }
        if (!Secure.ProofOk(m.Char, code, "pair1", pc, agentPub, m.Id))
        {
            _log.Write($"Appairage : code faux reçu de {pc} ({from}).");
            if (++_pairFails >= 3) { _log.Write("Appairage annulé après 3 codes faux."); StopPairing(); } // pas de devinette
            return;
        }
        using var mine = Secure.NewKeyPair();
        if (Secure.SharedKey(mine, agentPub, code) is not { } key) return;
        string hubPub = Secure.PublicKey(mine);
        _cfg.AgentKeys[pc] = Convert.ToBase64String(key);
        _cfg.Save();
        _keyMissingWarned.Remove(pc);
        _badKey.Remove(pc);
        StopPairing();
        var reply = new Msg { T = "pair2", Pc = Environment.MachineName, Text = hubPub, Token = _cfg.Token };
        reply.Char = Secure.Proof(code, "pair2", reply.Pc, hubPub, agentPub);
        var to = new IPEndPoint(from, m.Port > 0 ? m.Port : Protocol.AgentPort);
        if (_udp != null) _ = Protocol.SendAsync(_udp, reply, to, repeat: 3);
        if (Agents.TryGetValue(pc, out var a))
        {
            // demande arrivée par diffusion alors que l'agent parle au hub par une autre adresse (Tailscale) : on répond aussi là
            if (_udp != null && !a.Endpoint.Equals(to) && !IPAddress.IsLoopback(a.Endpoint.Address)) _ = Protocol.SendAsync(_udp, reply, a.Endpoint, repeat: 3);
            a.ClipWarned = false;
        }
        _log.Write($"Appairage réussi avec {pc} : leurs échanges sont maintenant signés, le copier-coller et les interfaces sont chiffrés.");
        Paired?.Invoke(pc);
        Refresh();
    }

    /// Complète, signe et envoie. Un PC non appairé ne reçoit que l'accusé de réception, jamais un ordre.
    void Send(AgentState agent, Msg m)
    {
        m.Pc = Environment.MachineName;
        m.Token = _cfg.Token;
        var key = KeyOf(agent.Pc);
        if (_udp == null || key == null && m.T != "ack") return;
        if (key != null) Secure.Sign(m, key);
        _ = Protocol.SendAsync(_udp, m, agent.Endpoint, repeat: 2);
    }

    // ---------- Messages reçus ----------

    async Task ReceiveLoop(UdpClient udp)
    {
        while (true)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { return; } // hub en cours de fermeture
            catch { await Task.Delay(500).ConfigureAwait(false); continue; }
            if (Protocol.Decode(r.Buffer) is { } m && m.Token == _cfg.Token) WebHost.Run(() => Handle(m, r.RemoteEndPoint.Address));
        }
    }

    const int MaxAgents = 16, MaxChars = 16, MaxName = 64, MaxText = 500;
    DateTime _lastRefusedLog = DateTime.MinValue;

    static string? Cap(string? s, int max) => s == null ? null : s.Length > max ? s[..max] : s;

    internal void Handle(Msg m, IPAddress from)
    {
        if (m.T == "pair1") { if (_pairDedup.IsNew(m.Id)) HandlePair(m, from); return; }

        // PC appairé : seuls ses messages signés comptent (sinon un appareil du réseau pourrait se faire passer pour lui).
        // Vérifié avant toute retouche du message (la signature porte dessus).
        var key = m.Pc != null ? KeyOf(m.Pc) : null;
        if (key != null && Secure.Check(m, key) is { } why)
        {
            _badKey.Add(m.Pc!);
            if (DateTime.Now - _lastRefusedLog > TimeSpan.FromSeconds(60))
            {
                _lastRefusedLog = DateTime.Now;
                _log.Write($"Message refusé « {Cap(m.Pc, MaxName)} » ({from}) : {why}. S'il s'agit bien de ce PC, réappaire-le.");
            }
            return;
        }
        // PC non appairé : seule la découverte (hello) est acceptée
        if (key == null && m.T != "hello" || key != null && !_dedup.IsNew(m.Id)) return;
        if (key != null) _badKey.Remove(m.Pc!); // un message mal signé venu d'ailleurs ne fait plus croire à un appairage perdu
        if (key == null && !string.IsNullOrEmpty(m.Mac) && m.Pc is { Length: > 0 and <= MaxName } signedPc && _keyMissingWarned.Add(signedPc))
            _log.Write($"{signedPc} est appairé avec un autre hub (ou ce hub a perdu la clé) : clique « Appairer » (Options → PC distants).");

        // tailles et nombres bornés : un appareil du réseau ne peut pas gonfler la mémoire ni hub.json
        m.Pc = Cap(m.Pc, MaxName)!; m.Char = Cap(m.Char, MaxName);
        m.Ver = Cap(m.Ver, 20); m.Upd = Cap(m.Upd, 80);
        if (m.T == "clip")
        {
            // copié sur un PC distant (Ctrl+C dans Moonlight)
            if (key == null || !_cfg.ShareClipboard || m.Text is not { Length: > 0 and <= 16_000 } sealedText
                || Secure.Open(key, sealedText) is not { Length: > 0 and <= ClipWatcher.MaxChars } text
                || !Agents.TryGetValue(m.Pc, out var src) || !src.Online) return;
            src.LastSeen = DateTime.Now;
            src.ClipSent = text; // il l'a déjà : inutile de le lui renvoyer
            ClipWatcher.Set(text);
            return;
        }
        m.Text = Cap(m.Text, MaxText);
        m.Chars = m.Chars?.Where(c => c != null && !string.IsNullOrEmpty(c.Name) && c.Name.Length <= MaxName && (c.Class ?? "").Length <= MaxName)
                          .Select(c => new CharInfo { Name = c.Name, Class = c.Class ?? "" }).Take(MaxChars).ToList();
        if (string.IsNullOrEmpty(m.Pc)) return;
        if (!Agents.TryGetValue(m.Pc, out var agent))
        {
            if (Agents.Count >= MaxAgents)
            {
                if (Agents.Values.Where(a => !a.Online).OrderBy(a => a.LastSeen).FirstOrDefault() is not { } stale) return;
                Agents.Remove(stale.Pc);
            }
            Agents[m.Pc] = agent = new AgentState { Pc = m.Pc };
            _log.Write($"Agent détecté : {m.Pc} ({from})");
        }
        bool linkLocal = from.GetAddressBytes() is [169, 254, _, _];
        bool haveGood = agent.Endpoint.Address.GetAddressBytes() is not [169, 254, _, _] && !IPAddress.IsLoopback(agent.Endpoint.Address);
        if (!linkLocal || !haveGood) agent.Endpoint = new IPEndPoint(from, m.Port > 0 ? m.Port : Protocol.AgentPort);
        agent.LastSeen = DateTime.Now;

        switch (m.T)
        {
            case "hello":
                if (m.Chars != null) agent.Chars = m.Chars;
                agent.Version = m.Ver;
                agent.UpdateStatus = m.Upd;
                // accusé : l'agent se sait relié ; « son » : il ne laisse le son qu'au Dofus au premier plan ; Char : thème du hub
                Send(agent, new Msg { T = "ack", Text = SoundFocus.Wanted ? "son" : null, Char = _cfg.Theme });
                Refresh();
                break;
            case "info" when m.Text != null: _log.Write($"[{m.Pc}] {m.Text}"); break;
            case "turn":
                if (!_cfg.AutoFocus) { _log.Write($"Tour de {m.Char} ({m.Pc}) ignoré : focus auto coupé."); break; }
                agent.LastChar = m.Char ?? agent.LastChar;
                string ml = Resolve(agent);
                if (ml.Length > 0) _kwin.Activate(ml);
                _log.Write($"Tour de {m.Char} ({m.Pc}) : " + (ml.Length > 0 ? "fenêtre Moonlight au premier plan." : "fenêtre Moonlight introuvable."));
                break;
        }
    }

    // ---------- Actions (Options → PC distants) ----------

    /// Agent du PC saisi (nom ou IP) ; un surnom Moonlight ne se reconnaît que s'il n'y a qu'un agent.
    public AgentState? Find(string host) =>
        Agents.Values.FirstOrDefault(a => a.Pc.Equals(host, StringComparison.OrdinalIgnoreCase) || a.Endpoint.Address.ToString() == host)
        ?? (!IPAddress.TryParse(host, out _) && Agents.Count == 1 ? Agents.Values.First() : null);

    /// Ouvre le stream Moonlight. Sur l'autre PC, Vibeshine / Sunshine peut démarrer l'agent avec lui.
    public bool Connect(string host, string app)
    {
        host = host.Trim(); app = app.Trim();
        if (host.Length == 0) { _log.Write("Connexion : indique le nom ou l'IP du PC distant (celui que Moonlight connaît)."); return false; }
        if (app.Length == 0) app = "Desktop";
        if (FindMoonlight(_cfg.MoonlightExe) is not { } cmd) { _log.Write("Moonlight introuvable : installe-le depuis Discover (com.moonlight_stream.Moonlight)."); return false; }
        var target = _cfg.Remotes.FirstOrDefault(t => t.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
        if (target == null) { target = new RemoteTarget { Host = host }; _cfg.Remotes.Add(target); }
        target.App = app;
        _cfg.RemoteHost = host;
        _cfg.Save();
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(cmd[0]) { UseShellExecute = false };
            // --no-audio-on-host : le son du PC distant ne sort que sur ce PC
            foreach (var a in cmd.Skip(1).Concat(new[] { "stream", "--no-audio-on-host", host, app })) psi.ArgumentList.Add(a);
            System.Diagnostics.Process.Start(psi);
            _log.Write($"Connexion Moonlight : {host} / « {app} ».");
            return true;
        }
        catch (Exception ex) { _log.Write("Impossible de lancer Moonlight : " + ex.Message); return false; }
    }

    static string[]? FindMoonlight(string configured)
    {
        if (File.Exists(configured)) return new[] { configured };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':'))
            foreach (var name in new[] { "moonlight", "moonlight-qt" })
                if (dir.Length > 0 && File.Exists(Path.Combine(dir, name))) return new[] { Path.Combine(dir, name) };
        const string id = "com.moonlight_stream.Moonlight";
        string user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "flatpak");
        return new[] { "/var/lib/flatpak", user }.Any(r => Directory.Exists(Path.Combine(r, "app", id))) ? new[] { "flatpak", "run", id } : null;
    }

    public void Forget(string host)
    {
        if (_cfg.Remotes.RemoveAll(t => t.Host.Equals(host.Trim(), StringComparison.OrdinalIgnoreCase)) == 0) return;
        _cfg.RemoteHost = _cfg.Remotes.FirstOrDefault()?.Host ?? "";
        _cfg.Save();
        _log.Write($"PC distant oublié : {host}");
    }

    bool _launching;
    /// Lance Dofus sur le PC distant ; agent absent : ouvre d'abord le stream, puis l'attend 45 s.
    public async Task LaunchDofus(string host, string app)
    {
        if (_launching) return;
        _launching = true;
        try
        {
            var agent = host.Trim().Length > 0 ? Find(host.Trim()) : Agents.Values.FirstOrDefault(a => a.Online);
            if (agent is not { Online: true })
            {
                if (!Connect(host, app)) return;
                for (int i = 0; i < 45 && agent is not { Online: true }; i++) { await Task.Delay(1000); agent = Find(host.Trim()); }
                if (agent is not { Online: true }) { _log.Write("Lancer Dofus : l'agent n'a pas répondu (démarre-t-il avec le stream ?)."); return; }
            }
            if (!IsPaired(agent.Pc)) { _log.Write($"Lancer Dofus : appaire d'abord {agent.Pc}."); return; }
            Send(agent, new Msg { T = "launch" });
            _log.Write($"Lancer Dofus : demande envoyée à {agent.Pc}.");
        }
        finally { _launching = false; }
    }

    /// Copie les dispositions d'interface Dofus de ce PC sur le PC distant (il répond dans le journal).
    public void SendPresets(string pc)
    {
        if (!Agents.TryGetValue(pc, out var agent) || !agent.Online) { _log.Write($"Interfaces Dofus : {pc} n'est pas connecté."); return; }
        if (KeyOf(pc) is not { } key) { _log.Write($"Interfaces Dofus : appaire d'abord {pc}."); return; }
        // Dofus Linux range ce fichier dans le dossier Unity de l'utilisateur
        DofusPresets.PathOverride = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "unity3d/Ankama/Dofus/RELEASE/Shared/preset.json");
        var (packed, count, error) = DofusPresets.Pack();
        if (packed == null) { _log.Write("Interfaces Dofus : " + error + "."); return; }
        string sealedText = Secure.Seal(key, packed);
        if (sealedText.Length > 48_000) { _log.Write("Interfaces Dofus : fichier trop gros pour être envoyé."); return; }
        Send(agent, new Msg { T = "presets", Text = sealedText });
        _log.Write($"Interfaces Dofus : {count} disposition(s) envoyée(s) à {pc}…");
    }

    /// Demande aux agents connectés de chercher (et installer) une mise à jour.
    public void RequestUpdates()
    {
        foreach (var agent in Agents.Values.Where(a => a.Online))
            if (IsPaired(agent.Pc)) Send(agent, new Msg { T = "update" });
            else _log.Write($"Mise à jour de l'agent {agent.Pc} impossible d'ici : PC non appairé.");
    }
}
