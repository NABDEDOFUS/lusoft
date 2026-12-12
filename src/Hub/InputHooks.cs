using System.Runtime.InteropServices;

namespace DofusTurnFocus.Hub;

/// Hooks clavier et souris globaux. Les raccourcis reconnus sont interceptés
/// (ils n'arrivent ni au jeu ni à Moonlight). Aucune touche n'est jamais envoyée.
public sealed class InputHooks : IDisposable
{
    const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    const int WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C;
    const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B;
    static readonly HashSet<int> ModifierVks = new() { 0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C };

    [StructLayout(LayoutKind.Sequential)] struct KBDLLHOOKSTRUCT { public int vkCode, scanCode, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public int x, y, mouseData, flags, time; public IntPtr extra; }

    readonly Func<IReadOnlyDictionary<string, Bind>> _binds;
    readonly SynchronizationContext _ui;
    readonly Native.HookProc _kbProc, _msProc;
    readonly IntPtr _kbHook, _msHook;
    readonly Dictionary<int, string> _held = new();   // touche/bouton maintenu -> nom du raccourci
    readonly Dictionary<int, int> _lastDown = new();  // touche -> heure (ms) du dernier appui reçu
    Action<Bind?>? _capture;

    public event Action<string>? Down;
    public event Action<string>? Up;

    /// Raccourcis actifs à cet instant (les autres passent au jeu comme d'habitude). Nul = tous actifs.
    public Func<string, bool>? Enabled { get; set; }

    public InputHooks(Func<IReadOnlyDictionary<string, Bind>> binds)
    {
        _binds = binds;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _kbProc = KeyboardProc;
        _msProc = MouseProc;
        var mod = Native.GetModuleHandle(null);
        _kbHook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, mod, 0);
        _msHook = Native.SetWindowsHookEx(WH_MOUSE_LL, _msProc, mod, 0);
    }

    public bool Installed => _kbHook != IntPtr.Zero && _msHook != IntPtr.Zero;

    /// La prochaine touche (avec modificateurs) ou bouton souris 3/4/5 devient le raccourci. Échap annule.
    public void CaptureNext(Action<Bind?> done) => _capture = done;

    static (bool c, bool a, bool s) Mods() => (Native.IsDown(VK_CONTROL), Native.IsDown(VK_MENU), Native.IsDown(VK_SHIFT));

    /// Répétition automatique du clavier : les appuis arrivent toutes les ~30 ms (premier délai ≤ 1 s).
    const int RepeatWindowMs = 1100;

    bool HandleDown(int vk, int time, bool isMouse)
    {
        var (c, a, s) = Mods();
        if (_capture != null)
        {
            var cb = _capture;
            _capture = null;
            Bind? bind = vk == VK_ESCAPE ? null : new Bind { Vk = vk, Ctrl = c, Alt = a, Shift = s };
            _ui.Post(_ => cb(bind), null);
            return true;
        }

        if (_held.TryGetValue(vk, out var heldName))
        {
            // Répétition automatique : on continue d'intercepter sans relancer l'action.
            // Mais si le relâchement a été perdu (écran UAC, hook expiré…), un nouvel appui n'est pas une
            // répétition : un bouton souris ne se répète jamais, une touche ne se répète pas après une longue pause.
            bool repeat = !isMouse && unchecked(time - _lastDown[vk]) < RepeatWindowMs;
            _lastDown[vk] = time;
            if (repeat) return true;
            _held.Remove(vk);
            _ui.Post(_ => Up?.Invoke(heldName), null);
        }
        _lastDown[vk] = time;
        foreach (var (name, bind) in _binds())
        {
            if (!bind.Matches(vk, c, a, s) || Enabled?.Invoke(name) == false) continue;
            _held[vk] = name;
            _ui.Post(_ => Down?.Invoke(name), null);
            return true;
        }
        return false;
    }

    bool HandleUp(int vk)
    {
        if (!_held.Remove(vk, out var name)) return false;
        _ui.Post(_ => Up?.Invoke(name), null);
        return true;
    }

    IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            if (!ModifierVks.Contains(k.vkCode))
            {
                bool eat = msg is WM_KEYDOWN or WM_SYSKEYDOWN ? HandleDown(k.vkCode, k.time, false)
                         : msg is WM_KEYUP or WM_SYSKEYUP && HandleUp(k.vkCode);
                if (eat) return 1;
            }
        }
        return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            // Seuls les boutons 3/4/5 nous intéressent : les mouvements (des centaines par seconde) passent tout de suite.
            if (msg is WM_MBUTTONDOWN or WM_MBUTTONUP or WM_XBUTTONDOWN or WM_XBUTTONUP)
            {
                var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                int vk = msg is WM_MBUTTONDOWN or WM_MBUTTONUP ? 0x04
                       : ((m.mouseData >> 16) & 0xFFFF) == 1 ? 0x05 : 0x06;
                bool down = msg is WM_MBUTTONDOWN or WM_XBUTTONDOWN;
                bool eat = down ? HandleDown(vk, m.time, true) : HandleUp(vk);
                if (eat) return 1;
            }
        }
        return Native.CallNextHookEx(_msHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_kbHook);
        if (_msHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_msHook);
    }
}
