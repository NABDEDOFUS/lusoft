using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Onglet Route : route Rush Sylvestre intégrée à l'exe (route.json), étapes et quêtes à cocher par profil.
/// Chaque étape ouvre le guide GP concerné dans l'onglet Guides. Page : route.html.
public sealed class RoutePanel : WebTabPanel
{
    static readonly string[] Hosts = { "dofuspourlesnoobs.com" };
    protected override string[] LinkHosts => Hosts;

    readonly HubConfig _cfg;
    readonly string _dir = Path.Combine(AppPaths.Dir, "route");
    string _profile = "";
    Progress _prog = new();
    readonly MetamobStore _meta = new(); // captures cochées (partagées avec Guides, Boss et Metamob)

    /// Demande d'ouverture d'un guide GP (son id) depuis une étape.
    public event Action<int>? OpenGuide;

    public sealed class Progress
    {
        public HashSet<int> Steps { get; set; } = new();
        public HashSet<string> Quests { get; set; } = new();
        public Dictionary<int, int> Last { get; set; } = new(); // étape de chaque guide à la dernière synchro : un recul décoche la route
    }

    public RoutePanel(HubConfig cfg, FileLog log) : base(log, "route.html", "Route", "Chargement de la route…")
    {
        _cfg = cfg;
        // capture cochée ailleurs (ou ici) : les cases des étapes suivent, sans replier la page
        MetamobStore.CaptureChanged += p => { if (_profile.Length > 0 && p == _profile) Post(new JsonObject { ["t"] = "captured", ["ids"] = Arr(_meta.CapturedIds(p)) }); };
    }

    /// Retour sur l'onglet : la page replie tout (visibilitychange ne se déclenche pas sous WebView2).
#if !LINUX
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) PostRaw("{\"t\":\"show\"}"); }
#endif

    string PathOf(string profile) => Path.Combine(_dir, GuideStore.CleanName(profile) + ".json");

    Progress Load(string profile)
    {
        try { if (File.Exists(PathOf(profile))) return JsonSerializer.Deserialize<Progress>(File.ReadAllText(PathOf(profile))) ?? new(); } catch { }
        return new();
    }

    void Save()
    {
        if (GuideStore.CleanName(_profile).Length == 0) return;
        try
        {
            Directory.CreateDirectory(_dir);
            string tmp = PathOf(_profile) + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Progress { Steps = new(_prog.Steps.OrderBy(i => i)), Quests = new(_prog.Quests.OrderBy(q => q)), Last = _prog.Last }));
            File.Move(tmp, PathOf(_profile), overwrite: true);
        }
        catch (Exception ex) { Log.Write("Route : sauvegarde impossible : " + ex.Message); }
    }

    protected override Task OnMessage(string t, JsonElement m)
    {
        switch (t)
        {
            case "ready":
                _profile = GuideStore.ActiveProfile(_cfg);
                _prog = Load(_profile);
                SyncFromGuides();
                PostRaw("{\"t\":\"init\",\"captures\":" + MetamobStore.CaptureList().ToJsonString() + ",\"route\":" + ReadResource("route.json") + State()["{\"t\":\"done\"".Length..]);
                break;
            case "step":
            {
                int id = I(m, "id");
                if (id is <= 0 or > 500) break;
                bool on = B(m, "on");
                if (on) _prog.Steps.Add(id); else _prog.Steps.Remove(id);
                if (m.TryGetProperty("keys", out var keys) && keys.ValueKind == JsonValueKind.Array)
                    foreach (var k in keys.EnumerateArray().Take(200))
                        if (k.ValueKind == JsonValueKind.String && k.GetString() is { Length: > 0 and <= 20 } key)
                            if (on) _prog.Quests.Add(key); else _prog.Quests.Remove(key);
                Save();
                break;
            }
            case "quest":
            {
                string key = S(m, "key");
                if (key.Length is 0 or > 20) break;
                if (B(m, "on")) _prog.Quests.Add(key); else _prog.Quests.Remove(key);
                Save();
                break;
            }
            case "capture":
            {
                string id = S(m, "id");
                if (id.Length is 0 or > 80) break;
                _meta.SetCaptured(_profile, id, B(m, "on"));
                break;
            }
            case "gp":
            {
                int id = I(m, "id");
                if (id > 0) OpenGuide?.Invoke(id);
                break;
            }
        }
        return Task.CompletedTask;
    }

    /// Progression du profil, en JSON. Le début de l'objet ({"t":"done") est remplacé pour le message d'ouverture.
    string State() => new JsonObject { ["t"] = "done", ["done"] = Arr(_prog.Steps), ["quests"] = Arr(_prog.Quests), ["captured"] = Arr(_meta.CapturedIds(_profile)), ["profile"] = _profile }.ToJsonString();

    /// Profil actif changé (onglet Comptes) : progression de ce profil.
    public void ProfileChanged()
    {
        if (_profile.Length == 0 || _profile == GuideStore.ActiveProfile(_cfg)) return;
        _profile = GuideStore.ActiveProfile(_cfg);
        _prog = Load(_profile);
        SyncFromGuides();
        PostRaw(State());
    }

    /// Coche depuis la progression des guides (jamais décoché ici) : une étape dont tous les guides GP sont
    /// terminés, et une quête dont le guide a dépassé l'étape de sa fin. Renvoie true si quelque chose a changé.
    bool SyncFromGuides()
    {
        var steps = JsonNode.Parse(ReadResource("route.json"))?["steps"]?.AsArray() ?? new JsonArray();
        var prog = GuideStore.ProgressOf(_profile);
        bool Finished(int gid) => prog.TryGetValue(gid, out var p) && p.steps > 0 && p.cur >= p.steps;

        // quêtes passées : titre → vrai si un guide du profil a dépassé l'étape où elle se termine
        var passed = new HashSet<string>();
        foreach (var st in steps)
            foreach (var g in st?["gp"]?.AsArray() ?? new JsonArray())
            {
                int gid = GuideStore.Int(g?["id"]);
                if (!prog.TryGetValue(gid, out var p) || p.cur <= 0) continue;
                foreach (var (title, end) in GuideStore.QuestEnds(gid)) if (p.cur > end) passed.Add(QuestKey(title));
            }

        // guides revenus en arrière depuis la dernière synchro : leurs quêtes et étapes ne sont plus faites
        var back = new HashSet<int>(prog.Where(kv => _prog.Last.TryGetValue(kv.Key, out int was) && kv.Value.cur < was).Select(kv => kv.Key));
        var undone = new HashSet<string>();
        foreach (var st in steps)
            foreach (var g in st?["gp"]?.AsArray() ?? new JsonArray())
            {
                int gid = GuideStore.Int(g?["id"]);
                if (!back.Contains(gid)) continue;
                foreach (var (title, end) in GuideStore.QuestEnds(gid)) if (prog[gid].cur <= end) undone.Add(QuestKey(title));
            }

        bool changed = false;
        foreach (var kv in prog) if (!_prog.Last.TryGetValue(kv.Key, out int l) || l != kv.Value.cur) { _prog.Last[kv.Key] = kv.Value.cur; changed = true; }
        foreach (var st in steps)
        {
            int id = GuideStore.Int(st?["id"]);
            if (back.Count > 0 && (st?["gp"]?.AsArray() ?? new JsonArray()).Any(g => back.Contains(GuideStore.Int(g?["id"]))) && !(st!["gp"]!.AsArray().All(g => Finished(GuideStore.Int(g?["id"]))))
                && _prog.Steps.Remove(id)) changed = true;
            var qs = st?["quetes"]?.AsArray() ?? new JsonArray();
            for (int j = 0; j < qs.Count; j++)
                if (undone.Contains(QuestKey(GuideStore.Str(qs[j]?["t"]))) && !passed.Contains(QuestKey(GuideStore.Str(qs[j]?["t"]))) && _prog.Quests.Remove(id + ":" + j)) changed = true;
            var gps = st?["gp"]?.AsArray();
            if (gps is { Count: > 0 } && !_prog.Steps.Contains(id) && gps.All(g => Finished(GuideStore.Int(g?["id"]))))
            { _prog.Steps.Add(id); changed = true; }
            var quetes = st?["quetes"]?.AsArray() ?? new JsonArray();
            for (int j = 0; j < quetes.Count; j++)
                if (passed.Contains(QuestKey(GuideStore.Str(quetes[j]?["t"]))) && _prog.Quests.Add(id + ":" + j)) changed = true;
        }
        if (changed) Save();
        return changed;
    }

    /// Titre de quête comparable : la route met un point final (« Ça sent le gaz. ») que le guide n'a pas, et les apostrophes diffèrent.
    static string QuestKey(string title) => title.Trim().TrimEnd('.', ' ').Replace('’', '\'').ToLowerInvariant();

    public void ProfileRenamed(string from, string to)
    {
        try { if (File.Exists(PathOf(from)) && PathOf(from) != PathOf(to)) File.Move(PathOf(from), PathOf(to), overwrite: true); } catch { }
        if (_profile == from) _profile = to;
        ProfileChanged();
    }

    public void ProfileDeleted(string name)
    {
        if (GuideStore.CleanName(name).Length > 0) try { File.Delete(PathOf(name)); } catch { }
        ProfileChanged();
    }

    public void Activated()
    {
        ProfileChanged();
        if (_profile.Length > 0 && SyncFromGuides()) PostRaw(State());
    }
}
