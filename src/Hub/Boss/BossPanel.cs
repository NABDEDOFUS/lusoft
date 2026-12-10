using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Onglet Boss : fiche de combat de chaque boss (PV, PA/PM, tacle, fuite, esquives, résistances, sorts),
/// calculs avec les stats du joueur et notes personnelles. Page : boss.html.
public sealed class BossPanel : WebTabPanel
{
    static readonly string[] Hosts = { "dofusdb.fr" };
    protected override string[] LinkHosts => Hosts;

    readonly BossStore _store = new();
    readonly MetamobStore _meta = new();
    readonly Dictionary<int, string> _notes;
    readonly Dictionary<string, int> _stats;
    readonly WoodButton _back;
    static readonly string[] StatKeys = { "rpa", "rpm", "fui", "tac", "pp" };

    readonly HubConfig _cfg;
    string _profile = "";            // profil actif (le même que pour les guides)
    HashSet<int> _done = new();      // succès accomplis par ce profil

    public BossPanel(HubConfig cfg, FileLog log) : base(log, "boss.html", "Boss", "Chargement des boss…")
    {
        _cfg = cfg;
        _notes = _store.LoadNotes();
        _stats = _store.LoadStats();
        _back = AddTool(Picto.Back, "Retour à la liste des boss", "back", visible: false);
        MetamobStore.CaptureChanged += OnCaptureChanged;
        _ = PrefetchAsync(); // dès le lancement du hub, même si l'onglet Boss n'est jamais ouvert
    }

    protected override async Task OnMessage(string t, JsonElement m)
    {
        switch (t)
        {
            case "ready":
            {
                var stats = new JsonObject();
                foreach (var k in StatKeys) stats[k] = _stats.TryGetValue(k, out int v) ? v : 0;
                var notes = new JsonObject();
                foreach (var (id, text) in _notes) notes[id.ToString()] = text;
                var pictos = _store.CachedPictos(out bool allPictos);
                LoadProfile();
                Post(new JsonObject { ["t"] = "init", ["stats"] = stats, ["notes"] = notes, ["closed"] = Arr(_store.LoadClosedSections()), ["pictos"] = pictos,
                                      ["done"] = Arr(_done), ["profile"] = _profile, ["captures"] = MetamobStore.CaptureList(),
                                      ["captured"] = Arr(_meta.CapturedIds(_profile)) });
                // premier lancement : téléchargement en arrière-plan, sans retarder la liste
                if (!allPictos) _ = Task.Run(async () => { var p = await _store.DownloadPictosAsync(); Post(new JsonObject { ["t"] = "pictos", ["pictos"] = p }); });
                await SendList(false);
                break;
            }
            case "list":
                await SendList(B(m, "force"));
                break;
            case "view":
                _back.Visible = B(m, "detail");
                break;
            case "spells":
            {
                int id = I(m, "id");
                if (id <= 0 || !m.TryGetProperty("ids", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
                var ids = arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out _)).Select(e => e.GetInt32()).Where(i => i > 0).Distinct().Take(100).ToArray();
                try { PostRaw($"{{\"t\":\"spells\",\"id\":{id},\"spells\":{await _store.SpellsJsonAsync(id, ids)}}}"); }
                catch (Exception ex) { Post(new JsonObject { ["t"] = "spells", ["id"] = id, ["error"] = "Sorts indisponibles : " + Reason(ex) }); }
                break;
            }
            case "drops":
            {
                int id = I(m, "id");
                if (id <= 0) return;
                try { PostRaw($"{{\"t\":\"drops\",\"id\":{id},\"drops\":{await _store.DropsJsonAsync(id)}}}"); }
                catch (Exception ex) { Post(new JsonObject { ["t"] = "drops", ["id"] = id, ["error"] = "Butin indisponible : " + Reason(ex) }); }
                break;
            }
            case "info":
            {
                int id = I(m, "id");
                if (id <= 0) return;
                try { PostRaw($"{{\"t\":\"info\",\"id\":{id},\"info\":{await _store.InfoJsonAsync(id)}}}"); }
                catch (Exception ex) { Post(new JsonObject { ["t"] = "info", ["id"] = id, ["error"] = "Infos indisponibles : " + Reason(ex) }); }
                break;
            }
            case "tips":
            {
                int id = I(m, "id");
                string name = S(m, "name");
                if (id <= 0 || name.Length == 0 || name.Length > 120) return;
                try { PostRaw($"{{\"t\":\"tips\",\"id\":{id},\"tips\":{await _store.TipsJsonAsync(name)}}}"); }
                catch (Exception ex) { Post(new JsonObject { ["t"] = "tips", ["id"] = id, ["error"] = "Astuces indisponibles : " + Reason(ex) }); }
                break;
            }
            case "sections":
                if (m.TryGetProperty("closed", out var cl) && cl.ValueKind == JsonValueKind.Array)
                    _store.SaveClosedSections(cl.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Take(20));
                break;
            case "ach":
            {
                int id = I(m, "id");
                if (id <= 0) return;
                if (B(m, "on")) _done.Add(id); else _done.Remove(id);
                _store.SaveDone(_profile, _done);
                break;
            }
            case "capture":
            {
                string id = S(m, "id");
                if (id.Length is 0 or > 80) return;
                _meta.SetCaptured(_profile, id, B(m, "on")); // les guides et Metamob suivent
                break;
            }
            case "note":
            {
                int id = I(m, "id");
                if (id <= 0) return;
                string text = S(m, "text");
                if (text.Length > 4000) text = text[..4000];
                if (text.Trim().Length == 0) _notes.Remove(id); else _notes[id] = text;
                _store.SaveNotes(_notes);
                break;
            }
            case "stats":
                if (m.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object)
                {
                    foreach (var k in StatKeys)
                        if (st.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n)) _stats[k] = Math.Clamp(n, 0, 9999);
                    _store.SaveStats(_stats);
                }
                break;
        }
    }

    bool _prefetching;

    /// Captures cochées du profil actif (depuis un guide ou l'onglet Metamob) : marque dans la liste des boss.
    void PostCaptured() => Post(new JsonObject { ["t"] = "captured", ["ids"] = Arr(_meta.CapturedIds(_profile)) });

    void OnCaptureChanged(string profile)
    {
        if (profile == _profile) PostCaptured();
    }

    /// Une fois par lancement : fiches complètes (sorts, butin, infos, astuces) et images de tous les boss gardées
    /// sur le disque, pour tout consulter hors ligne. Tourne sur le fil de l'interface (pas d'accès concurrent),
    /// en attendant le réseau sans le bloquer.
    async Task PrefetchAsync()
    {
        if (_prefetching) return;
        _prefetching = true;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(40)); // laisse le hub démarrer (et les guides GP se précharger)
            int n = await _store.PrefetchAllAsync();
            if (n > 0) Log.Write($"Fiches de boss gardées pour le hors ligne : {n}.");
        }
        catch (Exception ex) { Log.Write("Préchargement des boss interrompu : " + Reason(ex)); }
    }

    string? _sentList; // dernière liste envoyée : pas de renvoi identique à chaque ouverture de l'onglet

    async Task SendList(bool force)
    {
        try
        {
            string json = await _store.ListJsonAsync(force);
            if (!force && ReferenceEquals(json, _sentList)) return;
            _sentList = json;
            PostRaw("{\"t\":\"list\",\"boss\":" + json + "}");
            // noms des succès pour le survol de la liste (disque d'abord, puis les manquants en ligne)
            var ids = new List<int>();
            foreach (var b in (System.Text.Json.Nodes.JsonNode.Parse(json) as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                foreach (var a in b["ach"] as JsonArray ?? new JsonArray()) ids.Add(GuideStore.Int(a));
            if (ids.Count > 0) Post(new JsonObject { ["t"] = "achnames", ["names"] = await _store.AchNamesAsync(ids) });
        }
        catch (Exception ex) { Post(Error("Impossible de charger les boss : " + Reason(ex))); }
    }

    void LoadProfile()
    {
        _profile = GuideStore.ActiveProfile(_cfg);
        _done = _store.LoadDone(_profile);
    }

    /// Le profil actif a changé (onglet Comptes ou Guides) : succès de ce profil.
    /// Profil supprimé : ses succès cochés partent avec lui (un profil recréé sous ce nom repart de zéro).
    public void ProfileDeleted(string name)
    {
        _store.DeleteDone(name);
        ProfileChanged();
    }

    /// Profil renommé : le fichier de ses succès suit, la page affiche le nouveau nom.
    public void ProfileRenamed(string from, string to)
    {
        _store.RenameDone(from, to);
        ProfileChanged();
    }

    public void ProfileChanged()
    {
        if (_profile == GuideStore.ActiveProfile(_cfg)) return;
        LoadProfile();
        Post(new JsonObject { ["t"] = "done", ["done"] = Arr(_done), ["profile"] = _profile });
        PostCaptured();
    }

    /// L'onglet vient d'être affiché.
    public void Activated()
    {
        ProfileChanged();
        Post(new JsonObject { ["t"] = "activated" });
    }
}
