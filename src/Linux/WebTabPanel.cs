using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Base des onglets dont l'affichage est une page HTML intégrée (Guides, Boss, Route, Metamob, Outils), rendue par WebKitGTK.
/// Même API que Hub/WebTabPanel.cs (Windows/WebView2) : les panneaux liés depuis le Hub Windows compilent sans changement.
/// La page ne fait rien seule : réseau, fichiers, presse-papiers et liens passent par des messages vérifiés ici.
public abstract class WebTabPanel : IDisposable
{
    protected readonly FileLog Log;

    /// Texte copié depuis un onglet (guide, boss…) : le hub le renvoie au PC distant même s'il l'avait déjà.
    public static event Action<string>? Copied;

    readonly string _page, _name;
    readonly WebKit.WebView _web = WebHost.NewWebView();
    bool _started, _pageLoaded;

    /// Widget à ranger dans la pile des onglets.
    public Gtk.Widget Widget => _web;
    /// Fond transparent (barre flottante, roue).
    public void SetTransparent() => _web.SetBackgroundColor(new Gdk.RGBA { Red = 0, Green = 0, Blue = 0, Alpha = 0 });
    public string Name => _name;
    public string Loading { get; }
    /// Boutons à afficher dans la barre du haut quand l'onglet est ouvert.
    public List<WoodButton> Tools { get; } = new();
    /// Vrai quand l'onglet est celui qui est affiché (posé par le shell).
    public bool Visible { get; set; }
    public HostForm? FindForm() => WebHost.Form;
    /// Page prête (ou en erreur) : le shell cache le message de chargement.
    public event Action<string?>? PageState;

    public void Dispose() { Dispose(true); GC.SuppressFinalize(this); }
    protected virtual void Dispose(bool disposing) { if (disposing) WebHost.ThemeChanged -= ApplyTheme; }

    /// Sites que les liens de la page peuvent ouvrir dans le navigateur.
    protected abstract string[] LinkHosts { get; }

    protected WebTabPanel(FileLog log, string page, string name, string loading)
    {
        Log = log;
        _page = page;
        _name = name;
        Loading = loading;
    }

    protected WoodButton AddTool(Picto icon, string tip, string message, bool visible = true)
    {
        var b = new WoodButton { Icon = icon, Tip = tip, Message = message, Visible = visible };
        b.Click += () => Post(new JsonObject { ["t"] = message });
        Tools.Add(b);
        return b;
    }

    /// À appeler quand l'onglet devient visible : prépare la page la première fois.
    public Task EnsureStartedAsync()
    {
        if (_started) return Task.CompletedTask;
        _started = true;
        try
        {
            WebHost.Setup(_web, json => { _ = SafeHandle(json); });
            if (_page == "guides.html")
            {
                // boutons latéraux (8 = arrière, 9 = avant) : WebKitGTK ne les passe pas à la page
                var side = Gtk.GestureClick.New();
                side.SetButton(0);
                side.SetPropagationPhase(Gtk.PropagationPhase.Capture);
                side.OnPressed += (_, _) =>
                {
                    uint b = side.GetCurrentButton();
                    if (b is not (8 or 9)) return;
                    side.SetState(Gtk.EventSequenceState.Claimed);
                    WebHost.Eval(_web, "if(state.guide&&!document.getElementById('reader').classList.contains('hidden'))goStep(state.step" + (b == 8 ? "-1" : "+1") + ")");
                };
                _web.AddController(side);
            }
            string html = PageHtml(_page).Replace("<html lang=\"fr\">", $"<html lang=\"fr\" class=\"t-{WebHost.ThemeName}\">").Replace("</head>", WebHost.SystemStyle + "</head>")

                .Replace("img-src ", "img-src app: ") // les images https passent par app://img (cache disque) : la politique de la page doit l'accepter
                .Replace("{{THEME_CSS}}", WebHost.ThemeCss)
                .Replace("{{DOFUS_OCRE}}", GameIcon("dofus-ocre.png", "https://api.dofusdb.fr/img/items/23012.png"))
                .Replace("{{DOFUS_EMERAUDE}}", GameIcon("dofus-emeraude.png", "https://api.dofusdb.fr/img/items/23002.png"));
            if (_page.Contains("guides"))
            {
                _ = RefreshGuideIcons();
                string tabsFile = Path.Combine(AppPaths.Dir, "guide-tabs.json");
                string saved = "[]";
                try { if (File.Exists(tabsFile) && JsonNode.Parse(File.ReadAllText(tabsFile)) is JsonArray) saved = File.ReadAllText(tabsFile); } catch { }
                // dernier </body> : le premier est dans une chaîne JS
                html = html.Insert(html.LastIndexOf("</body>"), "<script>" + ReadResource("web.guides-tabs.js").Replace("{{GUIDE_ICONS}}", GuideIcons()).Replace("{{GUIDE_TABS}}", saved).Replace("{{GUIDE_NOTES}}", GuideNotes()).Replace("{{GUIDE_ACTIVE}}", (int.TryParse(WebHost.PrefString("guideActive"), out var ga) ? ga : 0).ToString()) + "</script>");
            }
            _web.OnLoadChanged += (_, e) => { if (e.LoadEvent == WebKit.LoadEvent.Finished) PageReady(); };
            WebHost.ThemeChanged += ApplyTheme;
            _web.LoadHtml(html, "app://page/");
        }
        catch (Exception ex)
        {
            _started = false;
            PageState?.Invoke($"Impossible d'afficher l'onglet {_name} : {ex.Message}");
        }
        return Task.CompletedTask;
    }

    /// HTML d'origine de la page (un onglet peut le compléter).
    protected virtual string PageHtml(string page) => ReadResource(page);

    /// Relecture de la page pendant son développement : ScrapPanel ne la demande que dans le dépôt du Hub Windows.
    protected void Reload() { }

    /// Diagnostic : lance du JS dans la page (simule un clic).
    public void Eval(string js) => WebHost.Eval(_web, js);

    /// Diagnostic (LUSOFT_SNAPSHOT=onglet:-) : texte affiché, erreurs et images de la page, sans capturer l'écran.
    public async Task<string> InspectAsync()
    {
        string st = $"started={_started} loaded={_pageLoaded} uri={_web.GetUri()} loading={_web.IsLoading} progress={_web.EstimatedLoadProgress} mapped={_web.GetMapped()}";
        if (Environment.GetEnvironmentVariable("LUSOFT_PRE") is { } pre) { await _web.EvaluateJavascriptAsync(pre); await Task.Delay(500); }
        var js = _web.EvaluateJavascriptAsync("JSON.stringify({gt:(document.getElementById('gtabs')||{}).innerText,gtn:document.querySelectorAll('#gtabs .gt').length,onhome:(document.querySelector('#gtabs .hm')||{}).className,ready:document.readyState,len:document.body?document.body.innerText.length:-1,text:(document.body?document.body.innerText:'').slice(0,700),imgs:[...document.images].slice(0,6).map(i=>i.src.slice(0,80)+' w='+i.naturalWidth)})");
        if (await Task.WhenAny(js, Task.Delay(5000)) != js) return st + " | JS sans réponse après 5 s";
        return st + " | " + ((await js)?.ToString() ?? "(rien)");
    }

    void PageReady()
    {
        if (_pageLoaded) return;
        _pageLoaded = true;
        PageState?.Invoke(null);
        ApplyTheme();
    }

    /// Taille du texte, agrandie sur grand écran : au-delà de 1000 px de large, tout grossit (≈ ×1,2 à 1400 px, ×1,45 à 1900 px, ×2 au plus).
    double Zoom() => WebHost.FontScale * Math.Clamp(1 + (_web.GetWidth() - 1000) / 2000.0, 1, 2);

    void ApplyTheme()
    {
        if (!_pageLoaded) return;
        WebHost.Eval(_web, WebHost.ThemeJs);
        // taille de police : zoom de la WebView (pages de contenu seulement : la barre latérale, la barre flottante et la roue ont des tailles fixes)
        if (_page is not ("nav.html" or "bar.html" or "radial.html")) WebHost.Run(() => _web.SetZoomLevel(Zoom()));
    }

    protected void Post(JsonObject msg) => PostRaw(msg.ToJsonString());

    /// Envoie un message déjà sérialisé (listes en cache : pas de reconstruction d'objets à chaque envoi).
    protected void PostRaw(string json)
    {
        if (!_pageLoaded) return;
        // le JSON est un littéral JS valide : il arrive tel quel dans l'événement « message »
        WebHost.Eval(_web, "window.__lusoftRecv&&__lusoftRecv(" + json + ")");
    }

    async Task SafeHandle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            if (m.ValueKind != JsonValueKind.Object) return;
            string t = S(m, "t");
            switch (t)
            {
                case "vw": // fenêtre redimensionnée : la taille automatique suit la largeur
                    if (_page is "nav.html" or "bar.html" or "radial.html") break;
                    WebHost.Run(() => { double z = Zoom(); if (Math.Abs(z - _web.GetZoomLevel()) > 0.03) _web.SetZoomLevel(z); });
                    break;
                case "gtabs": // onglets de guides ouverts (guides-tabs.js) : repris au prochain lancement
                    if (JsonNode.Parse(S(m, "json")) is JsonArray ga) WebHost.WriteFile(Path.Combine(AppPaths.Dir, "guide-tabs.json"), ga.ToJsonString());
                    break;
                case "gactive": // guide ouvert au moment de quitter (0 = liste)
                    WebHost.SetPref("guideActive", m.TryGetProperty("id", out var gid) && gid.ValueKind == JsonValueKind.Number ? gid.GetInt32() : 0);
                    break;
                case "gnotes": // notes d'étape (guides-tabs.js)
                    if (JsonNode.Parse(S(m, "json")) is JsonObject gno) WebHost.WriteFile(Path.Combine(AppPaths.Dir, "step-notes.json"), gno.ToJsonString());
                    break;
                case "ready": PageReady(); break; // la page envoie « ready » avant la fin officielle de sa navigation
                case "copy":
                {
                    string text = S(m, "text");
                    if (text.Length is 0 or > 300) return;
                    if (ClipWatcher.Set(text)) Copied?.Invoke(text);
                    else
                    {
                        Log.Write($"{_name} : wl-copy introuvable, copie impossible.");
                        PostRaw("{\"t\":\"copyFailed\"}");
                    }
                    return;
                }
                case "url": OpenExternal(S(m, "url")); return;
            }
            await OnMessage(t, m);
        }
        catch (Exception ex) { Log.Write($"{_name} : {ex.Message}"); }
    }

    /// Message de la page (« ready » compris, après préparation) à traiter par l'onglet.
    protected abstract Task OnMessage(string type, JsonElement m);

    // ---------- Outils ----------

    /// Icône du jeu (dossier skins, hors Git) intégrée à la page ; sans elle, l'adresse publique de secours.
    static string GameIcon(string file, string fallback)
    {
        // dossier de l'utilisateur d'abord (~/.local/share/lusoft/skins : les images Ankama restent hors du dépôt)
        string user = System.IO.Path.Combine(AppPaths.Dir, "skins", file);
        if (File.Exists(user)) return "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(user));
        var asm = Assembly.GetExecutingAssembly();
        string? name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(".skins." + file, StringComparison.OrdinalIgnoreCase));
        using var s = name == null ? null : asm.GetManifestResourceStream(name);
        if (s == null) return fallback;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// Têtes des classes (skins\<classe>[-f].png) pour l'onglet Stuff : {"id": [homme, femme]}, d'après les classes reçues.
    protected static string ClassHeadsJson(string stuffJson)
    {
        var o = new JsonObject();
        foreach (var breed in (JsonNode.Parse(stuffJson)?["breeds"] as JsonArray ?? new()).OfType<JsonArray>())
        {
            if (breed.Count < 2) continue;
            string key = ClassKey(breed[1]?.ToString() ?? "");
            string male = GameIcon(key + ".png", "");
            if (male.Length == 0) continue;
            string body = GameIcon("corps-" + key + ".png", "");
            o[breed[0]!.ToString()] = new JsonArray(male, GameIcon(key + "-f.png", male), body, GameIcon("corps-" + key + "-f.png", body));
        }
        return o.ToJsonString();
    }

    /// "Crâ" -> "cra", "Éniripsa" -> "eniripsa" (même règle que ClassIcons.Key du Hub Windows).
    public static string ClassKey(string className)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in className.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD))
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark && char.IsLetter(ch))
                sb.Append(ch);
        return sb.Length > 0 ? sb.ToString() : "inconnu";
    }

    /// Notes d'étape de LuSoft ({profil:{guide:{étape:{content,reminder}}}}), complétées une fois par celles de Ganymède (lecture seule, jamais écrasées).
    static string GuideNotes()
    {
        string file = Path.Combine(AppPaths.Dir, "step-notes.json");
        JsonObject o;
        try { o = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new() : new(); } catch { o = new(); }
        string before = o.ToJsonString();
        try
        {
            string gdir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config/com.ganymede.ganymede-app");
            if (File.Exists(Path.Combine(gdir, "step_notes.json")) && File.Exists(Path.Combine(gdir, "conf.json")))
            {
                var names = new Dictionary<string, string>();
                foreach (var p in (JsonNode.Parse(File.ReadAllText(Path.Combine(gdir, "conf.json")))?["profiles"] as JsonArray ?? new()).OfType<JsonObject>())
                    if (p["id"]?.ToString() is { } pid && GuideStore.CleanName(p["name"]?.ToString() ?? "") is { Length: > 0 } pn) names[pid] = pn;
                foreach (var (pid, prof) in (JsonNode.Parse(File.ReadAllText(Path.Combine(gdir, "step_notes.json")))?["profiles"] as JsonObject) ?? new())
                    if (names.TryGetValue(pid, out var pname))
                        foreach (var (gid, g) in (prof?["guides"] as JsonObject) ?? new())
                            foreach (var (idx, n) in (g?["steps"] as JsonObject) ?? new())
                                if (int.TryParse(idx, out int i) && n?["content"]?.ToString() is { Length: > 0 } c)
                                {
                                    var pg = (o[pname] ??= new JsonObject()) as JsonObject;
                                    var gg = (pg![gid] ??= new JsonObject()) as JsonObject;
                                    string step = (i + 1).ToString(); // Ganymède compte les étapes depuis 0
                                    if (!gg!.ContainsKey(step)) gg[step] = new JsonObject { ["content"] = c, ["reminder"] = n["is_reminder"]?.GetValue<bool>() ?? false };
                                }
            }
        }
        catch { }
        string after = o.ToJsonString();
        if (after != before) try { WebHost.WriteFile(file, after); } catch { }
        return after;
    }

    /// Profil renommé : ses notes d'étape suivent.
    public static void RenameNotes(string from, string to)
    {
        try
        {
            string file = Path.Combine(AppPaths.Dir, "step-notes.json");
            if (from == to || !File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject o || !o.Remove(from, out var notes)) return;
            o[to] = notes;
            WebHost.WriteFile(file, o.ToJsonString());
        }
        catch { }
    }

    static readonly HttpClient IconHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// L'API v2 de Ganymède (la liste complète) fournit node_image, pas l'ancienne API du Hub : on complète la table et la page ouverte.
    async Task RefreshGuideIcons()
    {
        try
        {
            var arr = JsonNode.Parse(await IconHttp.GetStringAsync("https://ganymede-app.com/api/v2/guides")) as JsonArray ?? new();
            var add = new JsonObject();
            foreach (var g in arr.OfType<JsonObject>())
                if (g["id"] is { } id && g["node_image"]?.GetValue<string>() is { Length: > 0 } img && img.StartsWith("https://")) add[id.ToString()] = img;
            string cache = Path.Combine(AppPaths.Dir, "guide-icons.json");
            var all = File.Exists(cache) ? JsonNode.Parse(File.ReadAllText(cache)) as JsonObject ?? new() : new();
            foreach (var kv in add) all[kv.Key] = kv.Value!.DeepClone();
            WebHost.WriteFile(cache, all.ToJsonString());
            WebHost.Eval(_web, "window.__gIcons&&Object.assign(window.__gIcons," + add.ToJsonString() + ")");
        }
        catch { } // hors ligne : on garde la table déjà connue
    }

    /// id -> image d'arbre des guides, lue dans les guides de Ganymède déjà installés (l'API de LuSoft ne la fournit pas). Lecture seule.
    static string GuideIcons()
    {
        // gardées dans guide-icons.json : elles survivent à une désinstallation de Ganymède
        string cache = Path.Combine(AppPaths.Dir, "guide-icons.json");
        JsonObject o;
        try { o = File.Exists(cache) ? JsonNode.Parse(File.ReadAllText(cache)) as JsonObject ?? new() : new(); } catch { o = new(); }
        string before = o.ToJsonString();
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config/com.ganymede.ganymede-app/guides");
            if (Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
                    if (int.TryParse(Path.GetFileNameWithoutExtension(f), out int id)
                        && System.Text.RegularExpressions.Regex.Match(File.ReadAllText(f), "\"node_image\"\\s*:\\s*\"(https://[^\"]+)\"") is { Success: true } m)
                        o[id.ToString()] = m.Groups[1].Value;
        }
        catch { }
        string after = o.ToJsonString();
        if (after != before) try { WebHost.WriteFile(cache, after); } catch { }
        return after;
    }

    protected static string ReadResource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    protected void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return;
        string host = u.Host.ToLowerInvariant();
        if (!LinkHosts.Any(h => host == h || host.EndsWith("." + h))) return;
        WebHost.OpenUrl(u.AbsoluteUri);
    }

    protected static JsonObject Error(string text, string? section = null) => new() { ["t"] = "error", ["text"] = text, ["section"] = section };

    protected static string Reason(Exception ex) => ex switch
    {
        TaskCanceledException => "le site ne répond pas",
        HttpRequestException h when h.StatusCode is { } c => $"erreur {(int)c}",
        HttpRequestException => "pas de connexion",
        _ => ex.Message,
    };

    protected static JsonArray Arr<T>(IEnumerable<T> items)
    {
        var a = new JsonArray();
        foreach (var i in items) a.Add(JsonValue.Create(i));
        return a;
    }

    protected static string S(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    protected static int I(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : 0;
    protected static bool B(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
