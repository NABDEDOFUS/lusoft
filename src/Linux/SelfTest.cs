using System.Text.Json;
using DofusTurnFocus;
using DofusTurnFocus.Hub;

/// `LuSoft-Linux --selftest` : vérifie la logique qui ne demande ni KWin ni écran. Sert aussi à la CI avant de publier.
static class SelfTest
{
    static int _fails;
    static void Check(bool ok, string what) { if (!ok) { _fails++; Console.WriteLine("ÉCHEC : " + what); } }

    public static int Run()
    {
        // titres des fenêtres Dofus (règle partagée avec le Hub Windows)
        Check(KdeTheme.Css(WebHost.ThemeCss) is { Length: > 0 } kc && kc.Contains("--gold:#E9643A") || !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config/kdeglobals")), "thème KDE");
        Check(DofusWindows.Parse("Pseudo - Crâ - 3.7.14.18 - Release") is ("Pseudo", "Crâ"), "titre en jeu");
        Check(DofusWindows.Parse("Dofus") == null, "écran de connexion");
        Check(DofusWindows.Parse("") == null, "titre vide");
        Check(WebTabPanel.ClassKey("Éniripsa") == "eniripsa" && WebTabPanel.ClassKey("Crâ") == "cra", "clé de classe");

        // mise à jour : seule une Release du dépôt, avec empreinte, plus récente que la version courante
        Check(Updater.IsReleaseUrl($"https://github.com/{Updater.Repo}/releases/download/v9.9.9/{Updater.Asset}"), "URL de Release valide");
        Check(!Updater.IsReleaseUrl($"https://github.com/autre/depot/releases/download/v9.9.9/{Updater.Asset}"), "URL d'un autre dépôt refusée");
        Check(!Updater.IsReleaseUrl($"http://github.com/{Updater.Repo}/releases/download/v9.9.9/{Updater.Asset}"), "http refusé");
        string rel(string tag, string digest) => $$"""{"tag_name":"{{tag}}","assets":[{"name":"{{Updater.Asset}}","size":10,"digest":{{digest}},"browser_download_url":"https://github.com/{{Updater.Repo}}/releases/download/{{tag}}/{{Updater.Asset}}"}]}""";
        string sha = "\"sha256:" + new string('a', 64) + "\"";
        using (var d = JsonDocument.Parse(rel("v99.0.0", sha))) Check(Updater.Pick(d.RootElement)?.Tag == "v99.0.0", "release plus récente trouvée");
        using (var d = JsonDocument.Parse(rel("v0.0.1", sha))) Check(Updater.Pick(d.RootElement) == null, "release plus ancienne ignorée");
        using (var d = JsonDocument.Parse(rel("v99.0.0", "null"))) Check(Updater.Pick(d.RootElement) == null, "sans empreinte : pas de mise à jour");

        // cycle des comptes : ordre d'initiative, profil, bouclage
        var cfg = new HubConfig { Order = { "A", "B", "C" }, GuideProfile = "p" };
        var core = new LinuxCore(cfg, new FileLog("selftest.log"));
        Check(core.ForProfile(new() { new("A", "x", null, "1"), new("B", "x", null, "2") }).Count == 2, "profil sans persos rattachés : tous");
        cfg.ProfileChars["p"] = new() { "B" };
        Check(core.ForProfile(new() { new("A", "x", null, "1"), new("B", "x", null, "2") }).Select(a => a.Name).SequenceEqual(new[] { "B" }), "profil avec persos rattachés");

        // import Ganymède : étape la plus avancée, cases réunies, indices décalés de 0 à 1
        var prof = new GuideStore.Profile();
        prof.Progress[7] = 5; prof.Checks["7:1"] = new() { 2 };
        using (var d = JsonDocument.Parse("[{\"id\":7,\"currentStep\":3,\"steps\":{\"0\":{\"checkboxes\":[0,1]}}},{\"id\":8,\"currentStep\":10,\"steps\":{}},{\"id\":9,\"currentStep\":0,\"steps\":{}}]"))
        {
            var (g, b) = GanymedeImport.Merge(prof, d.RootElement, id => id == 8 ? 6 : 0);
            Check(prof.Progress[7] == 5, "Ganymède : pas de régression d'étape");
            Check(prof.Progress[8] == 6, "Ganymède : étape bornée au nombre d'étapes");
            Check(!prof.Progress.ContainsKey(9), "Ganymède : guide non commencé ignoré");
            Check(prof.Checks["7:1"].OrderBy(x => x).SequenceEqual(new[] { 1, 2 }), "Ganymède : cases réunies (0 -> 1)");
            Check(g == 2 && b == 1, "Ganymède : comptes");
        }
        using (var d2 = JsonDocument.Parse("[{\"id\":7,\"currentStep\":3,\"steps\":{\"0\":{\"checkboxes\":[0,1]}}}]"))
            Check(GanymedeImport.Merge(prof, d2.RootElement, _ => 0) == (0, 0), "Ganymède : second passage sans changement");

        Console.WriteLine(_fails == 0 ? "selftest OK" : $"selftest : {_fails} échec(s)");
        return _fails == 0 ? 0 : 1;
    }
}
