using System.Text.Json;

namespace DofusTurnFocus.Hub;

/// Au lancement : reprend la progression de Ganymède Officiel (conf.json, lu seulement, jamais modifié) dans les profils LuSoft
/// du même nom. Sens unique et sans régression : on garde l'étape la plus avancée des deux et la réunion des cases cochées.
/// Ni Ganymède ni Syncthing ne voient le moindre changement.
public static class GanymedeImport
{
    public static string DefaultConf => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "com.ganymede.ganymede-app", "conf.json");

    /// Renvoie une ligne de journal (null : rien à importer ou rien de nouveau).
    public static string? Run(GuideStore store, HubConfig cfg, string? conf = null)
    {
        conf ??= DefaultConf;
        if (!File.Exists(conf)) return null;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllText(conf)); }
        catch { return "Ganymède : conf.json illisible, import ignoré."; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Array) return null;
            string inUseId = root.TryGetProperty("profileInUse", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : "";
            string dir = Path.GetDirectoryName(conf)!;
            var existing = store.Profiles();

            var plans = new List<(string name, GuideStore.Profile profile, bool created)>();
            string? inUseName = null;
            int guides = 0, boxes = 0;
            foreach (var p in profiles.EnumerateArray())
            {
                string name = GuideStore.CleanName(p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "");
                if (name.Length == 0 || !p.TryGetProperty("progresses", out var prog) || prog.ValueKind != JsonValueKind.Array) continue;
                if (p.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == inUseId) inUseName = name;
                string? match = existing.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
                var target = match != null ? store.LoadProfile(match) : new GuideStore.Profile();
                var (g, b) = Merge(target, prog, gid => StepCount(dir, gid));
                if (g == 0 && match != null) continue;
                if (g == 0 && b == 0 && target.Progress.Count == 0) continue; // profil Ganymède vide : pas la peine de le créer
                plans.Add((match ?? name, target, match == null));
                guides += g; boxes += b;
            }
            if (plans.Count == 0) return null;

            Backup();
            foreach (var (name, profile, _) in plans) store.SaveProfile(name, profile);
            // première importation : si le profil actif de LuSoft est encore vierge, on prend celui qu'utilise Ganymède
            if (inUseName != null && plans.Any(x => x.created && x.name == inUseName) && IsPristine(store, cfg.GuideProfile))
            {
                cfg.GuideProfile = inUseName;
                cfg.Save();
            }
            return $"Ganymède : {guides} guide(s) et {boxes} case(s) importés dans {string.Join(", ", plans.Select(x => "« " + x.name + " »"))}.";
        }
    }

    static bool IsPristine(GuideStore store, string name)
    {
        if (name.Length == 0) return true;
        var p = store.LoadProfile(name);
        return p.Progress.Count == 0 && p.Seen.Count == 0 && p.Checks.Count == 0;
    }

    /// Fusionne les progressions d'un profil Ganymède dans un profil LuSoft. Renvoie (guides modifiés, cases ajoutées).
    /// Ganymède : currentStep = étape courante (1 = première, 0 = pas commencé) ; steps = { "<étape à partir de 0>": { checkboxes: [<case à partir de 0>] } }.
    /// LuSoft : étapes et cases comptées à partir de 1. shortcut: l'indexation de currentStep est déduite de 115 guides réels, pas d'une doc, à revérifier si les étapes semblent décalées.
    public static (int guides, int boxes) Merge(GuideStore.Profile target, JsonElement progresses, Func<int, int> stepCount)
    {
        int guides = 0, boxes = 0;
        foreach (var g in progresses.EnumerateArray())
        {
            if (!g.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out int id) || id <= 0) continue;
            bool changed = false;
            if (g.TryGetProperty("currentStep", out var cs) && cs.ValueKind == JsonValueKind.Number && cs.TryGetInt32(out int cur) && cur >= 1)
            {
                int len = stepCount(id), step = len > 0 ? Math.Min(cur, len) : cur;
                if (!target.Progress.TryGetValue(id, out int old) || step > old) { target.Progress[id] = step; changed = true; }
            }
            if (g.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Object)
                foreach (var s in steps.EnumerateObject())
                {
                    if (!int.TryParse(s.Name, out int k) || k < 0 || !s.Value.TryGetProperty("checkboxes", out var cbs) || cbs.ValueKind != JsonValueKind.Array) continue;
                    string key = id + ":" + (k + 1);
                    foreach (var cb in cbs.EnumerateArray())
                    {
                        if (!cb.TryGetInt32(out int idx) || idx < 0 || idx >= 500) continue;
                        if (!target.Checks.TryGetValue(key, out var list)) target.Checks[key] = list = new List<int>();
                        if (list.Contains(idx + 1)) continue;
                        list.Add(idx + 1); boxes++; changed = true;
                    }
                }
            if (!changed) continue;
            guides++;
            target.Seen.TryAdd(id, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            target.Hidden.Remove(id); // progression nouvelle : le guide revient dans « Mes guides »
        }
        return (guides, boxes);
    }

    /// Nombre d'étapes du guide d'après le fichier téléchargé par Ganymède (0 s'il manque).
    static int StepCount(string dir, int id)
    {
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "guides", id + ".json")));
            return d.RootElement.TryGetProperty("steps", out var s) && s.ValueKind == JsonValueKind.Array ? s.GetArrayLength() : 0;
        }
        catch { return 0; }
    }

    /// Copie des profils LuSoft avant d'y écrire (les 5 dernières sont gardées).
    static void Backup()
    {
        string src = Path.Combine(AppPaths.Dir, "guides", "profils");
        if (!Directory.Exists(src)) return;
        string dst = src + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src, "*.json")) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), overwrite: true);
        foreach (var old in Directory.GetDirectories(Path.GetDirectoryName(src)!, "profils.bak-*").OrderByDescending(x => x).Skip(5))
            try { Directory.Delete(old, true); } catch { }
    }
}
