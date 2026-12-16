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
    readonly MetamobSyncConfig _sync = MetamobSyncConfig.Load();
    readonly SemaphoreSlim _syncGate = new(1, 1);
    CancellationTokenSource? _debounce;
    DateTime _lastTry = DateTime.MinValue;
    string _syncStatus = "";
    string _bw = "{}";               // checklist Tour du Monde : cases et pierres du profil

    public MetamobPanel(HubConfig cfg, FileLog log) : base(log, "metamob.html", "Metamob", "Chargement de l’onglet…")
    {
        _cfg = cfg;
        AddTool(Picto.Refresh, "Retélécharger la quête Metamob", "reload");
        MetamobStore.CaptureChanged += OnCaptureChanged;
        _ = PrefetchAsync(); // après le lancement du hub, sans se mêler aux autres téléchargements
    }

    /// Clé API Metamob renseignée : le hub prépare l'onglet dès le lancement (synchro prête).
    public bool HasSyncKey => _sync.Key.Length > 0;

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
                    SyncSoon();
                }
                break;
            case "syncGet":
                PostSync();
                break;
            case "syncSave":
                _sync.Enabled = B(m, "enabled");
                string key = S(m, "key").Trim();
                if (key.Length > 0) { _sync.Key = key; _sync.User = ""; }
                _sync.Slug = S(m, "slug");
                _sync.User = S(m, "user");
                _sync.Save();
                PostSync();
                SyncSoon(0);
                break;
            case "syncTest":
                await SyncTest(S(m, "key").Trim());
                break;
            case "syncNow":
                await SyncNow();
                break;
            case "savebw":
                if (m.TryGetProperty("state", out var st))
                {
                    _ownSave = true;
                    try { _store.SaveBw(_profile, st); } finally { _ownSave = false; }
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

    /// Réglages de synchro : l'hôte (page Options) les pilote par ces deux points d'entrée.
    public event Action<JsonObject>? SyncState;
    public Task SyncMessage(JsonElement m) => OnMessage(S(m, "t"), m);

    void PostSync(JsonArray? quests = null)
    {
        var o = new JsonObject
        {
            ["t"] = "sync", ["enabled"] = _sync.Enabled, ["hasKey"] = _sync.Key.Length > 0, ["slug"] = _sync.Slug,
            ["user"] = _sync.User, ["last"] = _sync.LastUtc, ["status"] = _syncStatus, // la clé ne repart jamais vers la page
        };
        if (quests != null) o["quests"] = quests;
        Post(o);
        SyncState?.Invoke(o);
    }

    /// Teste la clé (saisie ou enregistrée) et liste les quêtes du compte ; la quête Ocre est choisie d'office.
    async Task SyncTest(string key)
    {
        if (key.Length == 0) key = _sync.Key;
        try
        {
            if (key.Length == 0) throw new InvalidOperationException("clé API manquante");
            var api = new MetamobApi(key);
            string user = await api.Me();
            var quests = await api.Quests();
            var arr = new JsonArray();
            foreach (var q in quests) arr.Add(new JsonObject { ["slug"] = q.slug, ["label"] = q.label, ["ocre"] = q.type == "ocre" });
            _syncStatus = quests.Count == 0 ? "Clé valide, mais aucune quête sur ce compte." : "Clé valide : " + user + ".";
            PostSync(arr);
        }
        catch (Exception ex) { _syncStatus = "Échec : " + Reason(ex); PostSync(); }
    }

    void SyncSoon(int seconds = 4)
    {
        if (!_sync.Enabled) return;
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ContinueWith(t => { if (!t.IsCanceled) _ = SyncNow(); });
    }

    /// Miroir avec metamob.fr : voir MetamobApi.Merge. Une case cochée pendant la synchro la relance au lieu d'être écrasée.
    async Task SyncNow()
    {
        if (_profile.Length == 0) LoadProfile(); // onglet pas encore ouvert
        if (!_sync.Enabled || _sync.Key.Length == 0 || _sync.Slug.Length == 0 || _profile.Length == 0) return;
        if (!await _syncGate.WaitAsync(0)) return;
        _lastTry = DateTime.UtcNow;
        try
        {
            _syncStatus = "Synchronisation…"; PostSync();
            string profile = _profile;
            var local = _done.ToHashSet();
            var merged = await new MetamobApi(_sync.Key).Sync(_sync.Slug, await _store.KnownIdsAsync(), _store.LoadSync(profile), local);
            _store.SaveSync(profile, merged);
            if (profile == _profile && _done.SetEquals(local))
            {
                if (!merged.SetEquals(local))
                {
                    _done = merged;
                    _store.SaveDone(profile, _done);
                    Post(new JsonObject { ["t"] = "done", ["done"] = Arr(_done), ["bw"] = JsonNode.Parse(_bw), ["profile"] = _profile });
                }
                _syncStatus = "Synchronisé.";
            }
            else { _syncStatus = "Synchronisé (cases changées entre-temps, nouvelle passe)."; SyncSoon(1); }
            _sync.LastUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _sync.Save();
        }
        catch (Exception ex) { _syncStatus = "Échec : " + Reason(ex); Log.Write("Synchro Metamob : " + Reason(ex)); }
        finally { _syncGate.Release(); PostSync(); }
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
    bool _ownSave; // la coche vient de cet onglet : pas la peine de lui renvoyer son propre état
    void OnCaptureChanged(string profile)
    {
        if (_ownSave || profile != _profile) return;
        _bw = _store.LoadBw(_profile);
        Post(new JsonObject { ["t"] = "done", ["done"] = Arr(_done), ["bw"] = JsonNode.Parse(_bw), ["profile"] = _profile });
    }

    /// L'onglet vient d'être affiché.
    public void Activated()
    {
        ProfileChanged();
        Post(new JsonObject { ["t"] = "activated" });
        if (DateTime.UtcNow - _lastTry > TimeSpan.FromMinutes(5)) SyncSoon(1);
    }
}
