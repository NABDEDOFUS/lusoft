using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DofusTurnFocus.Hub;

/// Base des onglets dont l'affichage est une page HTML intégrée à l'exe (Guides, Boss), rendue par WebView2.
/// La page ne fait rien seule : réseau, fichiers, presse-papiers et liens passent par des messages vérifiés ici.
public abstract class WebTabPanel : Panel
{
    protected readonly FileLog Log;

    /// Texte copié depuis un onglet (guide, boss…) : le hub le renvoie au PC distant même s'il l'avait déjà.
    public static event Action<string>? Copied;
    readonly string _page, _name;
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Bg, Visible = false };
    readonly Label _status = new() { Dock = DockStyle.Fill, ForeColor = Theme.SubText, BackColor = Theme.Bg, Font = Theme.BodyFont(10f), TextAlign = ContentAlignment.MiddleCenter, Padding = Theme.Pad(30) };
    readonly FlowLayoutPanel _tools = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Theme.Bg, Margin = Padding.Empty };
    readonly ThemeTip _tip = new();
    bool _started, _pageLoaded;

    /// Boutons à placer dans la barre du haut du hub quand l'onglet est ouvert.
    public Control Toolbar => _tools;

    /// Sites que les liens de la page peuvent ouvrir dans le navigateur.
    protected abstract string[] LinkHosts { get; }

    protected WebTabPanel(FileLog log, string page, string name, string loading)
    {
        Log = log;
        _page = page;
        _name = name;
        Dock = DockStyle.Fill;
        BackColor = Theme.Bg;
        _status.Text = loading;
        Controls.Add(_web);
        Controls.Add(_status);
    }

    protected WoodButton AddTool(Picto icon, string tip, string message, bool visible = true)
    {
        var b = new WoodButton { Icon = icon, Size = Theme.Sz(34, 32), TabStop = false, Visible = visible, Margin = Theme.Pad(0, 0, 6, 0) };
        _tip.SetToolTip(b, tip);
        b.Click += (_, _) => Post(new JsonObject { ["t"] = message });
        _tools.Controls.Add(b);
        return b;
    }

    /// À appeler quand l'onglet devient visible : prépare la page la première fois.
    public async Task EnsureStartedAsync()
    {
        if (_started) return;
        _started = true;
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Dir, "webview"));
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            _web.ZoomFactor = Theme.K; // onglets web à la même échelle que le reste de l'appli
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = true;
            // La page ne quitte jamais son contenu : toute autre navigation est bloquée.
            core.NavigationStarting += (_, e) => { if (_pageLoaded) e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationCompleted += (_, _) => PageReady();
            core.WebMessageReceived += (_, e) => _ = SafeHandle(e.WebMessageAsJson);
            // images : servies depuis le disque (gardées après le premier affichage), donc visibles hors ligne
            core.AddWebResourceRequestedFilter("https://*", CoreWebView2WebResourceContext.Image);
            core.WebResourceRequested += async (_, e) =>
            {
                var deferral = e.GetDeferral();
                try
                {
                    var img = await ImageCache.GetAsync(e.Request.Uri);
                    e.Response = img is { } i
                        ? core.Environment.CreateWebResourceResponse(new MemoryStream(i.data), 200, "OK", $"Content-Type: {i.type}\r\nCache-Control: max-age=86400\r\nAccess-Control-Allow-Origin: *")
                        : core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                }
                catch { }
                finally { deferral.Complete(); }
            };
            // thème posé dès le chargement (pas de flash), puis suivi en direct
            LoadPage(core);
            Theme.Changed += ApplyTheme;
            Disposed += (_, _) => Theme.Changed -= ApplyTheme;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            _started = false;
            _status.Text = "Le composant Microsoft Edge WebView2 est absent de ce PC.\nInstalle « WebView2 Runtime » depuis le site de Microsoft, puis rouvre cet onglet.";
        }
        catch (Exception ex)
        {
            _started = false;
            _status.Text = $"Impossible d'afficher l'onglet {_name} : {ex.Message}";
        }
    }

    /// Page écrite dans l'exe (ou lue ailleurs par PageHtml) : thème et icônes posés au chargement.
    void LoadPage(Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        core.NavigateToString(PageHtml(_page).Replace("<html lang=\"fr\">", $"<html lang=\"fr\" class=\"t-{Theme.P.Name}\">")
            .Replace("{{DOFUS_OCRE}}", GameIcon("dofus-ocre.png", "https://api.dofusdb.fr/img/items/23012.png"))
            .Replace("{{DOFUS_EMERAUDE}}", GameIcon("dofus-emeraude.png", "https://api.dofusdb.fr/img/items/23002.png")));
    }

    /// Source HTML de la page. Un onglet peut la lire ailleurs (fichier du dépôt, pour modifier en direct).
    protected virtual string PageHtml(string page) => ReadResource(page);

    /// Recharge la page (source relue) sans relancer le composant.
    protected void Reload()
    {
        if (_web.CoreWebView2 == null) return;
        _pageLoaded = false;
        LoadPage(_web.CoreWebView2);
    }

    void PageReady()
    {
        _pageLoaded = true;
        _web.Visible = true;
        _status.Visible = false;
        ApplyTheme();
    }

    void ApplyTheme()
    {
        if (!_pageLoaded || _web.CoreWebView2 == null) return;
        _web.ZoomFactor = Theme.K * Theme.PageZoom / 100;
        _ = _web.CoreWebView2.ExecuteScriptAsync($"window.setTheme&&setTheme('{Theme.P.Name}')");
        // relief : les variables d'ombre des pages sont remplacées ; taille des guides : variable --gz
        string shadow = Theme.Relief == 0 ? "0 0 0 transparent" : "0 0 0 1px rgba(128,128,128,.2),0 1px 3px rgba(0,0,0,.14)";
        string css = Theme.Relief == 2 ? "" : $":root,html{{--sh:{shadow}!important;--shs:{shadow}!important;--shin:0 0 0 transparent!important}}";
        css += $":root{{--gz:{(Theme.GuideZoom / 100f).ToString(System.Globalization.CultureInfo.InvariantCulture)}}}";
        if (!Theme.GuideFooter) css += ".rfoot{display:none!important}";
        _ = _web.CoreWebView2.ExecuteScriptAsync(
            "(()=>{let s=document.getElementById('lsLook');if(!s){s=document.createElement('style');s.id='lsLook';document.head.append(s)}" +
            $"s.textContent='{css}'}})()");
    }

    protected void Post(JsonObject msg) => PostRaw(msg.ToJsonString());

    /// Envoie un message déjà sérialisé (listes en cache : pas de reconstruction d'objets à chaque envoi).
    protected void PostRaw(string json)
    {
        if (InvokeRequired) { BeginInvoke(() => PostRaw(json)); return; } // WebView2 ne s'utilise que depuis son fil
        if (!_pageLoaded || _web.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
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
                case "ready": PageReady(); break; // la page envoie « ready » avant la fin officielle de sa navigation
                case "copy":
                {
                    string text = S(m, "text");
                    if (text.Length is 0 or > 300) return;
                    if (ClipWatcher.Set(text)) Copied?.Invoke(text);
                    else
                    {
                        Log.Write($"{_name} : presse-papiers occupé par une autre appli, copie impossible.");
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
            string key = ClassIcons.Key(breed[1]?.ToString() ?? "");
            string male = GameIcon(key + ".png", "");
            if (male.Length == 0) continue;
            string body = GameIcon("corps-" + key + ".png", ""); // personnage en pied, vide s'il manque
            o[breed[0]!.ToString()] = new JsonArray(male, GameIcon(key + "-f.png", male), body, GameIcon("corps-" + key + "-f.png", body));
        }
        return o.ToJsonString();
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
        try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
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
