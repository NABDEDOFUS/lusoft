using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Un personnage : local (fenêtre Dofus de ce PC, id KWin) ou distant (Pc non nul, via l'agent et Moonlight).
public record Account(string Name, string Class, string? Pc, string WindowId, string Key = "");

/// Logique du hub sous Linux : liste des comptes, ordre d'initiative, profils, chef, focus.
/// Même règles que Hub/HubCore.cs (Windows) ; les fenêtres viennent de KWin, les PC distants de Remote.
public sealed class LinuxCore : IDisposable
{
    readonly HubConfig _cfg;
    readonly FileLog _log;
    public KWinLink Kwin { get; } = new();
    public Remote Remote { get; }
    public SoundFocus Sound { get; }
    int _lastIndex;
    public AccountStore Accounts_ { get; } = new();

    /// Fenêtres Dofus ou fenêtre active changées.
    public event Action? Changed;
    /// Raccourcis « roue », « barre » et guides (traités par le shell).
    public event Action<string>? UiShortcut;

    public LinuxCore(HubConfig cfg, FileLog log)
    {
        _cfg = cfg;
        _log = log;
        Remote = new Remote(cfg, log, Kwin);
        Sound = new SoundFocus(Kwin);
        Remote.Changed += () => Changed?.Invoke();
        Kwin.Changed += () => { WebHost.Run(() => { Remote.OnWindows(); Sound.OnWindows(); }); Changed?.Invoke(); };
        Kwin.OnShortcut = OnShortcut;
    }

    public Task StartAsync() { Remote.Start(); Sound.Set(SoundFocus.Wanted); return Kwin.StartAsync(_log.Write); }

    /// Même action qu'un raccourci KDE (bouton de souris par exemple).
    public void RunShortcut(string name) { var id = OnShortcut(name); if (id.Length > 0) Kwin.Activate(id); }

    string OnShortcut(string name)
    {
        switch (name)
        {
            case "prev": return Pick(-1) ?? "";
            case "next": return Pick(+1) ?? "";
            case "leader": return PickLeader() ?? "";
            default: UiShortcut?.Invoke(name); return "";
        }
    }

    // ---------- Comptes ----------

    /// Persos du profil actif (ordre, cycle, roue, chef) : tous si aucun perso n'y est rattaché.
    public List<Account> Accounts() => ForProfile(AllAccounts());

    public List<Account> ForProfile(List<Account> all)
    {
        if (!_cfg.ProfileChars.TryGetValue(_cfg.GuideProfile, out var keep) || keep.Count == 0) return all;
        return all.Where(a => keep.Contains(a.Name)).ToList();
    }

    string? _setKey;

    /// Tous les persos détectés, dans l'ordre d'initiative.
    public List<Account> AllAccounts()
    {
        var list = new List<Account>();
        foreach (var w in Kwin.Windows)
        {
            // Dofus Linux titre toutes ses fenêtres « Dofus » : le compte se reconnaît alors au processus (DofusIdentity).
            // Un titre « Pseudo - Classe - … » (autres versions du jeu) reste lu comme sous Windows.
            if (DofusWindows.Parse(w.Title) is { } p) { if (list.All(a => a.Name != p.name)) list.Add(new Account(p.name, p.cls, null, w.Id)); continue; }
            if (DofusIdentity.KeyOf(w.Pid) is not { } key) continue;
            var e = Accounts_.Get(key);
            string name = e?.Name is { Length: > 0 } n ? n : DofusIdentity.DefaultLabel(key) ?? "Compte " + key;
            if (list.All(a => a.Name != name)) list.Add(new Account(name, e?.Class is { Length: > 0 } c ? c : "Inconnu", null, w.Id, key));
        }
        foreach (var (pc, c) in Remote.Chars())
            if (list.All(a => a.Name != c.Name)) list.Add(new Account(c.Name, c.Class, pc, ""));

        bool changed = false;
        lock (_cfg)
            foreach (var acc in list)
                if (!_cfg.Order.Contains(acc.Name)) { _cfg.Order.Add(acc.Name); changed = true; }
        // Une fenêtre apparaît ou disparaît : l'ordre mémorisé reprend l'ordre d'ouverture des fenêtres (les flèches ◀ ▶ jouent ensuite).
        string setKey = string.Join("|", list.Where(a => a.Pc == null).Select(a => a.Name).Order());
        if (setKey != _setKey)
        {
            _setKey = setKey;
            lock (_cfg)
            {
                var local = list.Where(a => a.Pc == null).Select(a => a.Name).ToList();
                var slots = local.Select(n => _cfg.Order.IndexOf(n)).Order().ToList();
                for (int k = 0; k < local.Count; k++) if (_cfg.Order[slots[k]] != local[k]) { _cfg.Order[slots[k]] = local[k]; changed = true; }
            }
        }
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

    /// Nom et classe d'un compte reconnu par son processus : gardés dans linux-accounts.json. Renvoie un message d'erreur, ou null.
    public string? EditAccount(string oldName, string newName, string cls)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName.Length > 40) return "Nom invalide.";
        var all = AllAccounts();
        var acc = all.FirstOrDefault(a => a.Name == oldName);
        if (acc == null || acc.Key.Length == 0) return "Ce compte n'est pas modifiable (nom lu dans le titre de la fenêtre).";
        if (newName != oldName && all.Any(a => a.Name == newName)) return $"« {newName} » existe déjà.";
        Accounts_.Set(acc.Key, newName, cls.Trim());
        if (newName != oldName)
        {
            // le nom sert de clé à l'ordre, aux profils, au chef et au sexe
            int i = _cfg.Order.IndexOf(oldName); if (i >= 0) _cfg.Order[i] = newName;
            foreach (var l in _cfg.ProfileChars.Values) { int j = l.IndexOf(oldName); if (j >= 0) l[j] = newName; }
            if (_cfg.Leader == oldName) _cfg.Leader = newName;
            int k = _cfg.FemaleChars.IndexOf(oldName); if (k >= 0) _cfg.FemaleChars[k] = newName;
            _cfg.Save();
        }
        return null;
    }

    public void SetLeader(string name)
    {
        _cfg.Leader = _cfg.Leader == name ? "" : name; // recliquer sur l'étoile retire le chef
        _cfg.Save();
        _log.Write($"Chef de groupe : {(_cfg.Leader.Length > 0 ? _cfg.Leader : "aucun")}");
    }

    /// Compte au premier plan (fenêtre Dofus active), s'il y en a un.
    public Account? Current() => Current(Accounts());

    public Account? Current(List<Account> accounts)
    {
        string active = Kwin.Active;
        if (active.Length == 0) return null;
        if (accounts.FirstOrDefault(a => a.WindowId == active) is { } local) return local;
        return Remote.Front() is var (pc, name) ? accounts.FirstOrDefault(a => a.Pc == pc && a.Name == name) ?? accounts.FirstOrDefault(a => a.Pc == pc) : null;
    }

    // ---------- Focus ----------

    public void Focus(Account acc) => Focus(acc, Accounts());

    void Focus(Account acc, List<Account> list)
    {
        var target = Target(acc, list);
        if (target != null) Kwin.Activate(target);
    }

    /// Choisit le compte à activer et retient sa place dans le cycle ; renvoie l'id de fenêtre à activer (null : rien à faire).
    string? Target(Account acc, List<Account> list)
    {
        _lastIndex = Math.Max(0, list.FindIndex(a => a.Name == acc.Name));
        return acc.Pc == null ? acc.WindowId : Remote.Focus(acc.Pc, acc.Name);
    }

    /// Id de fenêtre du compte suivant (delta +1) ou précédent (-1) dans le cycle ; null s'il n'y a rien à activer.
    public string? Pick(int delta)
    {
        var list = Accounts();
        if (list.Count == 0) return null;
        var cur = Current(list);
        int idx = cur != null ? list.FindIndex(a => a.Name == cur.Name) : Math.Min(_lastIndex, list.Count - 1);
        return Target(list[((idx + delta) % list.Count + list.Count) % list.Count], list);
    }

    public string? PickLeader()
    {
        var list = Accounts();
        var leader = list.FirstOrDefault(a => a.Name == _cfg.Leader);
        if (leader == null) { _log.Write("Aucun chef de groupe défini (ou il n'est pas connecté)."); return null; }
        return Target(leader, list);
    }

    public void Step(int delta) { if (Pick(delta) is { } id) Kwin.Activate(id); }
    public void FocusLeader() { if (PickLeader() is { } id) Kwin.Activate(id); }

    public void Dispose() { Sound.Dispose(); Remote.Dispose(); Kwin.Dispose(); }
}
