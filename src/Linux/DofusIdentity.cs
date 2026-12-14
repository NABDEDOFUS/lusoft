using System.Text;
using System.Text.Json;

namespace DofusTurnFocus.Hub;

/// Dofus Linux titre toutes ses fenêtres « Dofus » (ni pseudo ni classe) : on reconnaît un compte à son processus.
/// Clé = ACCOUNT_ID de l'environnement du processus (posé par le lanceur de l'utilisateur, ex. dofus-manager), sinon l'--instanceId
/// de sa ligne de commande (stable seulement tant que le jeu reste lancé). Rien n'est lu dans le jeu, seulement /proc.
public static class DofusIdentity
{
    public static string? KeyOf(int pid)
    {
        if (pid <= 0) return null;
        try
        {
            foreach (var e in File.ReadAllText($"/proc/{pid}/environ", Encoding.UTF8).Split('\0'))
                if (e.StartsWith("ACCOUNT_ID=") && e.Length > 11) return e[11..];
            var args = File.ReadAllText($"/proc/{pid}/cmdline", Encoding.UTF8).Split('\0');
            int i = Array.IndexOf(args, "--instanceId");
            if (i >= 0 && i + 1 < args.Length) return "inst" + args[i + 1];
        }
        catch { }
        return null;
    }

    static Dictionary<string, string>? _labels;

    /// Libellé de départ (modifiable ensuite dans LuSoft) : section [accounts] de ~/.config/dofus-manager/config si elle existe.
    public static string? DefaultLabel(string key)
    {
        _labels ??= ReadLabels();
        return _labels.TryGetValue(key, out var l) ? l : null;
    }

    static Dictionary<string, string> ReadLabels()
    {
        var d = new Dictionary<string, string>();
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "dofus-manager", "config");
            bool inSection = false;
            foreach (var raw in File.ReadLines(file))
            {
                string line = raw.Trim();
                if (line.StartsWith('[')) { inSection = line == "[accounts]"; continue; }
                if (!inSection || line.Length == 0 || line[0] is '#' or ';') continue;
                int eq = line.IndexOf('=');
                if (eq > 0 && line[(eq + 1)..].Trim() is { Length: > 0 } v) d[line[..eq].Trim()] = v;
            }
        }
        catch { }
        return d;
    }
}

/// Nom et classe choisis par l'utilisateur pour chaque compte reconnu par DofusIdentity (~/.local/share/lusoft/linux-accounts.json).
public sealed class AccountStore
{
    public sealed class Entry { public string Name { get; set; } = ""; public string Class { get; set; } = ""; }

    static string FilePath => Path.Combine(AppPaths.Dir, "linux-accounts.json");
    readonly object _lock = new();
    readonly Dictionary<string, Entry> _map;

    public AccountStore()
    {
        try { _map = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { _map = new(); }
    }

    public Entry? Get(string key) { lock (_lock) return _map.GetValueOrDefault(key); }

    public void Set(string key, string name, string cls)
    {
        lock (_lock)
        {
            _map[key] = new Entry { Name = name, Class = cls };
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(_map, new JsonSerializerOptions { WriteIndented = true })); } catch { }
        }
    }
}
