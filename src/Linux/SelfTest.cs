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
        // dossier d'essai, posé avant tout le reste : ni les réglages ni le thème de celui qui lance le test n'entrent en jeu
        string home = Directory.CreateTempSubdirectory("lusoft-selftest-").FullName;
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", home);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", home);
        File.WriteAllText(Path.Combine(home, "kdeglobals"), "[General]\nAccentColor=233,100,58\n[Colors:Window]\nBackgroundNormal=20,22,24\nForegroundNormal=252,252,252\n");
        Check(KdeTheme.Css(WebHost.ThemeCss).Contains("--gold:#E9643A"), "thème KDE");

        // réglages : un code de bouton de souris (275) se relit tel quel, un fichier abîmé ne bloque pas les suivants
        WebHost.SetPref("mouse.radial", 0x113);
        Check(WebHost.PrefNum("mouse.radial", 0) == 0x113, "réglages : bouton de souris relu");
        File.WriteAllText(Path.Combine(AppPaths.Dir, "linux-prefs.json"), "{\"lastTab\":\"opt");
        WebHost.SetPref("mouseOn", true);
        Check(WebHost.PrefBool("mouseOn") == true, "réglages : fichier abîmé remplacé");
        File.WriteAllText(Path.Combine(AppPaths.Dir, "step-notes.json"), """{"A":{"3":{"2":{"content":"x"}}}}""");
        WebTabPanel.RenameNotes("A", "B");
        Check(File.ReadAllText(Path.Combine(AppPaths.Dir, "step-notes.json")) == """{"B":{"3":{"2":{"content":"x"}}}}""", "notes : suivent le profil renommé");

        // titres des fenêtres Dofus (règle partagée avec le Hub Windows)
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
        // appairage : la preuve ne passe qu'avec le bon code
        using (var k1 = Secure.NewKeyPair())
        {
            string p1 = Secure.PublicKey(k1), proof = Secure.Proof("123456", "pair1", "PC", p1, "id");
            Check(Secure.ProofOk(proof, "123456", "pair1", "PC", p1, "id") && !Secure.ProofOk(proof, "654321", "pair1", "PC", p1, "id")
                  && !Secure.ProofOk(proof, "", "pair1", "PC", p1, "id"), "appairage : preuve refusée sans le bon code");
        }

        RemotePc();

        // son par fenêtre : seul le jeu actif est entendu ; un flux coupé à la main n'est jamais rétabli sans jeu actif
        {
            string sink(int i, bool mute, string pid, string name) => $$"""{"index":{{i}},"mute":{{(mute ? "true" : "false")}},"properties":{"application.process.id":"{{pid}}","application.name":"{{name}}"} }""";
            string all(bool a, bool b, bool m) => "[" + string.Join(",", sink(1, a, "10", "FMOD Audio"), sink(2, b, "20", "FMOD Audio"), sink(3, m, "2", "Moonlight"), sink(4, false, "99", "Firefox")) + "]";
            string plan(string json, int active, HashSet<int> muted, bool open = true)
            {
                var (todo, after) = SoundFocus.Plan(json, open ? new() { 10, 20 } : new() { 20 }, new() { 30 }, active, muted);
                return string.Join(",", todo.Select(t => (t.Mute ? "-" : "+") + t.Index)) + "|" + string.Join(",", after.Order());
            }
            Check(plan(all(false, false, false), 10, new()) == "-2,-3|2,3", "son : seul le Dofus actif est entendu");
            Check(plan(all(false, true, true), 30, new() { 2, 3 }) == "-1,+3|1,2", "son : le stream Moonlight actif est entendu");
            Check(plan(all(false, true, true), 10, new() { 3 }, open: false) == "+3|", "son : jeu actif fermé, seuls les flux coupés par LuSoft reviennent");
        }

        // chasse au trésor : réponse de dofusdb → un indice par nom, à sa map la plus proche, 10 maps au plus
        {
            string poi(string n) => "{\"name\":{\"fr\":\"" + n + "\"}}";
            string map(int id, int x, int y, int d, params string[] pois) => $$"""{"id":{{id}},"posX":{{x}},"posY":{{y}},"distance":{{d}},"pois":[{{string.Join(",", pois.Select(poi))}}]}""";
            string body = "{\"data\":[" + string.Join(",", map(3, 10, 18, 3, "Menottes", "Rose noire"), map(1, 10, 16, 1, "Rose noire"), map(9, 10, 26, 11, "Loin")) + "]}";
            var h = JsonDocument.Parse(TreasureStore.ToHints(body)).RootElement.GetProperty("hints").EnumerateArray()
                .Select(e => (e.GetProperty("name").GetString() ?? "", e.GetProperty("x").GetInt32(), e.GetProperty("y").GetInt32(), e.GetProperty("d").GetInt32())).ToList();
            Check(h.SequenceEqual(new[] { ("Rose noire", 10, 16, 1), ("Menottes", 10, 18, 3) }), "chasse : indice à sa map la plus proche, au-delà de 10 maps ignoré");
        }

        // interfaces Dofus reçues du hub : posées seulement Dofus fermé, ancien fichier gardé, données invalides refusées
        {
            string dir = Path.Combine(Path.GetTempPath(), "lusoft-selftest-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                DofusPresets.PathOverride = Path.Combine(dir, "preset.json");
                File.WriteAllText(DofusPresets.PathOverride, """{"savedPresets":{"value":[{"presetName":"Combat"}]}}""");
                var (packed, count, _) = DofusPresets.Pack();
                File.WriteAllText(DofusPresets.PathOverride, """{"savedPresets":{"value":[]}}""");
                DofusPresets.DofusOpen = () => true;
                Check(DofusPresets.Install(packed!).Contains("ferme Dofus") && File.ReadAllText(DofusPresets.PathOverride).Contains("[]"), "interfaces : refusées Dofus ouvert");
                DofusPresets.DofusOpen = () => false;
                Check(count == 1 && DofusPresets.Install(packed!).Contains("Combat") && File.ReadAllText(DofusPresets.PathOverride).Contains("Combat")
                      && Directory.GetFiles(dir, "preset.json.avant-lusoft-*").Length == 1, "interfaces : posées, ancien fichier gardé");
                Check(DofusPresets.Install("pas du base64").Contains("illisibles"), "interfaces : données invalides refusées");
            }
            finally { DofusPresets.PathOverride = null; Directory.Delete(dir, true); }
        }

        Directory.Delete(home, true);
        Console.WriteLine(_fails == 0 ? "selftest OK" : $"selftest : {_fails} échec(s)");
        return _fails == 0 ? 0 : 1;
    }

    /// PC distant : un faux agent s'appaire, puis seuls ses messages signés comptent.
    static void RemotePc()
    {
        var cfg = new HubConfig { Remotes = { new RemoteTarget { Host = "x" } } };
        var kwin = new KWinLink(); // pas de Dispose : il déchargerait le script KWin d'un LuSoft ouvert
        var remote = new Remote(cfg, new FileLog("selftest.log"), kwin);
        var ip = System.Net.IPAddress.Parse("192.168.1.50");
        Msg msg(string t, byte[]? key = null) { var m = new Msg { T = t, Pc = "PC2", Chars = new() { new CharInfo { Name = "Zed", Class = "Iop" } } }; if (key != null) Secure.Sign(m, key); return m; }

        remote.Handle(msg("turn"), ip);
        Check(remote.Agents.Count == 0, "PC distant : ordre d'un inconnu ignoré");
        remote.Handle(msg("hello"), ip);
        Check(remote.Agents["PC2"].Online && remote.Chars().Single() is ("PC2", { Name: "Zed" }) && remote.NeedsPairing("PC2"), "PC distant : agent découvert, non appairé");

        using var mine = Secure.NewKeyPair();
        Msg pair(string code) { var m = new Msg { T = "pair1", Pc = "PC2", Text = Secure.PublicKey(mine) }; m.Char = Secure.Proof(code, "pair1", m.Pc, m.Text, m.Id); return m; }
        remote.Handle(pair("123456"), ip);
        Check(!remote.IsPaired("PC2"), "appairage : refusé sans code affiché");
        string code = remote.StartPairing("PC2"), wrong = code == "000000" ? "111111" : "000000";
        for (int i = 0; i < 3; i++) remote.Handle(pair(wrong), ip);
        Check(!remote.Pairing, "appairage : code annulé après 3 essais faux");
        remote.Handle(pair(code), ip);
        Check(!remote.IsPaired("PC2"), "appairage : code annulé refusé ensuite");
        code = remote.StartPairing("PC2");
        remote.Handle(pair(code), ip);
        Check(remote.IsPaired("PC2") && !remote.Pairing, "appairage : réussi avec le bon code, qui ne sert qu'une fois");

        var key = Convert.FromBase64String(cfg.AgentKeys["PC2"]);
        remote.Handle(msg("hello"), System.Net.IPAddress.Parse("10.0.0.9"));
        Check(remote.Agents["PC2"].Endpoint.Address.Equals(ip) && remote.NeedsPairing("PC2"), "PC distant : message non signé refusé une fois appairé");

        // stream au premier plan : le perso distant est le compte courant, et « suivant » ne réactive pas une fenêtre déjà devant
        kwin.ApplyWindows("""{"active":"m1","windows":[{"id":"d1","title":"Dofus","pid":0},{"id":"m1","title":"PC2 - Moonlight","pid":30,"ml":true}]}""");
        Check(kwin.Windows.Single().Id == "d1" && kwin.Moonlights.Single().Id == "m1", "KWin : fenêtres Dofus et Moonlight séparées");
        Check(remote.Front() is ("PC2", null) && remote.Focus("PC2", "Zed") == null && remote.Front() is ("PC2", "Zed"), "PC distant : perso courant suivi");
        kwin.ApplyWindows("""{"active":"d1","windows":[{"id":"d1","title":"Dofus","pid":0},{"id":"m1","title":"PC2 - Moonlight","pid":30,"ml":true}]}""");
        Check(remote.Front() == null && remote.Focus("PC2", "Zed") == "m1", "PC distant : fenêtre Moonlight à activer");

        remote.Agents["PC2"].Chars = new();
        var signed = msg("hello", key);
        remote.Handle(signed, ip);
        Check(remote.Chars().Count() == 1 && !remote.NeedsPairing("PC2"), "PC distant : message signé accepté");
        remote.Agents["PC2"].Chars = new();
        remote.Handle(signed, ip);
        Check(!remote.Chars().Any(), "PC distant : message rejoué ignoré");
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
