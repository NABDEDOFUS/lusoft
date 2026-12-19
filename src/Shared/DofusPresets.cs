using System.IO.Compression;
using System.Text.Json.Nodes;

namespace DofusTurnFocus;

/// Dispositions d'interface enregistrées par Dofus Unity (communes à tous les comptes du PC) :
/// copiées du PC du hub vers un PC distant pour avoir la même interface partout.
public static class DofusPresets
{
    const int MaxBytes = 2 * 1024 * 1024;
    internal static string? PathOverride { get; set; } // auto-test : autre emplacement que le vrai dossier de Dofus
    internal static Func<bool> DofusOpen { get; set; } = () => System.Diagnostics.Process.GetProcessesByName("Dofus").Length > 0;

    /// %USERPROFILE%\AppData\LocalLow\Ankama\Dofus\RELEASE\Shared\preset.json
    public static string FilePath => PathOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "AppData", "LocalLow", "Ankama", "Dofus", "RELEASE", "Shared", "preset.json");

    /// Noms des dispositions d'un fichier, ou null s'il n'a pas la forme attendue.
    public static List<string>? Names(byte[] json)
    {
        try
        {
            var list = JsonNode.Parse(json)?["savedPresets"]?["value"] as JsonArray;
            return list?.Select(p => (string?)p?["presetName"] ?? "?").ToList();
        }
        catch { return null; }
    }

    /// Lit le fichier de ce PC (même si Dofus est ouvert) et l'emballe pour le réseau (gzip + base64).
    public static (string? packed, int count, string? error) Pack()
    {
        try
        {
            if (!File.Exists(FilePath)) return (null, 0, "aucune interface Dofus enregistrée sur ce PC");
            byte[] raw;
            using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream()) { fs.CopyTo(ms); raw = ms.ToArray(); }
            var names = Names(raw);
            if (names == null) return (null, 0, "fichier d'interfaces Dofus illisible");
            using var outMs = new MemoryStream();
            using (var gz = new GZipStream(outMs, CompressionLevel.SmallestSize)) gz.Write(raw);
            return (Convert.ToBase64String(outMs.ToArray()), names.Count, null);
        }
        catch (Exception ex) { return (null, 0, ex.Message); }
    }

    /// Pose les dispositions reçues. Refusé si Dofus est ouvert (il réécrirait le fichier en se fermant).
    /// L'ancien fichier est gardé à côté : preset.json.avant-lusoft-AAAAMMJJ-HHMMSS.
    public static string Install(string packed)
    {
        byte[] raw;
        try
        {
            using var inMs = new MemoryStream(Convert.FromBase64String(packed));
            using var gz = new GZipStream(inMs, CompressionMode.Decompress);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = gz.Read(buf)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > MaxBytes) return "Interfaces Dofus : fichier reçu trop gros, ignoré.";
            }
            raw = ms.ToArray();
        }
        catch { return "Interfaces Dofus : données reçues illisibles."; }

        var names = Names(raw);
        if (names == null || names.Count == 0) return "Interfaces Dofus : fichier reçu invalide, rien n'a été changé.";
        if (DofusOpen())
            return "Interfaces Dofus non copiées : ferme Dofus sur ce PC puis recommence (il réécrirait le fichier en se fermant).";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (File.Exists(FilePath))
                File.Copy(FilePath, FilePath + ".avant-lusoft-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
            string tmp = FilePath + ".lusoft-tmp";
            File.WriteAllBytes(tmp, raw);
            File.Move(tmp, FilePath, true);
            return $"Interfaces Dofus copiées ({names.Count} : {string.Join(", ", names.Select(x => $"« {x} »"))}). Choisis-les dans Dofus, menu des interfaces.";
        }
        catch (Exception ex) { return "Interfaces Dofus non copiées : " + ex.Message; }
    }
}
