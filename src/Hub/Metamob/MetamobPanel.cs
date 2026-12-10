using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Onglet Metamob : une seule liste locale (sans compte) : la checklist Tour du Monde et captures (Bworkshop,
/// rangée par palier) et les archimonstres de la quête Ocre de metamob.fr hors de ces paliers. Page : metamob.html.
/// Les données de metamob.fr sont gardées sur le PC ; la progression est gardée par profil.
public sealed class MetamobPanel : WebTabPanel
{
    static readonly string[] Hosts = { "metamob.fr" };
    protected override string[] LinkHosts => Hosts;

    readonly MetamobStore _store = new();
    readonly HubConfig _cfg;
    string _profile = "";            // profil actif (le même que pour les guides)
    HashSet<int> _done = new();      // monstres cochés par ce profil (quête Metamob)
    string _bw = "{}";               // checklist Tour du Monde : cases et pierres du profil

    public MetamobPanel(HubConfig cfg, FileLog log) : base(log, "metamob.html", "Metamob", "Chargement de l’onglet…")
    {
        _cfg = cfg;
        AddTool(Picto.Refresh, "Retélécharger la quête Metamob", "reload");
        MetamobStore.CaptureChanged += OnCaptureChanged;
        _ = PrefetchAsync(); // après le lancement du hub, sans se mêler aux autres téléchargements
    }

    async Task PrefetchAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(100));
            await _store.DataJsonAsync();
        }
        catch (Exception ex) { Log.Write("Quête Metamob indisponible : " + Reason(ex)); }
    }

    protected override async Task OnMessage(string t, JsonElement m)
    {
        switch (t)
        {
            case "ready":
                LoadProfile();
                Post(InitMessage("init"));
                PostRaw("{\"t\":\"bw\",\"data\":" + ReadResource("bworkshop.json") + "}");
                await SendData(false);
                break;
            case "reload":
                await SendData(true);
                break;
            case "save":
                if (m.TryGetProperty("done", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    _done = arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out _)).Select(e => e.GetInt32()).ToHashSet();
                    _store.SaveDone(_profile, _done);
                }
                break;
            case "savebw":
                if (m.TryGetProperty("state", out var st))
                {
                    _store.SaveBw(_profile, st);
                    _bw = _store.LoadBw(_profile);
                }
                break;
        }
    }

    JsonObject InitMessage(string type) => new()
    {
        ["t"] = type, ["profile"] = _profile, ["done"] = Arr(_done), ["bw"] = JsonNode.Parse(_bw),
    };

    async Task SendData(bool force)
    {
        try { PostRaw("{\"t\":\"data\",\"data\":" + await _store.DataJsonAsync(force) + "}"); }
        catch (Exception ex) { Post(Error("Impossible de charger la quête Metamob : " + Reason(ex) + ". Il faut internet une première fois.")); }
    }

    void LoadProfile()
    {
        _profile = GuideStore.ActiveProfile(_cfg);
        _done = _store.LoadDone(_profile);
        _bw = _store.LoadBw(_profile);
    }

    /// Profil supprimé : sa progression part avec lui.
    public void ProfileDeleted(string name)
    {
        _store.DeleteDone(name);
        ProfileChanged();
    }

    /// Profil renommé : le fichier de sa progression suit.
    public void ProfileRenamed(string from, string to)
    {
        _store.RenameDone(from, to);
        ProfileChanged();
    }

    public void ProfileChanged()
    {
        if (_profile == GuideStore.ActiveProfile(_cfg)) return;
        LoadProfile();
        Post(new JsonObject { ["t"] = "done", ["done"] = Arr(_done), ["bw"] = JsonNode.Parse(_bw), ["profile"] = _profile });
    }

    /// Capture cochée depuis un guide ou l'onglet Boss : la checklist se met à jour sans recharger.
    void OnCaptureChanged(string profile)
    {
        if (profile != _profile) return;
        _bw = _store.LoadBw(_profile);
        Post(new JsonObject { ["t"] = "done", ["done"] = Arr(_done), ["bw"] = JsonNode.Parse(_bw), ["profile"] = _profile });
    }

    /// L'onglet vient d'être affiché.
    public void Activated()
    {
        ProfileChanged();
        Post(new JsonObject { ["t"] = "activated" });
    }
}
