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

    // ---------- Presse-papiers partagé ----------

    /// Envoie le texte copié sur ce PC à l'agent, s'il ne l'a pas déjà (Ctrl+V dans Moonlight le collera là-bas).
    void SendClip(AgentState agent, string? text)
    {
        if (!_cfg.ShareClipboard || text == null || text == agent.ClipSent) return;
        agent.ClipSent = text;
        var m = new Msg { T = "clip", Pc = Environment.MachineName, Text = text, Token = _cfg.Token };
        _ = Protocol.SendAsync(_udp, m, agent.Endpoint, repeat: 2);
    }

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

        foreach (var agent in Agents.Values.Where(a => a.Online))
        {
            var ml = ResolveMoonlight(agent);
            if (ml == IntPtr.Zero) continue;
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

    /// Demande à l'agent de chercher (et installer) une mise à jour.
    public void RequestUpdate(AgentState agent) => SendToAgent(agent, "update", null);

    // ---------- Réseau ----------

    void SendToAgent(AgentState agent, string type, string? charName)
    {
        var m = new Msg { T = type, Pc = Environment.MachineName, Char = charName, Token = _cfg.Token };
        _ = Protocol.SendAsync(_udp, m, agent.Endpoint, repeat: 2);
    }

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
        // Messages venus du réseau : tailles et nombres bornés (un appareil du réseau ne peut pas gonfler
        // la liste des agents en mémoire ni l'ordre des persos enregistré dans hub.json).
        m.Pc = Cap(m.Pc, MaxName)!; m.Char = Cap(m.Char, MaxName);
        m.Ver = Cap(m.Ver, 20); m.Upd = Cap(m.Upd, 80);
        if (m.T == "clip")
        {
            // copié sur un PC distant (Ctrl+C dans Moonlight) : seulement d'un agent déjà connu et en ligne
            if (!_cfg.ShareClipboard || m.Text is not { Length: > 0 and <= ClipWatcher.MaxChars } text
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
            SendToAgent(agent, "ack", null); // l'agent sait ainsi qu'il est bien relié au hub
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
        _clip.Dispose();
        _udp.Dispose();
    }
}
