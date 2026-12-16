using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Onglet Outils : calculateur d'XP de métier et liste de crafts (ingrédients à réunir). Page : tools.html.
/// Tout est calculé dans la page à partir des données gardées sur le PC : marche sans connexion.
public sealed class ToolsPanel : WebTabPanel
{
    static readonly string[] Hosts = { "dofusdb.fr" };
    protected override string[] LinkHosts => Hosts;

    readonly ToolsStore _store = new();
    readonly TreasureStore _treasure = new();

    readonly string _view; // "tools" = Outils ; "stuff" = onglet Stuff à part (même page, autre vue)

    public ToolsPanel(FileLog log, string view = "tools") : base(log, "tools.html", view == "stuff" ? "Stuff" : "Outils", "Chargement des outils…")
    {
        _view = view;
        _store.AllProgress += (n, total) => Post(new JsonObject { ["t"] = "allProgress", ["n"] = n, ["total"] = total });
        _store.Progress += (n, total) => Post(new JsonObject { ["t"] = "progress", ["n"] = n, ["total"] = total });
        AddTool(Picto.Refresh, "Retélécharger les données des métiers", "reload");
        if (view == "tools") _ = Task.Run(PrefetchAsync); // dès le lancement du hub : données et images prêtes sur le PC (une seule fois)
    }

#if !LINUX
    // Outils et Stuff : deux pages pour le même fichier. Chacune n'écrit que ses clés, sinon l'une écrase les stuffs (ou l'XP) de l'autre.
    static readonly HashSet<string> StuffKeys = new() { "stuffs", "cur", "stuffTab" };
    JsonElement Merged(JsonElement st)
    {
        if (st.ValueKind != JsonValueKind.Object || JsonNode.Parse(_store.LoadState()) is not JsonObject disk) return st;
        foreach (var p in st.EnumerateObject())
            if (StuffKeys.Contains(p.Name) == (_view == "stuff")) disk[p.Name] = JsonNode.Parse(p.Value.GetRawText());
        return JsonDocument.Parse(disk.ToJsonString()).RootElement;
    }
#else
    static JsonElement Merged(JsonElement st) => st; // Linux : une seule page (Stuff dans Outils)
#endif

#if !LINUX
    // la page dit quelle vue afficher : Outils sans Stuff, ou Stuff seul
    protected override string PageHtml(string page) => base.PageHtml(page).Replace("<body>", "<body><script>window.TOOLS_VIEW='" + _view + "';</script>");
#endif

    async Task PrefetchAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5)); // le temps que le hub s'affiche
            string jobs = await _store.DataJsonAsync();
            string stuff = await _store.StuffJsonAsync();
            string all = await _store.AllItemsJsonAsync();
            await Task.Delay(TimeSpan.FromSeconds(60)); // après les guides et les boss
            int n = await ImageCache.PrefetchManyAsync(ToolsStore.ImageUrls(jobs, stuff, all, ReadResource("tools.html")));
            if (n > 0) Log.Write($"Images des outils gardées sur le PC : {n}.");
        }
        catch (Exception ex) { Log.Write("Téléchargement des outils interrompu : " + Reason(ex)); }
    }

    protected override async Task OnMessage(string t, JsonElement m)
    {
        switch (t)
        {
            case "ready":
                PostRaw("{\"t\":\"init\",\"state\":" + _store.LoadState() + "}");
                await SendData(false);
                break;
            case "reload":
                await SendData(true);
                break;
            case "save":
                if (m.TryGetProperty("state", out var st)) _store.SaveState(Merged(st));
                break;
            case "stuff":
                await SendStuff();
                break;
            case "allItems":
                try { PostRaw("{\"t\":\"allItems\",\"data\":" + await _store.AllItemsJsonAsync() + "}"); }
                catch (Exception ex) { Post(new JsonObject { ["t"] = "allError", ["text"] = "Impossible de charger tous les objets : " + Reason(ex) }); }
                break;
            case "treasureNames":
                try { PostRaw("{\"t\":\"treasureNames\",\"names\":" + await _treasure.NamesJsonAsync() + "}"); }
                catch (Exception ex) { Post(new JsonObject { ["t"] = "treasureError", ["text"] = "Noms des indices indisponibles : " + Reason(ex) }); }
                break;
            case "treasure":
                await SendHints(m);
                break;
            case "dbk":
                await OpenDofusBook(S(m, "url"));
                break;
            case "dbkDone":
                if (B(m, "ok")) _dbk?.Close();
                else _dbk?.Say("Aucun objet reconnu : attends que le stuff soit affiché, puis réessaie.");
                break;
            case "big":
                _big = B(m, "on") && Visible; // pas d'agrandissement si un autre onglet est affiché
                BigChanged?.Invoke(_big);
                break;
            case "icons":
                // métier ouvert : ses icônes gardées sur le disque pour la prochaine fois hors ligne
                if (m.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
                {
                    var list = ids.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out _)).Select(e => e.GetInt32()).Take(3000).ToList();
                    _ = Task.Run(() => ImageCache.PrefetchAsync(ToolsStore.IconUrls(list)));
                }
                break;
        }
    }

    async Task SendData(bool force)
    {
        try { PostRaw("{\"t\":\"data\",\"data\":" + await _store.DataJsonAsync(force) + "}"); }
        catch (Exception ex) { Post(Error("Impossible de charger les données des métiers : " + Reason(ex) + ". Il faut internet une première fois.")); }
    }

    async Task SendStuff()
    {
        try
        {
            string json = await _store.StuffJsonAsync();
            PostRaw("{\"t\":\"heads\",\"data\":" + ClassHeadsJson(json) + "}"); // avant les données : l'écran les affiche
            PostRaw("{\"t\":\"stuffData\",\"data\":" + json + "}");
        }
        catch (Exception ex) { Post(new JsonObject { ["t"] = "stuffError", ["text"] = "Impossible de charger les équipements : " + Reason(ex) + ". Il faut internet une première fois." }); }
    }

    async Task SendHints(JsonElement m)
    {
        int mapId = I(m, "mapId");
        try
        {
            string json = B(m, "web")
                ? await _treasure.HintsJsonAsync(I(m, "x"), I(m, "y"), S(m, "dir"), mapId > 0 ? mapId : null)
                : TreasureStore.LocalJson(I(m, "x"), I(m, "y"), S(m, "dir"));
            PostRaw("{\"t\":\"treasure\",\"data\":" + json + "}");
        }
        catch (Exception ex) { Post(new JsonObject { ["t"] = "treasureError", ["text"] = "Indices indisponibles : " + Reason(ex) }); }
    }

    DofusBookForm? _dbk;

    async Task OpenDofusBook(string url)
    {
        if (!DofusBookForm.Allowed(url)) return;
        if (_dbk == null || _dbk.IsDisposed)
        {
            _dbk = new DofusBookForm { TopMost = FindForm()?.TopMost == true };
            _dbk.PageText += (text, auto) => Post(new JsonObject { ["t"] = "dbkText", ["text"] = text, ["auto"] = auto });
            _dbk.Show(FindForm());
        }
        _dbk.Activate();
        await _dbk.OpenAsync(url);
    }

    /// Fenêtre agrandie pour le stuff (true) ou taille normale (false).
    public event Action<bool>? BigChanged;
    bool _big;

    /// L'onglet vient d'être affiché.
    public void Activated() => Post(new JsonObject { ["t"] = "activated" });

    /// Un autre onglet est affiché : la fenêtre reprend sa taille normale.
    public void Deactivated()
    {
        if (!_big) return;
        _big = false;
        BigChanged?.Invoke(false);
    }
}
