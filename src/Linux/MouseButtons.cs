using System.Globalization;
using System.Runtime.InteropServices;

namespace DofusTurnFocus;

/// Boutons latéraux de la souris comme raccourcis. Wayland ne les donne pas aux applis et KDE ne les accepte pas dans ses raccourcis :
/// on lit /dev/input (groupe « input » requis), en lecture seule. Seules les PRESSES des boutons latéraux (0x113-0x117) sont retenues :
/// ni clavier, ni mouvements, ni clic gauche/droit/molette ; rien n'est stocké ni journalisé, rien n'est envoyé au jeu.
sealed class MouseButtons
{
    public static readonly Dictionary<int, string> Names = new()
    {
        [0x113] = "Latéral arrière", [0x114] = "Latéral avant", [0x115] = "Latéral 3", [0x116] = "Latéral 4", [0x117] = "Latéral 5",
    };

    public event Action<int>? Pressed;
    public bool Running { get; private set; }
    public int Devices => _open.Count;
    volatile bool _stop, _scanning;
    readonly HashSet<string> _open = new();
    readonly object _lock = new();

    [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags);
    [DllImport("libc")] static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] static extern nint read(int fd, byte[] buf, nint n);
    [StructLayout(LayoutKind.Sequential)] struct PollFd { public int fd; public short events; public short revents; }
    [DllImport("libc")] static extern int poll(ref PollFd fds, ulong n, int timeout);
    const int O_RDONLY = 0, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;

    /// Démarre l'écoute ; renvoie le nombre de souris ouvertes (0 = pas d'accès ou pas de souris à boutons latéraux).
    public int Start()
    {
        _stop = false; Running = true;
        Scan();
        if (!_scanning) { _scanning = true; new Thread(() => { while (!_stop) { Thread.Sleep(15000); if (!_stop) Scan(); } _scanning = false; }) { IsBackground = true }.Start(); } // souris branchée après coup
        return Devices;
    }

    /// Arrête : chaque lecteur relâche son fichier au plus tard 0,5 s plus tard.
    public void Stop() { _stop = true; Running = false; }

    void Scan()
    {
        try
        {
            foreach (var dir in Directory.GetDirectories("/sys/class/input", "event*"))
            {
                string ev = Path.GetFileName(dir), path = "/dev/input/" + ev;
                lock (_lock) { if (_open.Contains(path)) continue; }
                if (!HasSideButtons(dir)) continue;
                int fd = open(path, O_RDONLY | O_NONBLOCK | O_CLOEXEC);
                if (fd < 0) continue; // pas le droit : groupe input absent
                lock (_lock) _open.Add(path);
                new Thread(() => Loop(fd, path)) { IsBackground = true }.Start();
            }
        }
        catch { }
    }

    // capabilities/key : mots hexadécimaux (64 bits), le plus fort en premier
    static bool HasSideButtons(string dir)
    {
        try { return HasSideButtonsCaps(File.ReadAllText(Path.Combine(dir, "device/capabilities/key"))); } catch { return false; }
    }

    internal static bool HasSideButtonsCaps(string caps)
    {
        try
        {
            var words = caps.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool bit(int n) { int w = words.Length - 1 - n / 64; return w >= 0 && (ulong.Parse(words[w], NumberStyles.HexNumber) >> (n % 64) & 1) == 1; }
            return bit(0x110) && Names.Keys.Any(bit); // un bouton gauche et au moins un bouton latéral = une souris
        }
        catch { return false; }
    }

    void Loop(int fd, string path)
    {
        var buf = new byte[24 * 16]; // struct input_event (x86_64) : 16 octets d'heure, type, code, valeur
        var pfd = new PollFd { fd = fd, events = 1 };
        try
        {
            while (!_stop)
            {
                if (poll(ref pfd, 1, 500) <= 0) continue;
                nint n = read(fd, buf, buf.Length);
                if (n <= 0) break; // souris débranchée
                for (int i = 0; i + 24 <= n; i += 24)
                {
                    ushort type = BitConverter.ToUInt16(buf, i + 16), code = BitConverter.ToUInt16(buf, i + 18);
                    int value = BitConverter.ToInt32(buf, i + 20);
                    if (type == 1 && value == 1 && Names.ContainsKey(code)) Pressed?.Invoke(code);
                }
            }
        }
        finally { close(fd); lock (_lock) _open.Remove(path); }
    }
}
