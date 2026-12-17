using System.Net;
using System.Net.Sockets;

namespace DofusTurnFocus.Hub;

/// Un personnage : local (fenêtre Dofus sur ce PC) ou distant (via un agent + Moonlight).
public record Account(string Name, string Class, string? Pc, IntPtr LocalHwnd);

public class AgentState
{
    public string Pc = "";
    public IPEndPoint Endpoint = new(IPAddress.Loopback, Protocol.AgentPort);
    public List<CharInfo> Chars = new();
    public DateTime LastSeen;
    public IntPtr Moonlight;
    public string? LastChar;
    public string? Version, UpdateStatus; // envoyés par l'agent (null = agent trop ancien)
    public string? ClipSent;              // dernier texte du presse-papiers que ce PC a déjà (envoyé ou reçu)
    public bool ClipWarned;               // « appaire d'abord ce PC » déjà écrit dans le journal
    public bool Online => DateTime.Now - LastSeen < TimeSpan.FromSeconds(8);
}

/// Logique du hub : liste des comptes, focus, réseau, suivi du premier plan.
public sealed class HubCore : IDisposable
{
    readonly HubConfig _cfg;
    readonly FileLog _log;
    readonly Control _ui;
    readonly UdpClient _udp;
    readonly Dedup _dedup = new();
    readonly Native.WinEventDelegate _fgProc;
    readonly IntPtr _fgHook;
    IntPtr _lastFg;
    int _lastIndex;

    public Dictionary<string, AgentState> Agents { get; } = new();

    public HubCore(HubConfig cfg, FileLog log, Control ui)
    {
        _cfg = cfg;
        _log = log;
        _ui = ui;
        _udp = Protocol.Listen(Protocol.HubPort);
        _ = ReceiveLoop();

        _lastFg = Native.GetForegroundWindow();
        _fgProc = OnForeground;
        _fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
                                         IntPtr.Zero, _fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);

        AudioFocus.SetEnabled(_cfg.SoundFocus, withMoonlight: true);

        _clip = new ClipWatcher();
        _clip.Copied += text =>
        {
            // copié ici pendant que Moonlight est devant (ex. touche « copier la position » en jeu) : envoyé tout de suite
            var fg = Native.GetForegroundWindow();
            foreach (var agent in Agents.Values.Where(a => a.Online))
                if (ResolveMoonlight(agent) == fg) SendClip(agent, text);
        };
    }

    readonly ClipWatcher _clip;

    /// Copie explicite depuis un onglet du hub : on oublie ce que chaque PC distant est censé avoir
    /// (le texte a pu s'y perdre, ou y être écrasé), puis envoi tout de suite si son stream Moonlight est devant.
    /// Sinon il partira au retour sur Moonlight.
    public void PushClip(string text)
    {
        var fg = Native.GetForegroundWindow();
        foreach (var agent in Agents.Values.Where(a => a.Online))
        {
            agent.ClipSent = null;
            if (ResolveMoonlight(agent) == fg) SendClip(agent, text);
        }
    }

    // ---------- Presse-papiers partagé ----------

    /// Envoie le texte copié sur ce PC à l'agent, s'il ne l'a pas déjà (Ctrl+V dans Moonlight le collera là-bas).
    /// Seulement vers un PC appairé, et chiffré : sinon un appareil du réseau pourrait le lire.
    void SendClip(AgentState agent, string? text)
    {
        if (!_cfg.ShareClipboard || text == null || text == agent.ClipSent) return;
        var key = KeyOf(agent.Pc);
        if (key == null)
        {
            if (!agent.ClipWarned) { agent.ClipWarned = true; _log.Write($"Copier-coller avec {agent.Pc} bloqué : appaire d'abord ce PC (bouton « Appairer un PC »)."); }
            return;
        }
        agent.ClipSent = text;
        SendTo(agent, new Msg { T = "clip", Text = Secure.Seal(key, text) });
    }

    // ---------- Appairage et signature ----------

    /// Clé d'appairage d'un PC distant, ou null s'il n'est pas appairé.
    public byte[]? KeyOf(string pc)
    {
        if (!_cfg.AgentKeys.TryGetValue(pc, out var k)) return null;
        try { var b = Convert.FromBase64String(k); return b.Length == 32 ? b : null; } catch { return null; }
    }

    public bool IsPaired(string pc) => KeyOf(pc) != null;

    /// Complète, signe (si le PC est appairé) et envoie un message à l'agent.
    void SendTo(AgentState agent, Msg m)
    {
        m.Pc = Environment.MachineName;
        m.Token = _cfg.Token;
        var key = KeyOf(agent.Pc);
        if (key == null && m.T != "ack") return; // ordres seulement aux PC appairés (signés)
        if (key != null) Secure.Sign(m, key);
        _ = Protocol.SendAsync(_udp, m, agent.Endpoint, repeat: 2);
    }

    string? _pairCode;
    DateTime _pairUntil;
    int _pairFails;

    /// Prévient l'interface : code affiché (ou null quand il n'est plus valable), puis PC appairé.
    public event Action<string?>? PairCodeChanged;
    public event Action<string>? Paired;

    /// Nouveau code d'appairage valable 2 minutes, pour un seul PC.
    public string StartPairing()
    {
        _pairCode = Secure.NewCode();
        _pairUntil = DateTime.Now.AddMinutes(2);
        _pairFails = 0;
        _log.Write("Appairage : code affiché, valable 2 minutes. Sur le PC distant : clic droit sur l'icône de l'agent → « Appairer avec un code... » (ou « Appairer avec le hub » pour accepter ici, sans code).");
        PairCodeChanged?.Invoke(_pairCode);
        return _pairCode;
    }

    public void StopPairing()
    {
        if (_pairCode == null) return;
        _pairCode = null;
        PairCodeChanged?.Invoke(null);
    }

    /// Demande d'appairage d'un agent : clé publique + preuve qu'il connaît le code.
    void HandlePair(Msg m, IPAddress from)
    {
        string pc = Cap(m.Pc, MaxName) ?? "";
        string agentPub = m.Text ?? "";
        if (pc.Length == 0 || agentPub.Length is 0 or > 400) return;
        // appairage en un clic : l'agent n'a pas de code (preuve sur un code vide), on demande ici
        if (Secure.ProofOk(m.Char, "", "pair1", pc, agentPub, m.Id))
        {
            // nom de PC Windows seulement (pas de texte ajouté à la question), et jamais par-dessus un appairage existant :
            // sinon un appareil du réseau pourrait prendre le nom d'un PC connu et remplacer sa clé
            if (!System.Text.RegularExpressions.Regex.IsMatch(pc, @"^[A-Za-z0-9._-]{1,64}$")) return;
            if (IsPaired(pc))
            {
                if (_keyMissingWarned.Add("pair:" + pc))
                    _log.Write($"Appairage sans code refusé pour {pc} : ce PC est déjà appairé. Pour le refaire, bouton « Réappairer » sur sa carte (avec code).");
                return;
            }
            AskAccept(m, from, pc, agentPub);
            return;
        }
        if (_pairCode == null) return;
        if (DateTime.Now > _pairUntil) { _log.Write("Appairage : code expiré, recommence."); StopPairing(); return; }
        string code = _pairCode;
        if (!Secure.ProofOk(m.Char, code, "pair1", pc, agentPub, m.Id))
        {
            // code faux : 3 essais au plus, puis le code est annulé (pas de devinette)
            _log.Write($"Appairage : code faux reçu de {pc} ({from}).");
            if (++_pairFails >= 3) { _log.Write("Appairage annulé après 3 codes faux."); StopPairing(); }
            return;
        }
        CompletePair(m, from, pc, agentPub, code);
    }

    bool _asking;
    DateTime _nextAsk;

    /// Demande sans code : c'est l'utilisateur, ici, qui accepte ou refuse le PC (nom, adresse et code de comparaison affichés).
    void AskAccept(Msg m, IPAddress from, string pc, string agentPub)
    {
        // une question à la fois, et une pause après chaque réponse : un appareil du réseau ne peut pas en afficher en boucle
        if (_asking || DateTime.Now < _nextAsk) return;
        _asking = true;
        try
        {
            var asked = DateTime.Now;
            if (_ui.FindForm() is { } f) { if (f.WindowState == FormWindowState.Minimized) f.WindowState = FormWindowState.Normal; Native.ForceForeground(f.Handle); }
            using var ask = new ConfirmForm("LuSoft - Appairage",
                $"« {pc} » ({from}) demande à s'appairer avec ce hub.\n\nCode affiché sur ce PC : {Secure.Fingerprint(agentPub)}\n" +
                "Accepte seulement si tu viens de cliquer « Appairer avec le hub » sur ce PC et que le code est identique.",
                "Accepter", "Refuser");
            var r = ask.ShowDialog(_ui.FindForm());
            _nextAsk = DateTime.Now.AddSeconds(10);
            if (r != DialogResult.Yes) { _log.Write($"Appairage refusé : {pc} ({from})."); return; }
            // l'agent n'attend la réponse que 60 s
            if (DateTime.Now - asked > TimeSpan.FromSeconds(55)) { _log.Write($"Appairage avec {pc} : trop tard, recommence depuis ce PC."); return; }
            CompletePair(m, from, pc, agentPub, "");
        }
        finally { _asking = false; }
    }

    void CompletePair(Msg m, IPAddress from, string pc, string agentPub, string code)
    {
        using var mine = Secure.NewKeyPair();
        var key = Secure.SharedKey(mine, agentPub, code);
        if (key == null) return;
        string hubPub = Secure.PublicKey(mine);
        _cfg.AgentKeys[pc] = Convert.ToBase64String(key);
        _cfg.Save();
        _keyMissingWarned.Remove(pc);
        StopPairing();
        var reply = new Msg { T = "pair2", Pc = Environment.MachineName, Text = hubPub, Token = _cfg.Token };
        reply.Char = Secure.Proof(code, "pair2", reply.Pc, hubPub, agentPub);
        var to = new IPEndPoint(from, m.Port > 0 ? m.Port : Protocol.AgentPort);
        _ = Protocol.SendAsync(_udp, reply, to, repeat: 3);
        // la demande a pu arriver par diffusion (réseau local) alors que l'agent parle au hub par une autre adresse
        // (Tailscale) : son pare-feu ne laisse souvent passer que les réponses de celle-ci, donc on répond aussi là
        if (Agents.TryGetValue(pc, out var a))
        {
            if (!a.Endpoint.Equals(to) && !IPAddress.IsLoopback(a.Endpoint.Address)) _ = Protocol.SendAsync(_udp, reply, a.Endpoint, repeat: 3);
            a.ClipWarned = false;
        }
        _log.Write($"Appairage réussi avec {pc} : leurs échanges sont maintenant signés, le copier-coller et les interfaces sont chiffrés.");
        Paired?.Invoke(pc);
    }

    DateTime _lastRefusedLog = DateTime.MinValue;
    readonly HashSet<string> _keyMissingWarned = new();

    // ---------- Comptes ----------

    /// Persos du profil actif (ordre, cycle, roue, chef) : tous si aucun perso n'y est rattaché.
    public List<Account> Accounts() => ForProfile(AllAccounts());

    /// Garde, dans une liste déjà calculée, les persos rattachés au profil actif (tous si aucun).
    public List<Account> ForProfile(List<Account> all)
    {
        if (!_cfg.ProfileChars.TryGetValue(_cfg.GuideProfile, out var keep) || keep.Count == 0) return all;
        return all.Where(a => keep.Contains(a.Name)).ToList();
    }

    /// Tous les persos détectés (ce PC + agents connectés), dans l'ordre d'initiative.
    public List<Account> AllAccounts()
    {
        var list = DofusWindows.Find().Select(c => new Account(c.Name, c.Class, null, c.Hwnd)).ToList();
        foreach (var a in Agents.Values.Where(a => a.Online))
            foreach (var c in a.Chars)
                if (list.All(x => x.Name != c.Name))
                    list.Add(new Account(c.Name, c.Class, a.Pc, IntPtr.Zero));

        bool changed = false;
        foreach (var acc in list)
            if (!_cfg.Order.Contains(acc.Name)) { _cfg.Order.Add(acc.Name); changed = true; }
        if (changed) _cfg.Save();

        return list.OrderBy(a => _cfg.Order.IndexOf(a.Name)).ToList();
    }

    public void Move(string name, int delta)
    {
        var visible = Accounts().Select(a => a.Name).ToList();
        int i = visible.IndexOf(name), j = i + delta;
        if (i < 0 || j < 0 || j >= visible.Count) return;
        int oi = _cfg.Order.IndexOf(visible[i]), oj = _cfg.Order.IndexOf(visible[j]);
        (_cfg.Order[oi], _cfg.Order[oj]) = (_cfg.Order[oj], _cfg.Order[oi]);
        _cfg.Save();
    }

    public void SetLeader(string name)
    {
        _cfg.Leader = name;
        _cfg.Save();
        _log.Write($"Chef de groupe : {name}");
    }

    public Account? Current() => Current(Accounts());

    /// Compte au premier plan, parmi une liste déjà calculée (évite de réénumérer les fenêtres).
    public Account? Current(List<Account> accounts)
    {
        var fg = Native.GetForegroundWindow();
        var local = accounts.FirstOrDefault(a => a.LocalHwnd == fg);
        if (local != null) return local;
        var agent = Agents.Values.FirstOrDefault(a => a.Online && ResolveMoonlight(a) == fg);
        if (agent == null) return null;
        return accounts.FirstOrDefault(a => a.Pc == agent.Pc && a.Name == agent.LastChar)
            ?? accounts.FirstOrDefault(a => a.Pc == agent.Pc);
    }

    // ---------- Focus ----------

    public void Focus(Account acc) => Focus(acc, Accounts());

    void Focus(Account acc, List<Account> list)
    {
        _lastIndex = Math.Max(0, list.FindIndex(a => a.Name == acc.Name));

        if (acc.Pc == null)
        {
            Native.ForceForeground(acc.LocalHwnd);
            return;
        }

        if (!Agents.TryGetValue(acc.Pc, out var agent)) return;
        agent.LastChar = acc.Name;
        var ml = ResolveMoonlight(agent);
        if (ml == IntPtr.Zero)
        {
            _log.Write($"Fenêtre Moonlight introuvable pour {acc.Pc}. Utilise « Associer la fenêtre Moonlight ».");
            return;
        }
        if (Native.GetForegroundWindow() == ml)
            SendToAgent(agent, "disarm", acc.Name); // déjà sur ce PC : on change juste de perso là-bas
        else
            Native.ForceForeground(ml);              // le suivi du premier plan enverra "disarm"
    }

    public void Step(int delta)
    {
        var list = Accounts();
        if (list.Count == 0) return;
        var cur = Current(list);
        int idx = cur != null ? list.FindIndex(a => a.Name == cur.Name) : Math.Min(_lastIndex, list.Count - 1);
        Focus(list[((idx + delta) % list.Count + list.Count) % list.Count], list);
    }

    public void FocusLeader()
    {
        var list = Accounts();
        var leader = list.FirstOrDefault(a => a.Name == _cfg.Leader);
        if (leader != null) Focus(leader, list);
        else _log.Write("Aucun chef de groupe défini (ou il n'est pas connecté).");
    }

    // ---------- Moonlight ----------

    /// Fenêtres visibles des processus Moonlight. Une seule liste des processus par appel
    /// (avant : une lecture complète des processus du système pour chaque fenêtre ouverte).
    /// Résultat gardé 1,5 s : sans fenêtre Moonlight associée, la recherche revenait à chaque seconde
    /// et à chaque changement de fenêtre au premier plan (lecture de tous les processus du système).
    public static List<IntPtr> MoonlightWindows()
    {
        if (Environment.TickCount64 - _mlAt < 1500 && _mlCache.All(Native.IsWindow)) return _mlCache;
        _mlCache = ScanMoonlightWindows();
        _mlAt = Environment.TickCount64;
        return _mlCache;
    }
    static List<IntPtr> _mlCache = new();
    static long _mlAt = long.MinValue / 2;

    static List<IntPtr> ScanMoonlightWindows()
    {
        var pids = new HashSet<uint>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
            using (p)
                try { if (p.ProcessName.Contains("moonlight", StringComparison.OrdinalIgnoreCase)) pids.Add((uint)p.Id); } catch { }
        if (pids.Count == 0) return new List<IntPtr>();
        return Native.TopLevelWindows()
                     .Where(h => { Native.GetWindowThreadProcessId(h, out uint pid); return pids.Contains(pid) && Native.Title(h).Length > 0; })
                     .ToList();
    }

    public IntPtr ResolveMoonlight(AgentState agent)
    {
        if (agent.Moonlight != IntPtr.Zero && Native.IsWindow(agent.Moonlight)) return agent.Moonlight;
        agent.Moonlight = IntPtr.Zero;

        var windows = MoonlightWindows();
        if (_cfg.MoonlightTitleByPc.TryGetValue(agent.Pc, out var title))
            agent.Moonlight = windows.FirstOrDefault(h => Native.Title(h) == title);
        if (agent.Moonlight == IntPtr.Zero && windows.Count == 1 && Agents.Values.Count(a => a.Online) <= 1)
            agent.Moonlight = windows[0];
        return agent.Moonlight;
    }

    public void AssignMoonlight(string pc, IntPtr hwnd)
    {
        if (!Agents.TryGetValue(pc, out var agent)) return;
        agent.Moonlight = hwnd;
        _cfg.MoonlightTitleByPc[pc] = Native.Title(hwnd);
        _cfg.Save();
        _log.Write($"Fenêtre « {Native.Title(hwnd)} » associée à {pc}.");
    }

    // ---------- Suivi du premier plan ----------

    void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        var prev = _lastFg;
        _lastFg = hwnd;
        if (prev == hwnd) return;
        AudioFocus.OnForeground(hwnd); // son : seulement la fenêtre Dofus (ou le stream Moonlight) au premier plan

        foreach (var agent in Agents.Values.Where(a => a.Online))
        {
            var ml = ResolveMoonlight(agent);
            if (ml == IntPtr.Zero) continue;
            if (!IsPaired(agent.Pc))
            {   // SendTo n'envoie rien à un PC non appairé : le dire au lieu d'écrire « ARM envoyé »
                if ((hwnd == ml || prev == ml) && _keyMissingWarned.Add(agent.Pc))
                    _log.Write($"Focus auto impossible avec {agent.Pc} : PC non appairé (bouton « Appairer » sur sa carte).");
                continue;
            }
            if (hwnd == ml)
            {
                SendToAgent(agent, "disarm", agent.LastChar);  // tu reviens sur ce PC : Dofus reprend le focus là-bas
                _log.Write($"Moonlight ({agent.Pc}) au premier plan -> DISARM envoyé.");
                SendClip(agent, ClipWatcher.Read());           // ce que tu as copié ici est prêt pour Ctrl+V là-bas
            }
            else if (prev == ml && _cfg.AutoFocus)
            {
                SendToAgent(agent, "arm", null);                // tu quittes ce PC : on pose le leurre
                _log.Write($"Moonlight ({agent.Pc}) quittée pour « {Native.Title(hwnd)} » -> ARM envoyé.");
            }
        }
    }

    // ---------- PC distants ----------

    /// Agent correspondant au PC saisi (nom du PC ou IP). Si l'hôte n'est pas une IP
    /// (surnom Moonlight par ex.) et qu'un seul agent est connu, c'est lui.
    public AgentState? FindAgent(string host)
    {
        var match = Agents.Values.FirstOrDefault(a => a.Pc.Equals(host, StringComparison.OrdinalIgnoreCase)
                                                   || a.Endpoint.Address.ToString() == host);
        if (match != null) return match;
        return !IPAddress.TryParse(host, out _) && Agents.Count == 1 ? Agents.Values.First() : null;
    }

    public void LaunchDofus(AgentState agent) => SendToAgent(agent, "launch", null);

    /// Copie les dispositions d'interface Dofus de ce PC sur le PC de l'agent (il répond dans le journal).
    public void SendPresets(AgentState agent)
    {
        if (!agent.Online) { _log.Write($"Interfaces Dofus : {agent.Pc} n'est pas connecté."); return; }
        var key = KeyOf(agent.Pc);
        if (key == null) { _log.Write($"Interfaces Dofus : appaire d'abord {agent.Pc} (bouton « Appairer un PC »)."); return; }
        var (packed, count, error) = DofusPresets.Pack();
        if (packed == null) { _log.Write("Interfaces Dofus : " + error + "."); return; }
        var sealedText = Secure.Seal(key, packed);
        if (sealedText.Length > 48_000) { _log.Write("Interfaces Dofus : fichier trop gros pour être envoyé."); return; }
        SendTo(agent, new Msg { T = "presets", Text = sealedText });
        _log.Write($"Interfaces Dofus : {count} disposition(s) envoyée(s) à {agent.Pc}…");
    }

    /// Demande à l'agent de chercher (et installer) une mise à jour.
    public void RequestUpdate(AgentState agent)
    {
        // SendTo n'envoie rien à un PC non appairé : le dire, sinon la mise à jour semble ignorée
        if (!IsPaired(agent.Pc)) { _log.Write($"Mise à jour de l'agent {agent.Pc} impossible d'ici : PC non appairé. Sur ce PC : menu de l'agent → « Rechercher les mises à jour »."); return; }
        SendToAgent(agent, "update", null);
    }

    // ---------- Réseau ----------

    void SendToAgent(AgentState agent, string type, string? charName) => SendTo(agent, new Msg { T = type, Char = charName });

    async Task ReceiveLoop()
    {
        while (true)
        {
            UdpReceiveResult r;
            try { r = await _udp.ReceiveAsync(); }
            catch (ObjectDisposedException) { return; } // hub en cours de fermeture
            catch { await Task.Delay(500); continue; }
            var m = Protocol.Decode(r.Buffer);
            if (m == null || m.Token != _cfg.Token || !_dedup.IsNew(m.Id)) continue;
            var from = r.RemoteEndPoint.Address;
            // Fenêtre pas encore créée (démarrage) ou déjà fermée : message ignoré, l'agent en renvoie toutes les 2 s.
            // Sans ce garde-fou, l'exception arrêtait la boucle et le hub ne voyait plus aucun agent.
            if (!_ui.IsHandleCreated || _ui.IsDisposed) continue;
            try { _ui.BeginInvoke(() => Handle(m, from)); } catch (InvalidOperationException) { }
        }
    }

    const int MaxAgents = 16, MaxChars = 16, MaxName = 64, MaxText = 500;

    static string? Cap(string? s, int max) => s == null ? null : s.Length > max ? s[..max] : s;

    void Handle(Msg m, IPAddress from)
    {
        if (m.T == "pair1") { HandlePair(m, from); return; }

        // PC appairé : seuls ses messages signés comptent (sinon un appareil du réseau pourrait se faire passer
        // pour lui et détourner son adresse). Vérifié avant toute retouche du message (la signature porte dessus).
        var key = m.Pc != null ? KeyOf(m.Pc) : null;
        if (key != null && Secure.Check(m, key) is { } why)
        {
            if (DateTime.Now - _lastRefusedLog > TimeSpan.FromSeconds(60))
            {
                _lastRefusedLog = DateTime.Now;
                _log.Write($"Message refusé « {Cap(m.Pc, MaxName)} » ({from}) : {why}. S'il s'agit bien de ce PC, réappaire-le.");
            }
            return;
        }

        // PC non appairé : seule la découverte (hello) est acceptée ; focus, journal et copier-coller demandent l'appairage
        if (key == null && m.T != "hello") return;

        // Agent appairé, mais ce hub n'a pas (ou plus) sa clé : l'agent refusera nos ordres tant qu'on ne réappaire pas
        if (key == null && !string.IsNullOrEmpty(m.Mac) && m.T == "hello" && m.Pc is { Length: > 0 and <= MaxName } signedPc
            && _keyMissingWarned.Add(signedPc))
            _log.Write($"{signedPc} est appairé avec un autre hub (ou ce hub a perdu la clé) : clique « Appairer » sur sa carte, sinon le focus auto, le copier-coller et les interfaces ne marcheront pas.");

        // Messages venus du réseau : tailles et nombres bornés (un appareil du réseau ne peut pas gonfler
        // la liste des agents en mémoire ni l'ordre des persos enregistré dans hub.json).
        m.Pc = Cap(m.Pc, MaxName)!; m.Char = Cap(m.Char, MaxName);
        m.Ver = Cap(m.Ver, 20); m.Upd = Cap(m.Upd, 80);
        if (m.T == "clip")
        {
            // copié sur un PC distant (Ctrl+C dans Moonlight) : seulement d'un agent appairé, connu et en ligne
            if (key == null || !_cfg.ShareClipboard || m.Text is not { Length: > 0 and <= 16_000 } sealedText
                || Secure.Open(key, sealedText) is not { Length: > 0 and <= ClipWatcher.MaxChars } text
                || !Agents.TryGetValue(m.Pc, out var src) || !src.Online) return;
            src.LastSeen = DateTime.Now;
            src.ClipSent = text;   // il l'a déjà : inutile de le lui renvoyer
            _clip.Write(text);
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
                var stale = Agents.Values.Where(a => !a.Online).OrderBy(a => a.LastSeen).FirstOrDefault();
                if (stale == null) return;
                Agents.Remove(stale.Pc);
            }
            agent = new AgentState { Pc = m.Pc };
            Agents[m.Pc] = agent;
            _log.Write($"Agent détecté : {m.Pc} ({from})");
        }
        bool linkLocal = from.GetAddressBytes() is [169, 254, _, _];
        bool haveGood = agent.Endpoint.Address.GetAddressBytes() is not [169, 254, _, _] && !IPAddress.IsLoopback(agent.Endpoint.Address);
        if (!linkLocal || !haveGood)
            agent.Endpoint = new IPEndPoint(from, m.Port > 0 ? m.Port : Protocol.AgentPort);
        agent.LastSeen = DateTime.Now;

        if (m.T == "hello")
        {
            if (m.Chars != null) agent.Chars = m.Chars;
            agent.Version = m.Ver;
            agent.UpdateStatus = m.Upd;
            // l'agent sait ainsi qu'il est bien relié au hub ; « son » : il ne laisse le son qu'au Dofus au premier plan
            // Char : thème du hub, pour que la fenêtre de mise à jour de l'agent ait les mêmes couleurs
            SendTo(agent, new Msg { T = "ack", Text = _cfg.SoundFocus ? "son" : null, Char = _cfg.Theme });
        }
        else if (m.T == "info" && m.Text != null)
        {
            _log.Write($"[{m.Pc}] {m.Text}");
        }
        else if (m.T == "turn")
        {
            if (!_cfg.AutoFocus) { _log.Write($"Tour de {m.Char} ({m.Pc}) ignoré : focus auto coupé."); return; }
            agent.LastChar = m.Char ?? agent.LastChar;
            var ml = ResolveMoonlight(agent);
            bool ok = ml != IntPtr.Zero && Native.ForceForeground(ml);
            _log.Write($"Tour de {m.Char} ({m.Pc}) : " + (ok ? "fenêtre Moonlight au premier plan." : "impossible d'afficher la fenêtre Moonlight."));
        }
    }

    public void Dispose()
    {
        if (_fgHook != IntPtr.Zero) Native.UnhookWinEvent(_fgHook);
        AudioFocus.SetEnabled(false, withMoonlight: true); // hub fermé : chaque jeu retrouve son son
        _clip.Dispose();
        _udp.Dispose();
    }

    /// Option « son seulement sur la fenêtre au premier plan » (les agents la reçoivent avec leur prochain accusé).
    public void SetSoundFocus(bool on)
    {
        _cfg.SoundFocus = on;
        _cfg.Save();
        AudioFocus.SetEnabled(on, withMoonlight: true);
        _log.Write(on ? "Son : seulement la fenêtre Dofus (ou Moonlight) au premier plan." : "Son : toutes les fenêtres Dofus rétablies.");
    }
}
