using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DofusTurnFocus.Hub;

/// Page DofusBook ouverte par l'utilisateur dans le hub. Sur une page d'équipement, le texte affiché est repris
/// tout seul (le bouton sert de secours). Rien n'est demandé au site en dehors de la page elle-même.
sealed class DofusBookForm : Form
{
    readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    readonly Label _info = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.SubText, Font = Theme.BodyFont(9.5f) };

    /// Texte visible de la page ; true = relevé automatique, false = bouton.
    public event Action<string, bool>? PageText;
    // le contenu arrive après la page : relevé régulier, la page du hub attend qu'il ne bouge plus
    readonly System.Windows.Forms.Timer _watch = new() { Interval = 1500 };

    /// Seules adresses acceptées : https sur dofusbook.net ou d-bk.net.
    public static bool Allowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        new[] { "dofusbook.net", "d-bk.net" }.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    public DofusBookForm()
    {
        WindowFade.Attach(this);
        Text = "DofusBook";
        BackColor = Theme.Bg;
        ClientSize = Theme.Sz(1000, 720);
        StartPosition = FormStartPosition.CenterScreen;
        ShowIcon = false;
        var bar = new Panel { Dock = DockStyle.Top, Height = Theme.Px(44), Padding = Theme.Pad(8, 6, 8, 6) };
        var take = new WoodButton { Text = "Intégrer ce stuff", Dock = DockStyle.Right, Width = Theme.Px(170) };
        take.Click += async (_, _) => await TakeAsync(false);
        _watch.Tick += async (_, _) => { if (_web.CoreWebView2?.Source.Contains("/equipement/") == true) await TakeAsync(true); };
        Disposed += (_, _) => _watch.Dispose();
        _info.Text = "Le stuff s'intègre tout seul dès qu'il est affiché.";
        bar.Controls.Add(_info);
        bar.Controls.Add(take);
        Controls.Add(_web);
        Controls.Add(bar);
    }

    public void Say(string text) => _info.Text = text;

    public async Task OpenAsync(string url)
    {
        if (!Allowed(url)) return;
        if (_web.CoreWebView2 == null)
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Dir, "webview"));
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2!;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            // la fenêtre reste sur DofusBook : ni autre site, ni fenêtre surgissante, ni téléchargement, ni autorisation
            core.NavigationStarting += (_, e) => { if (!Allowed(e.Uri)) e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        }
        _web.CoreWebView2!.Navigate(url);
        _watch.Start();
    }

    async Task TakeAsync(bool auto)
    {
        if (_web.CoreWebView2 == null) return;
        try
        {
            // texte affiché, puis noms portés par les images (objets montrés en icônes)
            string json = await _web.CoreWebView2.ExecuteScriptAsync(
                "(((()=>{const o=[];const v=[...document.querySelectorAll('input[type=text],input:not([type])')].map(i=>i.value.trim()).find(x=>x.length>1&&!/^https?:/i.test(x)&&!/^[\\d\\s.,+-]+$/.test(x));if(v)o.push('@@NOM@@'+v);for(const n of ['Vitalité','Sagesse','Force','Intelligence','Chance','Agilité']){const e=[...document.querySelectorAll('*')].filter(x=>x.children.length===0&&x.textContent.trim()===n).find(x=>{let p=x;for(let k=0;k<4&&p;k++,p=p.parentElement)if(p.querySelectorAll('input').length>=2)return true;return false});if(!e)continue;let p=e;while(p.querySelectorAll('input').length<2)p=p.parentElement;const ii=[...p.querySelectorAll('input')];o.push('@@CAR@@'+n+'='+ii[0].value+','+ii[1].value)}for(const n of ['PA','PM','PO']){const e=[...document.querySelectorAll('*')].filter(x=>x.children.length===0&&x.textContent.trim()===n);for(const x of e){let p=x.parentElement,f=null;for(let k=0;k<3&&p&&!f;k++,p=p.parentElement)f=[...p.querySelectorAll('*')].find(y=>y.children.length===0&&/^\\+\\d+$/.test(y.textContent.trim()));if(f){o.push('@@EXO@@'+n+'='+f.textContent.trim().slice(1));break}}}for(const n of ['PA','PM','PO']){for(const x of [...document.querySelectorAll('*')].filter(x=>x.children.length===0&&x.textContent.trim()===n)){let p=x.parentElement,f=null;for(let k=0;k<3&&p&&!f;k++,p=p.parentElement)f=[...p.querySelectorAll('*')].find(y=>y.children.length===0&&/^\\d+$/.test(y.textContent.trim()));if(f){o.push('@@VAL@@'+n+'='+f.textContent.trim());break}}}return o.length?o.join('\\n')+'\\n':''})())+document.body.innerText+'\\n'+[...document.querySelectorAll('img[alt],[title]')].map(e=>e.alt||e.title).join('\\n')).slice(0,200000)");
            if (JsonSerializer.Deserialize<string>(json) is { Length: > 0 } text) PageText?.Invoke(text, auto);
        }
        catch (Exception ex) { if (!auto) Say("Impossible de lire la page : " + ex.Message); }
    }
}
