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

    public ToolsPanel(FileLog log) : base(log, "tools.html", "Outils", "Chargement des outils…")
    {
        _store.Progress += (n, total) => Post(new JsonObject { ["t"] = "progress", ["n"] = n, ["total"] = total });
        AddTool(Picto.Refresh, "Retélécharger les données des métiers", "reload");
        _ = PrefetchAsync(); // dès le lancement du hub : données prêtes avant de passer hors ligne
    }

    async Task PrefetchAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(90)); // après les guides et les boss : pas de téléchargements en même temps
            await _store.DataJsonAsync();
        }
        catch (Exception ex) { Log.Write("Données des métiers indisponibles : " + Reason(ex)); }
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
                if (m.TryGetProperty("state", out var st)) _store.SaveState(st);
                break;
            case "stuff":
                await SendStuff();
                break;
            case "big":
                _big = B(m, "on");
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
        try { PostRaw("{\"t\":\"stuffData\",\"data\":" + await _store.StuffJsonAsync() + "}"); }
        catch (Exception ex) { Post(new JsonObject { ["t"] = "stuffError", ["text"] = "Impossible de charger les équipements : " + Reason(ex) + ". Il faut internet une première fois." }); }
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
