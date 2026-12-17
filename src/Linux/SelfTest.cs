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

        // boutons de souris : BTN_LEFT..BTN_TASK = bits 16 à 23 du 5e bloc de 64 bits (le plus fort écrit en premier)
        Check(MouseButtons.HasSideButtonsCaps("ff0000 0 0 0 0") && MouseButtons.HasSideButtonsCaps("70000 0 0 0 0") == false && MouseButtons.HasSideButtonsCaps("1f0000 0 0 0 0"), "souris : boutons latéraux reconnus");
        Check(!MouseButtons.HasSideButtonsCaps("1 80000000000000 0 0 0") && !MouseButtons.HasSideButtonsCaps(""), "souris : un clavier n'est pas une souris");
        // synchro Metamob : fusion en miroir, puis un tour complet contre un faux serveur
        Check(MetamobApi.Merge(new() { 1, 2 }, new() { 1, 3 }, new() { 2, 4 }).SetEquals(new[] { 3, 4 }), "Metamob : fusion miroir");
        Check(MetamobApi.Merge(new(), new() { 1 }, new() { 2 }).SetEquals(new[] { 1, 2 }), "Metamob : première synchro = union");
        MetamobFake().GetAwaiter().GetResult();
        // appairage en un clic : code de comparaison stable, 4 chiffres, propre à chaque clé
        using (var k1 = Secure.NewKeyPair()) using (var k2 = Secure.NewKeyPair())
        {
            string p1 = Secure.PublicKey(k1), p2 = Secure.PublicKey(k2), f1 = Secure.Fingerprint(p1);
            Check(f1.Length == 4 && f1.All(char.IsDigit) && f1 == Secure.Fingerprint(p1), "appairage : code de comparaison sur 4 chiffres, stable");
            Check(Secure.Fingerprint(p2) != f1 || Secure.Fingerprint(p2 + "x") != f1, "appairage : code de comparaison propre à la clé");
            Check(Secure.ProofOk(Secure.Proof("", "pair1", "PC", p1, "id"), "", "pair1", "PC", p1, "id")
                  && !Secure.ProofOk(Secure.Proof("", "pair1", "PC", p1, "id"), "123456", "pair1", "PC", p1, "id"), "appairage : preuve sans code distincte d'une preuve avec code");
        }

        Console.WriteLine(_fails == 0 ? "selftest OK" : $"selftest : {_fails} échec(s)");
        return _fails == 0 ? 0 : 1;
    }

    static async Task MetamobFake()
    {
        var qty = new Dictionary<int, int> { [1] = 1, [2] = 3, [3] = 0, [4] = 0 }; // le site : 1 et 2 possédés (2 en 3 exemplaires)
        var patches = new List<string>();
        int port = new Random().Next(20000, 40000);
        using var srv = new System.Net.HttpListener();
        srv.Prefixes.Add($"http://127.0.0.1:{port}/api/");
        srv.Start();
        bool authOk = true;
        var loop = Task.Run(async () =>
        {
            while (srv.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await srv.GetContextAsync(); } catch { return; }
                if (c.Request.Headers["Authorization"] != "Bearer secret") authOk = false;
                string path = c.Request.Url!.AbsolutePath, body = new StreamReader(c.Request.InputStream).ReadToEnd(), res = "{}";
                if (path.EndsWith("/v1/me")) res = "{\"data\":{\"username\":\"toto\"}}";
                else if (path.EndsWith("/v1/quests")) res = "{\"data\":[{\"slug\":\"abc\",\"character_name\":\"Iop\",\"quest_template\":{\"quest_type\":{\"slug\":\"ocre\"}}}]}";
                else if (c.Request.HttpMethod == "PATCH") { patches.Add(body); foreach (var m in JsonDocument.Parse(body).RootElement.GetProperty("monsters").EnumerateArray()) qty[m.GetProperty("monster_id").GetInt32()] = m.GetProperty("quantity").GetInt32(); }
                else res = "{\"data\":{\"monsters\":[" + string.Join(",", qty.Select(k => $"{{\"id\":{k.Key},\"quantity\":{k.Value}}}")) + "],\"pagination\":{\"total\":4}}}";
                var bytes = System.Text.Encoding.UTF8.GetBytes(res);
                c.Response.ContentType = "application/json"; c.Response.OutputStream.Write(bytes); c.Response.Close();
            }
        });
        Environment.SetEnvironmentVariable("LUSOFT_METAMOB_API", $"http://127.0.0.1:{port}/api");
        var api = new MetamobApi("secret");
        Check(await api.Me() == "toto" && (await api.Quests())[0].type == "ocre", "Metamob : /me et /quests");
        var known = new HashSet<int> { 1, 2, 3, 4, 99 };
        // première synchro : local {3, 99 hors quête} + site {1,2} -> {1,2,3} ; la quantité 3 du monstre 2 reste intacte
        var m1 = await api.Sync("abc", known, new(), new() { 3, 99 });
        Check(m1.SetEquals(new[] { 1, 2, 3, 99 }) && qty[3] == 1 && qty[2] == 3 && !qty.ContainsKey(99), "Metamob : première synchro");
        // décocher 2 en local : le site passe à 0 ; cocher 4 sur le site : revient en local
        qty[4] = 1;
        var m2 = await api.Sync("abc", known, m1, new() { 1, 3, 99 });
        Check(m2.SetEquals(new[] { 1, 3, 4, 99 }) && qty[2] == 0 && qty[4] == 1, "Metamob : décochage propagé, ajout distant repris");
        srv.Stop(); await loop;
        Check(authOk, "Metamob : clé envoyée en Bearer");
    }
}
