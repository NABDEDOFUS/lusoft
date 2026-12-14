namespace DofusTurnFocus.Hub;

/// Page DofusBook ouverte par l'utilisateur dans une fenêtre à part (même rôle que Hub/Tools/DofusBookForm.cs sous Windows).
/// Sur une page d'équipement, le texte affiché est repris tout seul (le bouton sert de secours). Rien n'est demandé au site
/// en dehors de la page elle-même ; session WebKit éphémère (ni cookies ni cache partagés avec le reste du hub).
public sealed class DofusBookForm
{
    Gtk.Window? _win;
    WebKit.WebView? _web;
    readonly Gtk.Label _info = Gtk.Label.New("Le stuff s'intègre tout seul dès qu'il est affiché.");
    readonly System.Windows.Forms.Timer _watch = new() { Interval = 1500 };

    public bool TopMost;
    public bool IsDisposed { get; private set; } = true;

    /// Texte visible de la page ; true = relevé automatique, false = bouton.
    public event Action<string, bool>? PageText;

    /// Seules adresses acceptées : https sur dofusbook.net ou d-bk.net.
    public static bool Allowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        new[] { "dofusbook.net", "d-bk.net" }.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    public void Show(HostForm? owner)
    {
        _win = Gtk.Window.New();
        _win.SetTitle("DofusBook");
        _win.SetDefaultSize(1000, 720);
        var session = WebKit.NetworkSession.NewEphemeral();
        _web = (WebKit.WebView)WebKit.WebView.NewWithProperties(new[] { new GObject.ConstructArgument("network-session", new GObject.Value(session)) });
        _web.Hexpand = true; _web.Vexpand = true;
        var s = _web.GetSettings()!;
        s.EnableDeveloperExtras = false;
        s.JavascriptCanAccessClipboard = false;

        // la fenêtre reste sur DofusBook : ni autre site, ni fenêtre surgissante, ni téléchargement, ni autorisation
        _web.OnDecidePolicy += (_, e) =>
        {
            if (e.Decision is WebKit.NavigationPolicyDecision nav)
            {
                if (!Allowed(nav.NavigationAction.GetRequest().GetUri() ?? "")) { e.Decision.Ignore(); return true; }
            }
            else if (e.DecisionType == WebKit.PolicyDecisionType.NewWindowAction) { e.Decision.Ignore(); return true; }
            return false;
        };
        _web.OnPermissionRequest += (_, e) => { e.Request.Deny(); return true; };
        session.OnDownloadStarted += (_, e) => e.Download.Cancel();

        var take = Gtk.Button.NewWithLabel("Intégrer ce stuff");
        take.OnClicked += async (_, _) => await TakeAsync(false);
        _info.Hexpand = true; _info.Halign = Gtk.Align.Start; _info.MarginStart = 10;
        var bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        bar.MarginTop = bar.MarginBottom = bar.MarginEnd = 8;
        bar.Append(_info); bar.Append(take);
        var col = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        col.Append(bar); col.Append(_web);
        _win.SetChild(col);
        _watch.Tick += async (_, _) => { if (_web?.GetUri()?.Contains("/equipement/") == true) await TakeAsync(true); };
        _win.OnCloseRequest += (_, _) => { _watch.Stop(); IsDisposed = true; return false; };
        IsDisposed = false;
        _win.Present();
    }

    public void Activate() => _win?.Present();
    public void Close() => _win?.Close();
    public void Say(string text) => WebHost.Run(() => _info.SetText(text));

    public Task OpenAsync(string url)
    {
        if (!Allowed(url) || _web == null) return Task.CompletedTask;
        _web.LoadUri(url);
        _watch.Start();
        return Task.CompletedTask;
    }

    async Task TakeAsync(bool auto)
    {
        if (_web == null) return;
        try
        {
            // texte affiché, puis noms portés par les images (objets montrés en icônes)
            var v = await _web.EvaluateJavascriptAsync(
                "(((()=>{const o=[];const v=[...document.querySelectorAll('input[type=text],input:not([type])')].map(i=>i.value.trim()).find(x=>x.length>1&&!/^https?:/i.test(x)&&!/^[\\d\\s.,+-]+$/.test(x));if(v)o.push('@@NOM@@'+v);for(const n of ['Vitalité','Sagesse','Force','Intelligence','Chance','Agilité']){const e=[...document.querySelectorAll('*')].filter(x=>x.children.length===0&&x.textContent.trim()===n).find(x=>{let p=x;for(let k=0;k<4&&p;k++,p=p.parentElement)if(p.querySelectorAll('input').length>=2)return true;return false});if(!e)continue;let p=e;while(p.querySelectorAll('input').length<2)p=p.parentElement;const ii=[...p.querySelectorAll('input')];o.push('@@CAR@@'+n+'='+ii[0].value+','+ii[1].value)}for(const n of ['PA','PM','PO']){const e=[...document.querySelectorAll('*')].filter(x=>x.children.length===0&&x.textContent.trim()===n);for(const x of e){let p=x.parentElement,f=null;for(let k=0;k<3&&p&&!f;k++,p=p.parentElement)f=[...p.querySelectorAll('*')].find(y=>y.children.length===0&&/^\\+\\d+$/.test(y.textContent.trim()));if(f){o.push('@@EXO@@'+n+'='+f.textContent.trim().slice(1));break}}}for(const n of ['PA','PM','PO']){for(const x of [...document.querySelectorAll('*')].filter(x=>x.children.length===0&&x.textContent.trim()===n)){let p=x.parentElement,f=null;for(let k=0;k<3&&p&&!f;k++,p=p.parentElement)f=[...p.querySelectorAll('*')].find(y=>y.children.length===0&&/^\\d+$/.test(y.textContent.trim()));if(f){o.push('@@VAL@@'+n+'='+f.textContent.trim());break}}}return o.length?o.join('\\n')+'\\n':''})())+document.body.innerText+'\\n'+[...document.querySelectorAll('img[alt],[title]')].map(e=>e.alt||e.title).join('\\n')).slice(0,200000)");
            string text = v?.ToString() ?? "";
            if (Environment.GetEnvironmentVariable("LUSOFT_DBK_DUMP") is { Length: > 0 } dump) // diagnostic : structure réelle de la page (champs, libellés), pour ajuster la lecture
                try { var html = await _web.EvaluateJavascriptAsync("[...document.querySelectorAll('input,textarea,select')].map(i=>i.tagName+' type='+i.type+' name='+i.name+' id='+i.id+' class='+i.className+' value='+i.value).join('\\n')+'\\n----\\n'+document.body.innerText.slice(0,6000)"); File.WriteAllText(dump, html?.ToString() ?? ""); } catch { }
            if (text.Length > 0) PageText?.Invoke(text, auto);
        }
        catch (Exception ex) { if (!auto) Say("Impossible de lire la page : " + ex.Message); }
    }
}
