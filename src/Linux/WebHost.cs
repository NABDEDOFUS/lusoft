using System.Diagnostics;
using System.Reflection;

namespace DofusTurnFocus.Hub;

/// Ce qui est commun à toutes les WebView du hub : schéma app://, pont JS <-> C#, images en cache, thème, liens.
public static class WebHost
{
    public static HostForm Form { get; } = new();
    public static string ThemeName { get; private set; } = "calm";

    /// Variables CSS des trois thèmes, reprises de la page Guides du Hub Windows : un changement de palette amont suit tout seul.
    public static string ThemeCss => _themeCss ??= System.Text.RegularExpressions.Regex.Match(
        new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("guides.html")!).ReadToEnd(),
        @":root,html\.t-calm\{.*?\n\}\nhtml\.t-gold\{.*?\n\}\nhtml\.t-galaxy\{.*?\n\}\nhtml\.t-monochrome\{.*?\n\}", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
    static string? _themeCss;
    public static event Action? ThemeChanged;
    static string _sysCss = "";

    // Relief : préférence propre à la version Linux (linux-prefs.json), valable pour tous les thèmes. full | breeze | none
    static readonly string PrefsFile = Path.Combine(AppPaths.Dir, "linux-prefs.json");
    public static string Relief { get; private set; } = LoadRelief();
    static string LoadRelief()
    {
        try
        {
            var o = File.Exists(PrefsFile) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(PrefsFile)) : null;
            if (o?["reliefMode"]?.GetValue<string>() is { } m && (m == "full" || m == "breeze" || m == "none")) return m;
            if (o?["relief"]?.GetValue<bool>() == false) return "none"; // ancien réglage on/off
        }
        catch { }
        return "full";
    }
    // Tailles en px (14 px = taille d'origine de l'interface du pote)
    public static double FontPx { get; private set; } = PrefPx("fontPx");
    public static double GuidePx { get; private set; } = PrefPx("guidePx");
    public static double FontScale => FontPx / 14; // la WebView est zoomée du rapport px choisi / 14
    static double PrefPx(string key) => PrefNum(key, 14) is >= 9 and <= 32 and var v ? v : 14;
    public static double PrefNum(string key, double def)
    {
        try { return File.Exists(PrefsFile) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(PrefsFile))?[key]?.GetValue<double>() is { } v ? v : def; } catch { return def; }
    }
    public static bool GuideFooter { get; private set; } = PrefBool("guideFooter") ?? true; // boutons Précédente / Suivante en bas du guide
    public static void SetGuideFooter(bool on) { GuideFooter = on; SetPref("guideFooter", on); SetTheme(ThemeName, force: true); }
    public static void SetSizes(double? font, double? guide)
    {
        if (font is { } f && f is >= 9 and <= 32) { FontPx = f; SetPref("fontPx", f); }
        if (guide is { } g && g is >= 9 and <= 32) { GuidePx = g; SetPref("guidePx", g); }
        SetTheme(ThemeName, force: true); // chaque page relit le thème et les tailles
    }
    public static string? PrefString(string key)
    {
        try { return File.Exists(PrefsFile) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(PrefsFile))?[key]?.ToString() : null; } catch { return null; }
    }
    public static bool? PrefBool(string key)
    {
        try { return File.Exists(PrefsFile) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(PrefsFile))?[key]?.GetValue<bool>() : null; } catch { return null; }
    }
    public static void SetPref(string key, System.Text.Json.Nodes.JsonNode? value)
    {
        try
        {
            System.Text.Json.Nodes.JsonObject o;
            try { o = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(PrefsFile)) as System.Text.Json.Nodes.JsonObject ?? new(); }
            catch { o = new(); } // absent ou abîmé : on repart de zéro, sinon plus aucun réglage ne s'enregistrerait
            o[key] = value;
            WriteFile(PrefsFile, o.ToJsonString());
        }
        catch { }
    }
    /// Écrit à côté puis renomme : un arrêt en pleine écriture laisse l'ancien fichier intact.
    public static void WriteFile(string file, string text)
    {
        File.WriteAllText(file + ".tmp", text);
        File.Move(file + ".tmp", file, overwrite: true);
    }
    public static void SetRelief(string mode)
    {
        if (mode is not ("full" or "breeze" or "none")) return;
        Relief = mode;
        SetPref("reliefMode", mode);
        SetTheme(ThemeName, force: true);
    }
    // Breeze : à plat, ombres courtes (pas de liseré clair : il se voyait comme une barre blanche)
    const string BreezeCss = ":root:root{--sh:0 1px 3px rgba(0,0,0,.35);--shs:0 1px 2px rgba(0,0,0,.3);--shin:inset 0 1px 2px rgba(0,0,0,.35);--accglow:0 0 0 1px var(--gold);--shadow:rgba(0,0,0,.25)}"
        // coins francs façon Breeze, y compris dans les pages du pote (onglets, boutons en pilule, cartes)
        + ".tab,.wood,.pill,.pos,.qchip,.qtag,.btn,.cert,.lang,input,select,textarea,.sw2{border-radius:5px!important}.sw2{border-radius:999px!important}.g,.cb,.qb,.pop,.card,.dlg,.th,.modal .dlg,.toast,.tipbox{border-radius:8px!important}"
        ;
    // listes déroulantes des pages du pote : plus compactes sous Linux
    const string CompactSelects = "select{line-height:1.3!important;height:auto!important;min-height:0!important}" /* taille et marges : celles de la page, pour rester alignées avec les champs */;
    const string FlatCss = ":root:root{--sh:none;--shs:none;--shin:none;--accglow:none;--shadow:transparent}";

    public static void SetTheme(string name, bool force = false)
    {
        string css = CompactSelects + (name == "system" ? KdeTheme.Css(ThemeCss) : "") + (Relief == "none" ? FlatCss : Relief == "breeze" ? BreezeCss : "");
        if (force && name == ThemeName && css == _sysCss) _sysCss += " ";
        if (name == ThemeName && css == _sysCss) return;
        ThemeName = name; _sysCss = css;
        ThemeChanged?.Invoke();
    }

    /// `<style>` du thème « system » (palette KDE), vide pour les autres thèmes.
    public static string SystemStyle => $"<style id=\"sysTheme\">{_sysCss}</style>";
    public static string ThemeJs => "(function(){var s=document.getElementById('sysTheme');if(!s){s=document.createElement('style');s.id='sysTheme';document.head.appendChild(s)}s.textContent="
        + System.Text.Json.JsonSerializer.Serialize(_sysCss) + ";document.documentElement.style.setProperty('--gz','" + (GuidePx / 14).ToString(System.Globalization.CultureInfo.InvariantCulture) + "');document.documentElement.style.setProperty('--gpx','" + GuidePx.ToString(System.Globalization.CultureInfo.InvariantCulture) + "px');document.documentElement.toggleAttribute('data-nofoot'," + (GuideFooter ? "false" : "true") + ");window.setTheme&&setTheme('" + ThemeName + "')})()";

    /// Exécute sur le fil GTK (les widgets ne se touchent que depuis lui).
    public static void Run(Action a) => GLib.Functions.IdleAdd(0, () => { try { a(); } catch (Exception ex) { Console.WriteLine("ERREUR : " + ex); } return false; });

    /// Lance du JS dans la page (depuis n'importe quel fil), sans attendre le résultat.
    public static void Eval(WebKit.WebView w, string js) => Run(() => w.EvaluateJavascriptAsync(js).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted));

    public static void OpenUrl(string url)
    {
        try
        {
            var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            psi.ArgumentList.Add(url);
            Process.Start(psi);
        }
        catch { }
    }

    /// Pont JS : window.chrome.webview.postMessage / addEventListener("message") comme avec WebView2, pour que les pages
    /// du Hub Windows tournent sans changement. Les images https passent par app://img (cache disque, donc hors ligne).
    const string Shim = """
    (function(){
      const l=[];
      window.chrome=window.chrome||{};
      window.__lusoftLinux=true;
      window.chrome.webview={
        postMessage:m=>window.webkit.messageHandlers.lusoft.postMessage(JSON.stringify(m)),
        addEventListener:(t,f)=>{if(t==='message')l.push(f)},
        removeEventListener:(t,f)=>{const i=l.indexOf(f);if(i>=0)l.splice(i,1)}
      };
      let vt;const vw=()=>{clearTimeout(vt);vt=setTimeout(()=>window.webkit.messageHandlers.lusoft.postMessage('{"t":"vw"}'),200)};addEventListener('resize',vw);addEventListener('load',vw);
      window.__lusoftRecv=d=>l.slice().forEach(f=>f({data:d}));
      const R=u=>(typeof u==='string'&&u.startsWith('https://'))?'app://img?u='+encodeURIComponent(u):u;
      const d=Object.getOwnPropertyDescriptor(HTMLImageElement.prototype,'src');
      Object.defineProperty(HTMLImageElement.prototype,'src',{get:d.get,set(v){d.set.call(this,R(v));},configurable:true});
      const sa=Element.prototype.setAttribute;
      Element.prototype.setAttribute=function(n,v){if(n==='src'&&this instanceof HTMLImageElement)v=R(v);return sa.call(this,n,v);};
      const fix=el=>{
        if(el.tagName==='IMG'){const s=el.getAttribute('src');if(s&&s.startsWith('https://'))sa.call(el,'src',R(s));}
        const st=el.getAttribute&&el.getAttribute('style');
        if(st&&st.includes('https://'))sa.call(el,'style',st.replace(/url\((['"]?)(https:\/\/[^)'"]+)\1\)/g,(m,q,u)=>'url('+q+R(u)+q+')'));
      };
      new MutationObserver(ms=>{for(const m of ms){
        if(m.type==='attributes')fix(m.target);
        else m.addedNodes.forEach(n=>{if(n.nodeType===1){fix(n);n.querySelectorAll&&n.querySelectorAll('img,[style]').forEach(fix);}});
      }}).observe(document,{subtree:true,childList:true,attributes:true,attributeFilter:['src','style']});
    })();
    """;

    static bool _schemeDone;

    static void RegisterScheme()
    {
        if (_schemeDone) return;
        _schemeDone = true;
        var ctx = WebKit.WebContext.GetDefault()!;
        ctx.GetSecurityManager()!.RegisterUriSchemeAsSecure("app");
        ctx.GetSecurityManager()!.RegisterUriSchemeAsCorsEnabled("app");
        ctx.RegisterUriScheme("app", req => _ = ServeAsync(req));
    }

    static async Task ServeAsync(WebKit.URISchemeRequest req)
    {
        byte[]? data = null;
        string type = "application/octet-stream";
        try
        {
            var uri = new Uri(req.GetUri());
            if (uri.Host == "img")
            {
                string? u = System.Web.HttpUtility.ParseQueryString(uri.Query)["u"];
                if (u != null && await ImageCache.GetAsync(u) is { } img) (data, type) = (img.data, img.type);
            }
            else if (uri.Host == "skin")
            {
                // têtes de classe : dossier de l'utilisateur d'abord, puis images intégrées (hors Git), sinon la page affiche l'initiale
                string key = System.IO.Path.GetFileNameWithoutExtension(uri.AbsolutePath);
                string file = System.IO.Path.Combine(AppPaths.Dir, "skins", key + ".png");
                if (key.All(c => char.IsLetterOrDigit(c) || c == '-') && File.Exists(file)) { data = File.ReadAllBytes(file); type = "image/png"; }
                else if (EmbeddedSkin(key) is { } b) { data = b; type = "image/png"; }
            }
            else if (uri.Host == "web")
            {
                var asm = Assembly.GetExecutingAssembly();
                using var s = asm.GetManifestResourceStream("web." + uri.AbsolutePath.TrimStart('/'));
                if (s != null)
                {
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    data = ms.ToArray();
                    type = uri.AbsolutePath.EndsWith(".html") ? "text/html" : uri.AbsolutePath.EndsWith(".css") ? "text/css" : uri.AbsolutePath.EndsWith(".js") ? "text/javascript" : uri.AbsolutePath.EndsWith(".png") ? "image/png" : "application/octet-stream";
                }
            }
        }
        catch { }
        Run(() =>
        {
            if (data == null) { req.FinishError(GLib.Error.NewLiteral(GLib.Functions.QuarkFromString("lusoft"), 404, "not found")); return; }
            req.Finish(Gio.MemoryInputStream.NewFromBytes(GLib.Bytes.New(data)), data.Length, type);
        });
    }

    public static byte[]? EmbeddedSkin(string key)
    {
        var asm = Assembly.GetExecutingAssembly();
        string? n = asm.GetManifestResourceNames().FirstOrDefault(x => x.EndsWith(".skins." + key + ".png", StringComparison.OrdinalIgnoreCase));
        if (n == null) return null;
        using var s = asm.GetManifestResourceStream(n)!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// WebView de base (sans menu contextuel, sans outils de développement) avec le pont JS déjà prêt.
    public static WebKit.WebView NewWebView()
    {
        RegisterScheme();
        var w = WebKit.WebView.New();
        var s = w.GetSettings()!;
        s.EnableDeveloperExtras = false;
        s.EnableWriteConsoleMessagesToStdout = Environment.GetEnvironmentVariable("LUSOFT_DEBUG") == "1"; // erreurs JS des pages, pour le diagnostic
        w.SetBackgroundColor(new Gdk.RGBA { Red = 0.1f, Green = 0.1f, Blue = 0.1f, Alpha = 1 });
        w.Hexpand = true;
        w.Vexpand = true;
        return w;
    }

    /// Branche le pont JS et le verrou de navigation : la page ne quitte jamais son contenu, aucune fenêtre surgissante.
    public static void Setup(WebKit.WebView w, Action<string> onMessage)
    {
        var ucm = w.GetUserContentManager()!;
        ucm.AddScript(WebKit.UserScript.New(Shim, WebKit.UserContentInjectedFrames.AllFrames, WebKit.UserScriptInjectionTime.Start, null, null));
        ucm.OnScriptMessageReceived += (_, e) =>
        {
            string text = e.Value.ToString();
            if (Environment.GetEnvironmentVariable("LUSOFT_DEBUG") == "1") Console.WriteLine("msg page→hôte : " + text);
            onMessage(text);
        };
        ucm.RegisterScriptMessageHandler("lusoft", null);
        w.OnDecidePolicy += (_, e) =>
        {
            if (e.Decision is WebKit.NavigationPolicyDecision nav)
            {
                string uri = nav.NavigationAction.GetRequest().GetUri() ?? "";
                bool first = nav.NavigationAction.GetNavigationType() == WebKit.NavigationType.Other && uri.StartsWith("app://");
                if (!first && !uri.StartsWith("about:")) { e.Decision.Ignore(); return true; }
            }
            else if (e.DecisionType == WebKit.PolicyDecisionType.NewWindowAction) { e.Decision.Ignore(); return true; }
            return false;
        };
    }
}
