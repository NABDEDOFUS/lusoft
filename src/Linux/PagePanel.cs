using System.Text.Json;
using System.Text.Json.Nodes;

namespace DofusTurnFocus.Hub;

/// Page du shell (navigation, Comptes, Options) : même pont JS que les onglets, avec un gestionnaire de messages fourni par l'appli.
public sealed class PagePanel : WebTabPanel
{
    readonly Func<string, JsonElement, Task> _handler;
    public PagePanel(FileLog log, string page, string name, Func<string, JsonElement, Task> handler) : base(log, "web." + page, name, "")
        => _handler = handler;
    protected override string[] LinkHosts => Array.Empty<string>();
    // Clone : le JsonDocument du message est libéré au retour, mais les gestionnaires relisent m plus tard (sur le fil GTK)
    protected override Task OnMessage(string type, JsonElement m) => _handler(type, m.Clone());
    public void Send(JsonObject o) => Post(o);
    public void SendRaw(string json) => PostRaw(json);
}
