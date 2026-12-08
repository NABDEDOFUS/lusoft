// TurnProbe v0.2 : prototype de test.
// Journalise, pour comprendre ce que fait Dofus au début du tour :
//   - les notifications Windows (toasts) ;
//   - chaque changement de fenêtre au premier plan ;
//   - chaque clignotement de fenêtre dans la barre des tâches (FlashWindow).

using System.Runtime.InteropServices;
using System.Text;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace TurnProbe;

static class Program
{
    static readonly object LogLock = new();
    static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "turnprobe.log");

    public static void Log(string line)
    {
        string stamped = $"[{DateTime.Now:HH:mm:ss.fff}] {line}";
        lock (LogLock)
        {
            Console.WriteLine(stamped);
            try { File.AppendAllText(LogPath, stamped + Environment.NewLine, Encoding.UTF8); } catch { }
        }
    }

    static async Task Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Log("TurnProbe v0.2 démarré. Journal : " + LogPath);

        // Thread dédié aux événements fenêtres (focus + clignotements) avec sa boucle de messages.
        var winThread = new Thread(() =>
        {
            using var watcher = new WindowWatcher();
            System.Windows.Forms.Application.Run();
        });
        winThread.SetApartmentState(ApartmentState.STA);
        winThread.IsBackground = true;
        winThread.Start();

        await WatchNotifications();
    }

    static async Task WatchNotifications()
    {
        var listener = UserNotificationListener.Current;
        var access = await listener.RequestAccessAsync();
        if (access != UserNotificationListenerAccessStatus.Allowed)
        {
            Log($"Accès aux notifications refusé ({access}). Le suivi des fenêtres continue.");
            Log("Pour les notifications : Paramètres > Confidentialité > Notifications, puis relance.");
            await Task.Delay(Timeout.Infinite);
            return;
        }

        Log("Accès aux notifications OK. En attente... (Ctrl+C pour quitter)");

        var seen = new HashSet<uint>();
        bool firstPass = true;

        while (true)
        {
            try
            {
                var notifs = await listener.GetNotificationsAsync(NotificationKinds.Toast);
                var current = new HashSet<uint>();

                foreach (var n in notifs)
                {
                    current.Add(n.Id);
                    if (!seen.Add(n.Id) || firstPass) continue;

                    string app = "?";
                    try { app = n.AppInfo?.DisplayInfo?.DisplayName ?? "?"; } catch { }

                    var texts = new List<string>();
                    try
                    {
                        var binding = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                        if (binding != null)
                            texts.AddRange(binding.GetTextElements().Select(t => t.Text));
                    }
                    catch { }

                    Log("=== NOTIFICATION ===");
                    Log($"  Application : {app}");
                    for (int i = 0; i < texts.Count; i++)
                        Log($"  Texte[{i}]   : {texts[i]}");
                    Log($"  Premier plan : {Win.Describe(Win.GetForegroundWindow())}");
                }

                seen.IntersectWith(current);
                firstPass = false;
            }
            catch (Exception ex)
            {
                Log("Erreur notifications : " + ex.Message);
            }

            await Task.Delay(300);
        }
    }
}

/// Fenêtre invisible qui reçoit les messages du shell (clignotements, activations)
/// et un hook sur les changements de premier plan.
sealed class WindowWatcher : System.Windows.Forms.NativeWindow, IDisposable
{
    const int HSHELL_WINDOWACTIVATED = 4;
    const int HSHELL_RUDEAPPACTIVATED = 0x8004;
    const int HSHELL_FLASH = 0x8006;
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    const uint WINEVENT_OUTOFCONTEXT = 0;

    readonly uint _shellMsg;
    readonly IntPtr _hook;
    readonly Win.WinEventDelegate _hookProc; // gardé en champ pour ne pas être collecté

    public WindowWatcher()
    {
        CreateHandle(new System.Windows.Forms.CreateParams { Caption = "TurnProbeWatcher" });
        _shellMsg = Win.RegisterWindowMessage("SHELLHOOK");
        bool shellOk = Win.RegisterShellHookWindow(Handle);

        _hookProc = OnForegroundChanged;
        _hook = Win.SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                                    _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);

        Program.Log($"Suivi des fenêtres : premier plan {(_hook != IntPtr.Zero ? "OK" : "ÉCHEC")}, " +
                    $"clignotements {(shellOk ? "OK" : "ÉCHEC")}");
    }

    void OnForegroundChanged(IntPtr hWinEventHook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        Program.Log($"FOCUS -> {Win.Describe(hwnd)}");
    }

    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        if (_shellMsg != 0 && m.Msg == (int)_shellMsg)
        {
            int code = (int)m.WParam.ToInt64();
            if (code == HSHELL_FLASH)
                Program.Log($"CLIGNOTEMENT -> {Win.Describe(m.LParam)}");
            else if (code == HSHELL_RUDEAPPACTIVATED || code == HSHELL_WINDOWACTIVATED)
                Program.Log($"ACTIVATION (shell) -> {Win.Describe(m.LParam)}");
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) Win.UnhookWinEvent(_hook);
        Win.DeregisterShellHookWindow(Handle);
        DestroyHandle();
    }
}

static class Win
{
    public delegate void WinEventDelegate(IntPtr hWinEventHook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string msg);
    [DllImport("user32.dll")] public static extern bool RegisterShellHookWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool DeregisterShellHookWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventDelegate proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);

    public static string Describe(IntPtr h)
    {
        if (h == IntPtr.Zero) return "(aucune)";
        var t = new StringBuilder(256);
        var c = new StringBuilder(256);
        GetWindowText(h, t, t.Capacity);
        GetClassName(h, c, c.Capacity);
        string cls = c.ToString();
        string tag = cls == "UnityWndClass" ? "  [DOFUS]"
                   : t.ToString().Contains("Moonlight", StringComparison.OrdinalIgnoreCase) ? "  [MOONLIGHT]"
                   : "";
        return $"\"{t}\" (classe {cls}){tag}";
    }
}
