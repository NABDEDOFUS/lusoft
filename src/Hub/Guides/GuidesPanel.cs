using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Onglet Guides : lecteur de guides propre à LuSoft (liste, téléchargement, lecture étape par étape,
/// cases à cocher, progression). Page : guides.html (voir WebTabPanel).
public sealed class GuidesPanel : WebTabPanel
{
    /// Sites qu'un lien de guide peut ouvrir dans le navigateur.
    static readonly string[] Hosts =
    {
        "dofuspourlesnoobs.com", "huzounet.fr", "dofusbook.net", "ganymede-dofus.com", "ganymede-app.com", "dofus-portals.fr",
        "youtube.com", "youtu.be", "twitter.com", "x.com", "dofus.com", "ankama.com", "twitch.tv", "metamob.fr", "dofusdb.fr",
        "dofuskin.com", "barbofus.com", "dofensive.com", "gyazo.com", "imgur.com", "dofus-map.com", "dofusplanner.com",
    };
    protected override string[] LinkHosts => Hosts;

    readonly HubConfig _cfg;
    readonly GuideStore _store = new();
    readonly MetamobStore _meta = new(); // captures cochées (partagées avec Boss et Metamob)
    GuideStore.Profile _profile = new();
    readonly GuideStore.Prefs _prefs;
    readonly WoodButton _back;
    bool _ready;
    string? _pending; // raccourci reçu avant que la page soit prête

    public GuidesPanel(HubConfig cfg, FileLog log) : base(log, "guides.html", "Guides", "Chargement des guides…")
    {
        _cfg = cfg;
        _prefs = _store.LoadPrefs();
        _back = AddTool(Picto.Back, "Retour à mes guides", "back", visible: false);
        MetamobStore.CaptureChanged += OnCaptureChanged;
        _ = Task.Run(PrefetchAsync);
    }

    /// Capture cochée depuis un autre onglet : les cases des guides ouverts suivent.
    void OnCaptureChanged(string profile)
    {
        if (profile == CurrentProfile()) Post(new JsonObject { ["t"] = "captured", ["ids"] = Arr(_meta.CapturedIds(profile)) });
    }

    /// À chaque ouverture du hub : les guides officiels GP absents du PC sont téléchargés en arrière-plan
    /// (hors de « Mes guides » : ils y entrent quand on les ouvre depuis la section Officiel GP).
    async Task PrefetchAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15)); // laisse le hub démarrer d'abord
            int n = await _store.PrefetchOfficialAsync();
            if (n > 0) Log.Write($"Guides officiels GP préchargés : {n}.");
        }
        catch (Exception ex) { Log.Write("Préchargement des guides GP interrompu : " + Reason(ex)); }
    }

    /// L'onglet Guides vient d'être affiché : la liste ouverte est rechargée.
    public void Activated()
    {
        if (_ready) Post(new JsonObject { ["t"] = "activated" });
    }

    int _pendingOpen; // guide demandé (onglet Route) avant que la page soit prête

    /// Ouvre un guide (téléchargé si besoin) à l'étape où le profil en est, depuis un autre onglet.
    public void OpenFromElsewhere(int id)
    {
        if (id <= 0) return;
        if (_ready) { _ = OpenGuide(id, 0); return; }
        _pendingOpen = id;
        _ = EnsureStartedAsync();
    }

    /// Raccourci clavier global : « next », « prev » ou « travel ». Si l'onglet n'a jamais été ouvert,
    /// la page est préparée et le dernier guide lu est rouvert avant d'appliquer la commande.
    public void Command(string cmd)
    {
        if (cmd is not ("next" or "prev" or "travel")) return;
        if (_ready) { Post(new JsonObject { ["t"] = "cmd", ["cmd"] = cmd }); return; }
        _pending = cmd;
        _ = EnsureStartedAsync();
    }

    static readonly System.Net.Http.HttpClient QuestHttp = CreateQuestHttp();

    static System.Net.Http.HttpClient CreateQuestHttp()
    {
        var h = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) LuSoft"); // le site refuse (406) les requêtes sans navigateur
        return h;
    }
    readonly Dictionary<string, string> _questUrls = new();

    /// Page de la quête sur Dofus pour les Noobs : adresse déduite du nom (« Ambition ambigüe » → ambition-ambigue.html),
    /// vérifiée une fois ; si elle n'existe pas, la recherche du site sur ce nom.
    /// Nom comparable : sans accents, apostrophes (droites ou typographiques), espaces ni casse.
    static string Flat(string t) => new string(t.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
        .Where(c => char.IsLetterOrDigit(c) && System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());

    async Task<string> QuestUrlAsync(string name)
    {
        name = System.Net.WebUtility.HtmlDecode(name); // les données des guides portent « l&#039;eau » : sans ça ni l'adresse déduite ni la recherche ne trouvent la quête
        if (_questUrls.TryGetValue(name, out var known)) return known;
        string search = "https://www.dofuspourlesnoobs.com/apps/search?q=" + Uri.EscapeDataString(name);
        var sb = new System.Text.StringBuilder();
        foreach (char c in name.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD))
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(c);
        string slug = System.Text.RegularExpressions.Regex.Replace(sb.ToString().Replace("œ", "oe").Replace("æ", "ae"), "[^a-z0-9]+", "-").Trim('-');
        string url = search;
        if (slug.Length > 0)
        {
            string page = $"https://www.dofuspourlesnoobs.com/{slug}.html";
            try
            {
                using var resp = await QuestHttp.GetAsync(page, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                if (resp.IsSuccessStatusCode) url = page;
            }
            catch { }
        }
        if (url == search)
        {
            // le site fabrique des adresses que le nom ne permet pas de deviner (« l'électricité » → leacutelectriciteacute) :
            // on prend la page dont le titre est exactement ce nom dans les résultats de sa recherche
            try
            {
                string html = await QuestHttp.GetStringAsync(search);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, @"<li>\s*<a href=""(/[^""]+\.html)"">\s*<h3>\s*([^<]+?)\s*</h3>"))
                    if (Flat(System.Net.WebUtility.HtmlDecode(m.Groups[2].Value)) == Flat(name)) { url = "https://www.dofuspourlesnoobs.com" + m.Groups[1].Value; break; }
            }
            catch { }
        }
        if (url == search) Log.Write("Quête sans page sur le site, recherche ouverte : « " + name + " »");
        return _questUrls[name] = url;
    }

    string? _profileName; // résolu une fois (avant : lecture du dossier des profils à chaque étape)

    string CurrentProfile()
    {
        if (_profileName != null) return _profileName;
        var all = _store.Profiles();
        if (!all.Contains(_cfg.GuideProfile)) { _cfg.GuideProfile = all[0]; _cfg.Save(); }
        return _profileName = _cfg.GuideProfile;
    }

    // Progression : écrite sur le disque 0,7 s après le dernier changement (avant : tout le profil réécrit
    // à chaque étape et à chaque case cochée), et tout de suite au changement de profil ou à la fermeture.
    System.Windows.Forms.Timer? _saveTimer;
    bool _dirty;

    void SaveProfile()
    {
        _dirty = true;
        if (_saveTimer == null)
        {
            _saveTimer = new System.Windows.Forms.Timer { Interval = 700 };
            _saveTimer.Tick += (_, _) => FlushProfile();
        }
        _saveTimer.Stop(); _saveTimer.Start();
    }

    public void FlushProfile()
    {
        _saveTimer?.Stop();
        if (!_dirty) return;
        _dirty = false;
        _store.SaveProfile(CurrentProfile(), _profile);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { FlushProfile(); _saveTimer?.Dispose(); }
        base.Dispose(disposing);
    }

    /// Icônes des guides (pastilles des guides ouverts) : celles déjà connues tout de suite, puis celles de l'API de Ganymède.
    async Task SendIcons()
    {
        Post(new JsonObject { ["t"] = "icons", ["map"] = GuideIcons.Cached() });
        var fresh = await GuideIcons.FetchAsync();
        if (fresh != null) Post(new JsonObject { ["t"] = "icons", ["map"] = fresh });
    }

    void PostMine() => Post(new JsonObject { ["t"] = "mine", ["guides"] = _store.Mine(_profile) });

    /// Profil actif affiché dans le bandeau de la page (il se gère dans l'onglet Comptes).
    void PostProfiles() => Post(new JsonObject { ["t"] = "profiles", ["current"] = CurrentProfile() });

    /// Nombre de guides commencés dans un profil (menu des profils de l'onglet Comptes).
    public int GuideCount(string name)
    {
        var p = name == CurrentProfile() ? _profile : _store.LoadProfile(name);
        return p.Progress.Keys.Count(p.Has);
    }

    void SelectProfile(string name)
    {
        FlushProfile(); // la progression en attente appartient à l'ancien profil
        _cfg.GuideProfile = name; _cfg.Save();
        _profileName = name;
        _profile = _store.LoadProfile(name);
        Log.Write($"Profil actif : {name}.");
    }

    // ---------- Profils pilotés depuis l'onglet Comptes ----------

    /// Clic sur le profil dans le bandeau de la page : ouvrir l'onglet Comptes.
    public event Action? OpenAccounts;
    public event Action<string>? ProfileChosen; // choix d'un profil depuis le clic droit du bandeau

    public string ActiveProfile => CurrentProfile();
    public List<string> ProfileNames() => _store.Profiles();

    public void UseProfile(string name)
    {
        if (!_store.Profiles().Contains(name) || name == CurrentProfile()) return;
        SelectProfile(name);
        if (_ready) { PostProfiles(); PostMine(); }
    }

    /// Crée et active un profil ; renvoie un message d'erreur, ou null si c'est fait.
    public string? AddProfile(string raw)
    {
        string name = GuideStore.CleanName(raw);
        if (name.Length == 0) return "Donne un nom au profil.";
        if (!_store.AddProfile(name)) return $"Le profil « {name} » existe déjà.";
        SelectProfile(name);
        if (_ready) { PostProfiles(); PostMine(); }
        return null;
    }

    /// Renomme un profil ; renvoie un message d'erreur, ou null si c'est fait. Le profil actif reste actif sous son nouveau nom.
    public string? RenameProfile(string from, string raw)
    {
        if (!_store.Profiles().Contains(from)) return "Profil introuvable.";
        bool current = from == CurrentProfile();
        if (current) FlushProfile(); // progression en attente écrite avant de déplacer le fichier
        string to = GuideStore.CleanName(raw);
        if (_store.RenameProfile(from, to) is { } err) return err;
        if (current) { _cfg.GuideProfile = to; _cfg.Save(); _profileName = to; }
        Log.Write($"Profil renommé : {from} → {to}.");
        if (_ready) PostProfiles();
        return null;
    }

    /// Supprime un profil (jamais le dernier) ; le premier restant devient actif si c'était l'actif.
    public bool DeleteProfile(string name)
    {
        var all = _store.Profiles();
        if (!all.Contains(name) || all.Count <= 1) return false;
        if (name == CurrentProfile()) { _dirty = false; _saveTimer?.Stop(); } // ne pas recréer le profil supprimé
        _store.DeleteProfile(name);
        if (name == CurrentProfile()) SelectProfile(_store.Profiles()[0]);
        if (_ready) { PostProfiles(); PostMine(); }
        return true;
    }

    protected override async Task OnMessage(string t, JsonElement m)
    {
        switch (t)
        {
            case "ready":
            {
                string p = CurrentProfile();
                _profile = _store.LoadProfile(p);
                var mine = _store.Mine(_profile);
                int resume = _pending != null && mine.Count > 0 ? GuideStore.Int(mine[0]?["id"]) : 0;
                Post(new JsonObject
                {
                    ["t"] = "init",
                    ["mine"] = mine,
                    ["prefs"] = new JsonObject { ["travel"] = _prefs.Travel },
                    ["profile"] = p,
                    ["captures"] = MetamobStore.CaptureList(),
                    ["captured"] = Arr(_meta.CapturedIds(p)),
                });
                _ready = true;
                _ = SendIcons();
                if (_pendingOpen > 0) { int id = _pendingOpen; _pendingOpen = 0; await OpenGuide(id, 0); }
                else if (resume > 0) await OpenGuide(resume, 0);
                if (_pending != null) { Post(new JsonObject { ["t"] = "cmd", ["cmd"] = _pending }); _pending = null; }
                break;
            }
            case "view":
                _back.Visible = B(m, "reading");
                break;
            case "mine":
                PostMine();
                break;
            case "accounts":
                OpenAccounts?.Invoke();
                break;
            case "profMenuGet":
                Post(new JsonObject { ["t"] = "profMenu", ["list"] = new JsonArray(_store.Profiles().Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()), ["profile"] = CurrentProfile() });
                break;
            case "useProfile":
                ProfileChosen?.Invoke(S(m, "name"));
                break;
            case "list":
            {
                string section = S(m, "section");
                if (!GuideStore.Sections.Contains(section)) return;
                try { Post(new JsonObject { ["t"] = "list", ["section"] = section, ["guides"] = await _store.ListAsync(section) }); }
                catch (Exception ex) { Post(Error("Impossible de charger la liste : " + Reason(ex), section)); }
                break;
            }
            case "open":
                await OpenGuide(I(m, "id"), I(m, "step"));
                break;
            case "quest":
            {
                string name = S(m, "name").Trim();
                if (name.Length is > 0 and <= 120) OpenExternal(await QuestUrlAsync(name));
                break;
            }
            case "update":
            {
                int id = I(m, "id");
                if (id <= 0) return;
                try
                {
                    var g = await _store.DownloadAsync(id);
                    Post(new JsonObject { ["t"] = "refresh", ["guide"] = g, ["note"] = "Guide mis à jour" });
                }
                catch (Exception ex) { Post(Error("Mise à jour impossible : " + Reason(ex))); }
                PostMine();
                break;
            }
            case "delete":
            {
                int id = I(m, "id");
                if (id <= 0) return;
                // retiré de la liste de ce profil seulement ; le fichier part si plus aucun profil ne l'utilise
                _profile.Hidden.Add(id);
                FlushProfile();
                if (!_store.UsedByOther(CurrentProfile(), id)) _store.Delete(id);
                PostMine();
                break;
            }
            case "step":
            {
                int id = I(m, "id"), step = I(m, "step");
                if (id <= 0 || step <= 0) return;
                _profile.Progress[id] = step;
                _profile.Seen[id] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _profile.Hidden.Remove(id); // rouvert : revient dans la liste du profil
                SaveProfile();
                break;
            }
            case "check":
            {
                int id = I(m, "id"), step = I(m, "step"), idx = I(m, "idx");
                if (id <= 0 || step <= 0 || idx <= 0 || idx > 500) return;
                string key = id + ":" + step;
                var list = _profile.Checks.TryGetValue(key, out var l) ? l : (_profile.Checks[key] = new List<int>());
                list.Remove(idx);
                if (B(m, "on")) list.Add(idx);
                if (list.Count == 0) _profile.Checks.Remove(key);
                SaveProfile();
                break;
            }
            case "capture":
            {
                string id = S(m, "id");
                if (id.Length is 0 or > 80) return;
                _meta.SetCaptured(CurrentProfile(), id, B(m, "on"));
                break;
            }
            case "prefs":
                if (m.TryGetProperty("prefs", out var pr) && pr.ValueKind == JsonValueKind.Object)
                {
                    if (pr.TryGetProperty("travel", out var tr)) _prefs.Travel = tr.ValueKind != JsonValueKind.False;
                    _store.SavePrefs(_prefs);
                }
                break;
        }
    }

    async Task OpenGuide(int id, int step)
    {
        if (id <= 0) return;
        var g = _store.Load(id);
        bool fresh = false;
        if (g == null && _store.TakeFromStock(id)) g = _store.Load(id); // guide officiel préchargé : ouvert tout de suite
        if (g == null)
        {
            try { g = await _store.DownloadAsync(id); fresh = true; }
            catch (Exception ex) { Post(Error("Téléchargement impossible : " + Reason(ex))); PostMine(); return; }
        }
        int count = (g["steps"] as JsonArray)?.Count ?? 0;
        if (count == 0) { Post(Error("Ce guide ne contient aucune étape.")); return; }
        if (step <= 0) step = _profile.Progress.TryGetValue(id, out int s) ? s : 1;
        step = Math.Clamp(step, 1, count);

        var checks = new JsonObject();
        foreach (var (key, list) in _profile.Checks.Where(kv => kv.Key.StartsWith(id + ":")))
            checks[key] = Arr(list);
        Post(new JsonObject { ["t"] = "guide", ["guide"] = g, ["step"] = step, ["checks"] = checks, ["note"] = fresh ? "Guide téléchargé" : null });
        PostMine();
        Log.Write($"Guide ouvert : {GuideStore.Str(g["name"])} (étape {step}/{count}).");

        // Guide déjà sur le PC : vérifie en arrière-plan s'il a été modifié par son auteur.
        if (!fresh)
        {
            string before = GuideStore.Str(g["updated_at"]);
            try
            {
                var latest = await _store.DownloadAsync(id);
                if (GuideStore.Str(latest["updated_at"]) != before)
                    Post(new JsonObject { ["t"] = "refresh", ["guide"] = latest, ["note"] = "Ce guide a été mis à jour par son auteur" });
            }
            catch { } // hors ligne : on garde la copie locale
        }
    }
}
