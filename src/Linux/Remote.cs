namespace DofusTurnFocus.Hub;

/// Fondations du PC distant (Moonlight + agent). Rien n'est actif en v1 : aucun port n'est ouvert et la liste reste vide.
/// Le reste du hub (comptes, profils, focus) passe déjà par ici : brancher le réseau plus tard ne changera pas leur code.
/// Protocole, signatures et appairage : Shared/Protocol.cs et Shared/Secure.cs, déjà compilés avec ce projet.
public sealed class AgentState
{
    public string Pc = "";
    public List<CharInfo> Chars = new();
    public DateTime LastSeen;
    public string? LastChar;
    public bool Online => DateTime.Now - LastSeen < TimeSpan.FromSeconds(8);
}

public sealed class Remote
{
    public Dictionary<string, AgentState> Agents { get; } = new();

    /// À faire : écouter Protocol.HubPort (UDP 47810), vérifier les messages (Secure), tenir Agents à jour.
    public void Start() { }

    /// Persos des PC distants connectés (vide tant que Start() ne fait rien).
    public IEnumerable<(string Pc, CharInfo Char)> Chars() =>
        Agents.Values.Where(a => a.Online).SelectMany(a => a.Chars.Select(c => (a.Pc, c)));

    /// À faire : trouver la fenêtre Moonlight du PC (KWin, resourceClass « moonlight »), l'activer, puis envoyer « disarm » à l'agent.
    public string? Focus(string pc, string name) => null;
}
