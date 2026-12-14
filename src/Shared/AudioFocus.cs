using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DofusTurnFocus;

/// Son seulement pour la fenêtre de jeu au premier plan : les autres clients Dofus (et, sur le hub, les autres
/// streams Moonlight) sont coupés dans le mélangeur de volume de Windows. Rien n'est envoyé au jeu : c'est
/// Windows qui coupe le son de chaque programme (sessions audio, comme dans le mélangeur de volume).
/// Quand une autre fenêtre passe devant (hub, navigateur, Discord...), le dernier jeu garde le son.
public static class AudioFocus
{
    static readonly object Gate = new();
    static readonly HashSet<int> Muted = new();   // processus coupés par LuSoft (rétablis à l'arrêt)
    static int _active;                           // processus qui a le son (écrit sans verrou : le fil de l'interface n'attend jamais l'audio)
    static bool _enabled, _withMoonlight;
    static System.Threading.Timer? _timer;
    // fondu en cours, par session (un programme peut en avoir une par sortie audio) : niveau réglé par
    // l'utilisateur et part entendue (1 = tout, 0 = rien). Une session absente d'ici est au repos.
    static readonly Dictionary<(int pid, int n), (float level, float gain)> Fades = new();
    static System.Threading.Timer? _step;
    static long _last;
    const int FadeMs = 800, StepMs = 20;

    /// Processus gérés : clients Dofus, et streams Moonlight si demandé (hub).
    static bool Managed(string name) =>
        name.Equals("Dofus", StringComparison.OrdinalIgnoreCase)
        || _withMoonlight && name.Contains("moonlight", StringComparison.OrdinalIgnoreCase);

    public static bool Enabled => _enabled;

    /// Active ou coupe la gestion du son. withMoonlight : les streams Moonlight comptent comme des fenêtres de jeu.
    public static void SetEnabled(bool on, bool withMoonlight)
    {
        lock (Gate)
        {
            _withMoonlight = withMoonlight;
            if (on == _enabled) return;
            _enabled = on;
            if (on)
            {
                _timer = new System.Threading.Timer(_ => Reapply(), null, 3000, 3000); // nouveau client lancé entre-temps
                OnForeground(Native.GetForegroundWindow());
            }
            else
            {
                _timer?.Dispose(); _timer = null;
                RestoreAll();
            }
        }
    }

    /// À appeler à chaque changement de fenêtre au premier plan.
    public static void OnForeground(IntPtr hwnd)
    {
        if (!_enabled || hwnd == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return;
        string name;
        try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { return; }
        if (!Managed(name)) return; // autre programme devant : le dernier jeu garde le son
        Volatile.Write(ref _active, (int)pid);
        Task.Run(Reapply);
    }

    static void Reapply()
    {
        lock (Gate)
        {
            int active = Volatile.Read(ref _active);
            if (!_enabled || active == 0) return;
            if (!Managed(NameOf(active)))
            {
                // le jeu qui avait le son a été fermé : les autres retrouvent le leur (jusqu'au prochain jeu mis devant)
                UnmuteAll();
                Interlocked.CompareExchange(ref _active, 0, active); // sauf si un autre jeu vient de passer devant
                return;
            }
            try
            {
                long now = Environment.TickCount64;
                float part = Math.Clamp((Fades.Count > 0 ? now - _last : StepMs) / (float)FadeMs, 0f, .25f);
                _last = now;
                var seen = new HashSet<(int pid, int n)>();
                foreach (var (key, vol) in Numbered())
                {
                    seen.Add(key);
                    if (!Managed(NameOf(key.pid))) continue;
                    Step(key, vol, key.pid == active, part);
                }
                // programme fermé : son numéro peut resservir à un autre, on l'oublie
                Muted.IntersectWith(seen.Select(k => k.pid));
                foreach (var key in Fades.Keys.Where(k => !seen.Contains(k)).ToList()) Fades.Remove(key);
                if (Fades.Count > 0)
                {
                    _step ??= new System.Threading.Timer(_ => Reapply());
                    _step.Change(StepMs, Timeout.Infinite);
                }
            }
            catch { }
        }
    }

    /// Un pas du fondu vers « entendu » ou « coupé ». Changer de fenêtre en plein fondu change seulement le sens :
    /// on repart du niveau en cours.
    static void Step((int pid, int n) key, ISimpleAudioVolume vol, bool heard, float part)
    {
        if (!Fades.TryGetValue(key, out var f))
        {
            bool muted = vol.GetMute(out bool m) == 0 && m;
            if (muted != heard) { if (muted) Muted.Add(key.pid); else Muted.Remove(key.pid); return; } // déjà au repos
            if (vol.GetMasterVolume(out float level) != 0) return;
            f = (level, muted ? 0f : 1f);
            if (muted) { vol.SetMasterVolume(0f, ref _ctx); SetMute(vol, false); }
        }
        float gain = Math.Clamp(f.gain + (heard ? part : -part), 0f, 1f);
        if (gain != (heard ? 1f : 0f))
        {
            vol.SetMasterVolume(f.level * gain, ref _ctx);
            Fades[key] = (f.level, gain);
            if (!heard) Muted.Add(key.pid);
            return;
        }
        // arrivé : le niveau de l'utilisateur est remis (Windows le garde d'une fois sur l'autre)
        if (!heard) { SetMute(vol, true); Muted.Add(key.pid); } else Muted.Remove(key.pid);
        vol.SetMasterVolume(f.level, ref _ctx);
        Fades.Remove(key);
    }

    static IEnumerable<((int pid, int n) key, ISimpleAudioVolume vol)> Numbered()
    {
        var count = new Dictionary<int, int>();
        foreach (var (pid, vol) in Sessions())
        {
            count[pid] = count.GetValueOrDefault(pid) + 1;
            yield return ((pid, count[pid]), vol);
        }
    }

    /// Rend le son à tout ce que LuSoft a coupé (option décochée, fermeture).
    public static void RestoreAll()
    {
        lock (Gate)
        {
            UnmuteAll();
            Volatile.Write(ref _active, 0);
        }
    }

    static void UnmuteAll()
    {
        try
        {
            if (Muted.Count > 0 || Fades.Count > 0)
                foreach (var (key, vol) in Numbered())
                {
                    if (Fades.TryGetValue(key, out var f)) vol.SetMasterVolume(f.level, ref _ctx);
                    if (Muted.Contains(key.pid)) SetMute(vol, false);
                }
        }
        catch { }
        Muted.Clear();
        Fades.Clear();
    }

    /// Nom lu à chaque fois (pas de cache) : le numéro d'un Dofus fermé peut resservir à un autre programme,
    /// qu'un cache aurait alors coupé à tort.
    static string NameOf(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; } catch { return ""; }
    }

    static Guid _ctx = Guid.Empty;

    static void SetMute(ISimpleAudioVolume v, bool mute)
    {
        if (v.GetMute(out bool cur) == 0 && cur == mute) return;
        v.SetMute(mute, ref _ctx);
    }

    // ---------- Sessions audio de Windows (Core Audio) ----------

    /// Sessions audio de tous les périphériques de sortie actifs : (processus, volume de la session).
    static List<(int pid, ISimpleAudioVolume vol)> Sessions()
    {
        var list = new List<(int, ISimpleAudioVolume)>();
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        if (en.EnumAudioEndpoints(0 /*eRender*/, 1 /*ACTIVE*/, out var devices) != 0) return list;
        devices.GetCount(out uint count);
        for (uint i = 0; i < count; i++)
        {
            if (devices.Item(i, out var dev) != 0) continue;
            var iid = typeof(IAudioSessionManager2).GUID;
            if (dev.Activate(ref iid, 1 /*INPROC*/, IntPtr.Zero, out var o) != 0) continue;
            var mgr = (IAudioSessionManager2)o;
            if (mgr.GetSessionEnumerator(out var sessions) != 0) continue;
            sessions.GetCount(out int n);
            for (int j = 0; j < n; j++)
            {
                if (sessions.GetSession(j, out var ctl) != 0) continue;
                if (ctl is not IAudioSessionControl2 c2 || c2.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                if (ctl is ISimpleAudioVolume vol) list.Add(((int)pid, vol));
            }
        }
        return list;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr ctl);   // IAudioSessionManager
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr vol);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);      // IAudioSessionManager2
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr ctx);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr ctx);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(IntPtr g, IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
