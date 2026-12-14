using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DofusTurnFocus;

/// Messages échangés en UDP sur le réseau local.
///   agent -> hub : hello (toutes les 2 s), turn (début de tour détecté), info (texte pour le journal du hub)
///   hub -> agent : arm (poser le leurre), disarm (rendre le focus à Dofus), launch (lancer Dofus),
///                  update (chercher et installer une mise à jour), ack (réponse à hello)
///   dans les deux sens : clip (texte copié, pour le copier-coller à travers Moonlight)
public class Msg
{
    public string T { get; set; } = "";          // hello | turn | info | arm | disarm | launch
    public string Pc { get; set; } = "";         // nom du PC de l'agent
    public string? Char { get; set; }            // personnage concerné
    public string? Text { get; set; }            // info : message à afficher
    public List<CharInfo>? Chars { get; set; }   // hello : personnages connectés
    public int Port { get; set; }                // hello : port d'écoute de l'agent
    public string? Ver { get; set; }             // hello : version de l'agent (ex. 0.7)
    public string? Upd { get; set; }             // hello : état de mise à jour de l'agent
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Token { get; set; } = "";
    public long Ts { get; set; }                 // heure d'envoi (ms depuis 1970, UTC) : messages signés
    public string? Mac { get; set; }             // signature (après appairage), voir Secure
}

public class CharInfo
{
    public string Name { get; set; } = "";
    public string Class { get; set; } = "";
}

public static class Protocol
{
    public const int HubPort = 47810;
    public const int AgentPort = 47811;

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static byte[] Encode(Msg m) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(m, Json));

    public static Msg? Decode(byte[] data)
    {
        try { return JsonSerializer.Deserialize<Msg>(data, Json); } catch { return null; }
    }

    public static UdpClient Listen(int port)
    {
        var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        udp.EnableBroadcast = true;
        return udp;
    }

    /// Adresses de diffusion de chaque carte réseau active (ex : 192.168.1.255).
    /// Diffuser sur 255.255.255.255 seulement peut partir par une carte virtuelle ou non branchée.
    /// Liste gardée 30 s : l'agent diffuse toutes les 2 s, relire toutes les cartes réseau à chaque fois était inutile.
    public static List<IPAddress> BroadcastAddresses()
    {
        lock (BcLock)
        {
            if (Environment.TickCount64 - _bcAt < 30_000 && _bc.Count > 0) return _bc;
            _bc = ScanBroadcastAddresses();
            _bcAt = Environment.TickCount64;
            return _bc;
        }
    }
    static readonly object BcLock = new();
    static List<IPAddress> _bc = new();
    static long _bcAt = long.MinValue / 2;

    static List<IPAddress> ScanBroadcastAddresses()
    {
        var result = new List<IPAddress>();
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    var ip = ua.Address.GetAddressBytes();
                    if (ip[0] == 169 && ip[1] == 254) continue; // adresse automatique (pas de vrai réseau)
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var bc = new byte[4];
                    for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                    result.Add(new IPAddress(bc));
                }
            }
        }
        catch { }
        result.Add(IPAddress.Broadcast);
        return result.Distinct().ToList();
    }

    public static async Task BroadcastAsync(UdpClient udp, Msg m, int port, int repeat = 1)
    {
        foreach (var addr in BroadcastAddresses())
            await SendAsync(udp, m, new IPEndPoint(addr, port), repeat);
    }

    /// Envoie un message plusieurs fois (UDP peut perdre un paquet ; le destinataire dédoublonne par Id).
    public static async Task SendAsync(UdpClient udp, Msg m, IPEndPoint to, int repeat = 1)
    {
        var data = Encode(m);
        for (int i = 0; i < repeat; i++)
        {
            try { await udp.SendAsync(data, data.Length, to); } catch { }
            if (i < repeat - 1) await Task.Delay(25);
        }
    }
}

/// Mémorise les derniers Id reçus pour ignorer les doublons.
public class Dedup
{
    readonly Queue<string> _order = new();
    readonly HashSet<string> _set = new();

    public bool IsNew(string id)
    {
        if (!_set.Add(id)) return false;
        _order.Enqueue(id);
        if (_order.Count > 2000) _set.Remove(_order.Dequeue());
        return true;
    }
}

public static class AppPaths
{
    /// Dossier des réglages, créé une seule fois (avant : vérifié sur le disque à chaque sauvegarde).
    public static string Dir => _dir.Value;
    static readonly Lazy<string> _dir = new(() =>
    {
#if LINUX
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "lusoft"); // ~/.local/share/lusoft
#else
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DofusTurnFocus");
#endif
        Directory.CreateDirectory(d);
        return d;
    });
}

public class FileLog
{
    readonly string _path;
    readonly object _lock = new();
    public event Action<string>? Line;

    public FileLog(string fileName) => _path = Path.Combine(AppPaths.Dir, fileName);
    public string PathOnDisk => _path;

    public void Write(string text)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {text}";
        lock (_lock)
        {
            try { File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8); } catch { }
        }
        Line?.Invoke(line);
    }
}
