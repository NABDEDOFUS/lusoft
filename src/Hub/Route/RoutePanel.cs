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

    /// Demande d'ouverture d'un guide GP (son id) depuis une étape.
    public event Action<int>? OpenGuide;

    public sealed class Progress
    {
        public HashSet<int> Steps { get; set; } = new();
        public HashSet<string> Quests { get; set; } = new();
    }

    public RoutePanel(HubConfig cfg, FileLog log) : base(log, "route.html", "Route", "Chargement de la route…")
    {
        _cfg = cfg;
    }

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
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Progress { Steps = new(_prog.Steps.OrderBy(i => i)), Quests = new(_prog.Quests.OrderBy(q => q)) }));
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
                PostRaw("{\"t\":\"init\",\"route\":" + ReadResource("route.json") + State()["{\"t\":\"done\"".Length..]);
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
    string State() => new JsonObject { ["t"] = "done", ["done"] = Arr(_prog.Steps), ["quests"] = Arr(_prog.Quests), ["profile"] = _profile }.ToJsonString();

    /// Profil actif changé (onglet Comptes) : progression de ce profil.
    public void ProfileChanged()
    {
        if (_profile.Length == 0 || _profile == GuideStore.ActiveProfile(_cfg)) return;
        _profile = GuideStore.ActiveProfile(_cfg);
        _prog = Load(_profile);
        PostRaw(State());
    }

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

    public void Activated() => ProfileChanged();
}
