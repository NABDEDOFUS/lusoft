using System.Diagnostics;
using System.Text.Json;

namespace DofusTurnFocus.Hub;

/// Son seulement pour la fenêtre de jeu au premier plan : les autres clients Dofus et streams Moonlight sont coupés dans le
/// mélangeur (pactl). Rien n'est envoyé au jeu. Quand une autre fenêtre passe devant (navigateur, Discord…), le dernier jeu garde le son.
public sealed class SoundFocus : IDisposable
{
    /// Coupé par défaut sous Linux : un autre programme (dofus-manager…) gère souvent déjà le son.
    public static bool Wanted => WebHost.PrefBool("soundFocus") ?? false;

    readonly KWinLink _kwin;
    readonly object _gate = new();
    HashSet<int> _muted = new(); // flux coupés par LuSoft, rétablis à l'arrêt
    int _active;                 // processus du dernier jeu au premier plan
    uint _timer;

    public SoundFocus(KWinLink kwin) => _kwin = kwin;

    public void Set(bool on)
    {
        if (on == (_timer != 0)) return;
        if (on) { _timer = GLib.Functions.TimeoutAdd(0, 3000, () => { Apply(); return true; }); OnWindows(); } // un client ouvre son flux audio après sa fenêtre
        else { GLib.Functions.SourceRemove(_timer); _timer = 0; Restore(); }
    }

    /// Fenêtre active ou liste des jeux changée.
    public void OnWindows()
    {
        if (_timer == 0) return;
        string now = _kwin.Active;
        if (_kwin.Windows.Concat(_kwin.Moonlights).FirstOrDefault(w => w.Id == now) is { Pid: > 0 } w) _active = w.Pid;
        Apply();
    }

    void Apply()
    {
        var dofus = _kwin.Windows.Select(w => w.Pid).ToHashSet();
        var moon = _kwin.Moonlights.Select(w => w.Pid).ToHashSet();
        int active = _active;
        if (dofus.Count + moon.Count == 0 && _muted.Count == 0) return;
        _ = Task.Run(() =>
        {
            lock (_gate)
            {
                if (_timer == 0) return; // coupé entre-temps : ne rien recouper après Restore
                if (Pactl("-f", "json", "list", "sink-inputs") is not { } json) return;
                var (todo, muted) = Plan(json, dofus, moon, active, _muted);
                foreach (var (index, mute) in todo) Pactl("set-sink-input-mute", index.ToString(), mute ? "1" : "0");
                _muted = muted;
            }
        });
    }

    /// Flux à couper ou rétablir, et flux coupés ensuite. Jeu actif fermé (ou aucun encore) : tout est rétabli.
    internal static (List<(int Index, bool Mute)> Todo, HashSet<int> Muted) Plan(string json, HashSet<int> dofus, HashSet<int> moon, int active, HashSet<int> muted)
    {
        var todo = new List<(int, bool)>();
        var after = new HashSet<int>();
        bool any = dofus.Contains(active) || moon.Contains(active);
        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            string P(string k) => e.GetProperty("properties").TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
            int index = e.GetProperty("index").GetInt32();
            int.TryParse(P("application.process.id"), out int pid);
            // shortcut: un Moonlight en Flatpak annonce un pid interne à son bac à sable, reconnu au nom : deux streams ouverts à la fois gardent leur son ensemble
            bool isMoon = moon.Count > 0 && (P("application.name") + P("application.process.binary")).Contains("moonlight", StringComparison.OrdinalIgnoreCase);
            if (!isMoon && !dofus.Contains(pid)) continue;
            bool isMuted = e.GetProperty("mute").GetBoolean();
            bool heard = isMoon ? moon.Contains(active) : pid == active;
            bool mute = any ? !heard : isMuted && !muted.Contains(index); // sans jeu actif, on ne rétablit que ce qu'on a coupé
            if (mute != isMuted) todo.Add((index, mute));
            if (any && mute) after.Add(index);
        }
        return (todo, after);
    }

    void Restore()
    {
        _active = 0;
        lock (_gate) { foreach (int i in _muted) Pactl("set-sink-input-mute", i.ToString(), "0"); _muted.Clear(); }
    }

    static string? Pactl(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("pactl") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            string o = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0 ? o : null;
        }
        catch { return null; }
    }

    public void Dispose() => Set(false);
}
