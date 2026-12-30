// LuSoft (Linux) : script KWin chargé par le hub.
// Il liste les fenêtres Dofus et Moonlight, active celle qu'on lui indique et relaie les raccourcis. Rien n'est envoyé au jeu.
const SVC = "org.lusoft.Hub", OBJ = "/org/lusoft/Hub", IFACE = "org.lusoft.Hub";
const cls = w => (w && w.resourceClass ? String(w.resourceClass) : "").toLowerCase();
const isDofus = w => cls(w).startsWith("dofus.x64");
const isMoon = w => cls(w).includes("moonlight"); // stream d'un PC distant
const isGame = w => isDofus(w) || isMoon(w);
const isHub = w => cls(w) === "org.lusoft.hub";
const wid = w => String(w.internalId);

function push() {
    const wins = workspace.windowList().filter(isGame).map(w => ({ id: wid(w), title: String(w.caption), pid: w.pid, ml: isMoon(w) }));
    const a = workspace.activeWindow;
    callDBus(SVC, OBJ, IFACE, "Windows", JSON.stringify({ windows: wins, active: a ? wid(a) : "" }));
}

function activate(id) {
    if (!id) return;
    const w = workspace.windowList().find(x => wid(x) === id);
    if (!w) return;
    if (w.minimized) w.minimized = false;
    workspace.activeWindow = w;
}

// Barre flottante et roue : toujours au-dessus, hors barre des tâches et Alt+Tab ; la roue s'ouvre sous la souris.
// Fenêtre d'onglet (« LuSoft · Guides »…) : posée contre la barre flottante, à la première place libre en s'éloignant d'elle.
const docked = new Set(), rememberers = new Map();
// KWin place la fenêtre à son ouverture (au centre) après notre premier réglage : on le réapplique deux fois, 150 ms plus tard.
// La fenêtre reste transparente jusqu'à sa place (sinon on la voit passer au centre) : voir show().
function show(w) { try { w.opacity = 1; } catch (e) {} }
const placed = new Map(); // place visée par setGeo : la géométrie réelle n'est pas encore à jour pendant les 300 ms de réapplication
// Option « Les fenêtres suivent la barre » : tant que la barre est cachée, seule sa ligne au bord compte pour l'aimant.
const isBar = w => String(w.caption) === "LuSoft Barre", LINE = 6; // LINE = BarEdge du hub
let tucked = false, barAt = ""; // barAt : la barre est à sa place (id de sa fenêtre)
function rectOf(x) {
    const r = placed.get(wid(x)) || x.frameGeometry;
    return tucked && isBar(x) ? { x: onRight(r, x) ? r.x : r.x + r.width - LINE, y: r.y, width: LINE, height: r.height } : r;
}
// les fenêtres vont à droite de la barre quand elle est dans la moitié gauche de l'écran
const onRight = (b, bar) => { const area = workspace.clientArea(KWin.MaximizeArea, bar); return b.x + b.width / 2 < area.x + area.width / 2; };
function setGeo(w, r) {
    placed.set(wid(w), r);
    w.frameGeometry = r;
    const again = () => { if (!w.move && !w.resize) w.frameGeometry = placed.get(wid(w)) || r; }; // la barre a pu se cacher entre-temps
    callDBus(SVC, OBJ, IFACE, "Shortcut", "wait", () => {
        again();
        // visible seulement après l'animation d'ouverture de KWin (fondu ~150-250 ms), pour ne pas la voir
        callDBus(SVC, OBJ, IFACE, "Shortcut", "wait", () => { again(); show(w); });
    });
}
const asked = new Set();
function dock(w) {
    const c = String(w.caption);
    if (!(c.startsWith("LuSoft \u00b7 ") || c === "LuSoft") || docked.has(wid(w))) return; // fenêtres d'onglet et hub
    const all = workspace.windowList().filter(isHub);
    const bar = all.find(x => String(x.caption) === "LuSoft Barre");
    const g = w.frameGeometry;
    if (g.width < 100) return; // taille pas encore connue : on réessaie au prochain changement de géométrie
    if (!bar && c === "LuSoft") { // le hub attend la barre pour se coller à elle (si le hub annonce qu'il en aura une), invisible d'ici là
        if (!asked.has(wid(w))) { asked.add(wid(w)); callDBus(SVC, OBJ, IFACE, "Shortcut", "winget:-", r => { if (String(r) !== "bar") show(w); }); }
        return;
    }
    docked.add(wid(w));
    const area0 = workspace.clientArea(KWin.MaximizeArea, bar || w);
    const remember = () => { try { const f = w.frameGeometry; callDBus(SVC, OBJ, IFACE, "Shortcut", "winpos:" + c + "|" + [f.x, f.y, f.width, f.height].map(Math.round).join(",")); } catch (e) {} };
    w.interactiveMoveResizeFinished.connect(() => { remember(); if (tucked) callDBus(SVC, OBJ, IFACE, "Shortcut", "wait", () => clearLine(w)); });
    // réduite, une fenêtre d'onglet serait perdue (absente de la barre des tâches) : on la ferme, son onglet la rouvre telle quelle
    if (c !== "LuSoft") w.minimizedChanged.connect(() => { if (w.minimized) w.closeWindow(); });
    rememberers.set(wid(w), remember);
    callDBus(SVC, OBJ, IFACE, "Shortcut", "winget:" + (c === "LuSoft" ? "-" : c), r => { // le hub se recolle à la barre à chaque lancement, il ne mémorise pas sa place
        const p = String(r || "").split(",").map(Number);
        // taille mémorisée seulement : la place suit toujours la barre (haut sur haut), sinon elle serait désalignée dès qu'on déplace la barre
        const sized = p.length === 4 && p.every(Number.isFinite);
        const sz = sized ? { width: Math.round(Math.min(p[2], area0.width)), height: Math.round(Math.min(p[3], area0.height)) } : { width: Math.min(g.width, area0.width), height: Math.min(g.height, area0.height) };
        if (bar) place(sz); else show(w);
    });
    function place(g) {
    const area = area0, b = rectOf(bar), gap = 4;
    const used = all.filter(x => x !== w && String(x.caption).startsWith("LuSoft") && String(x.caption) !== "LuSoft Roue" && !x.minimized).map(rectOf);
    // barre verticale : fenêtres à côté d'elle, haut aligné, puis à la suite en s'éloignant (côté de l'écran où il y a de la place)
    const dir = b.x + b.width / 2 < area.x + area.width / 2 ? 1 : -1;
    const y = Math.max(area.y, Math.min(b.y, area.y + area.height - g.height));
    let x = dir > 0 ? b.x + b.width + gap : b.x - g.width - gap;
    for (let i = 0; i < 12; i++) {
        const hit = used.find(r => x < r.x + r.width && x + g.width > r.x && y < r.y + r.height && y + g.height > r.y);
        if (!hit) break;
        x = dir > 0 ? hit.x + hit.width + gap : hit.x - g.width - gap;
    }
    x = Math.max(area.x, Math.min(x, area.x + area.width - g.width));
    setGeo(w, { x: Math.round(x), y: Math.round(y), width: Math.round(g.width), height: Math.round(g.height) });
    }
}

// Le hub agrandi (Outils > Stuff) garde le bord collé à la barre au lieu de passer dessous.
function reanchor(w) {
    const t = placed.get(wid(w));
    if (!t || String(w.caption) !== "LuSoft") return;
    const f = w.frameGeometry;
    if (Math.abs(f.width - t.width) < 8 && Math.abs(f.height - t.height) < 8) return;
    const bar = workspace.windowList().filter(isHub).find(x => String(x.caption) === "LuSoft Barre");
    if (!bar) return;
    const b = rectOf(bar), area = workspace.clientArea(KWin.MaximizeArea, bar), gap = 4;
    const w2 = Math.round(Math.min(f.width, area.width)), h2 = Math.round(Math.min(f.height, area.height));
    const right = b.x + b.width / 2 < area.x + area.width / 2;
    const x = right ? b.x + b.width + gap : b.x - gap - w2;
    // un seul réglage, sans la réapplication de setGeo : elle se battrait avec les redimensionnements de la fenêtre (clignotement)
    const r = { x: Math.round(Math.max(area.x, Math.min(x, area.x + area.width - w2))), y: Math.round(Math.max(area.y, Math.min(t.y, area.y + area.height - h2))), width: w2, height: h2 };
    placed.set(wid(w), r);
    w.frameGeometry = r;
}

// Barre déplacée : le hub qui était collé à elle la suit (comme sous Windows) ; s'il a été déplacé à la main, il reste où il est.
function followBar(bar) {
    const b = rectOf(bar), area = workspace.clientArea(KWin.MaximizeArea, bar), gap = 4;
    workspace.windowList().filter(isHub).filter(h => String(h.caption) === "LuSoft").forEach(h => {
        const t = placed.get(wid(h)), f = h.frameGeometry;
        if (!t || Math.abs(f.x - t.x) > 2 || Math.abs(f.y - t.y) > 2) return;
        const w2 = Math.round(f.width), h2 = Math.round(f.height);
        const right = b.x + b.width / 2 < area.x + area.width / 2;
        const x = right ? b.x + b.width + gap : b.x - gap - w2;
        const r = { x: Math.round(Math.max(area.x, Math.min(x, area.x + area.width - w2))), y: Math.round(Math.max(area.y, Math.min(b.y, area.y + area.height - h2))), width: w2, height: h2 };
        placed.set(wid(h), r);
        h.frameGeometry = r;
    });
}

// Vide entre une fenêtre et sa voisine côté barre (négatif : elles se chevauchent) ; null si elles ne sont pas à la même hauteur.
function space(r, n, right) {
    if (r.y >= n.y + n.height || r.y + r.height <= n.y) return null;
    return right ? r.x - n.x - n.width : n.x - r.x - r.width;
}

// Barre cachée ou revenue : les fenêtres collées à elle, et celles collées à ces fenêtres, gardent le même écart avec ce qu'il en reste.
function tuck(on) {
    const hub = workspace.windowList().filter(isHub), bar = hub.find(isBar);
    if (!bar || barAt !== wid(bar) || on === tucked) return;
    const from = rectOf(bar), right = onRight(from, bar), gap = 4;
    tucked = on;
    const to = rectOf(bar), area = workspace.clientArea(KWin.MaximizeArea, bar);
    // opacité 0 : fenêtre en cours de placement, sa géométrie réelle n'est pas encore à jour
    const wins = hub.filter(w => (String(w.caption) === "LuSoft" || String(w.caption).startsWith("LuSoft \u00b7 ")) && !w.minimized && !w.move && !w.resize)
        .map(w => { const f = (w.opacity === 0 && placed.get(wid(w))) || w.frameGeometry; return { w, r: { x: f.x, y: f.y, width: f.width, height: f.height }, dx: null }; });
    const stuck = [{ r: from }];
    for (const n of stuck) for (const e of wins) {
        const s = e.dx === null ? space(e.r, n.r, right) : null;
        if (s === null || s < -2 || s > 8) continue; // agrandie ou en mosaïque, elle passe sous la barre : elle ne bouge pas
        e.dx = n.r === from ? (right ? to.x + to.width + gap : to.x - gap - e.r.width) - e.r.x : n.dx;
        stuck.push(e);
    }
    stuck.slice(1).forEach(e => setGeo(e.w, { x: Math.round(Math.max(area.x, Math.min(e.r.x + e.dx, area.x + area.width - e.r.width))), y: e.r.y, width: e.r.width, height: e.r.height }));
    lineOnTop();
}
// Le bord invisible (redimensionnement) d'une fenêtre collée recouvre la ligne : la ligne reste au-dessus, sinon la barre ne revient plus.
function lineOnTop() {
    const hub = workspace.windowList().filter(isHub), bar = hub.find(isBar);
    if (tucked && bar && hub.some(w => w.stackingOrder > bar.stackingOrder)) workspace.raiseWindow(bar);
}
const readTuck = () => callDBus(SVC, OBJ, IFACE, "Shortcut", "winget:barHidden", r => tuck(String(r) === "1"));

// Fenêtre lâchée contre le bord de l'écran pendant que la barre est cachée : elle couvrirait la ligne qui ramène la barre, on la colle à côté.
function clearLine(w) {
    const bar = workspace.windowList().filter(isHub).find(isBar);
    if (!tucked || !bar || w.tile) return;
    const b = rectOf(bar), f = w.frameGeometry, right = onRight(b, bar), s = space(f, b, right);
    if (s === null || s >= 0 || s < -LINE || f.width >= workspace.clientArea(KWin.MaximizeArea, bar).width) return;
    setGeo(w, { x: Math.round(right ? f.x + 4 - s : f.x - 4 + s), y: f.y, width: f.width, height: f.height });
}

function decorate(w, fresh) {
    if (!isHub(w)) return;
    try { w.skipsCloseAnimation = true; } catch (e) {} // fermeture instantanée (hub, fenêtres d'onglet, barre, roue)
    if (fresh) {
        w.opacity = 0;
        // filet de sécurité : jamais invisible plus d'une seconde, même si le placement échoue
        const again = n => callDBus(SVC, OBJ, IFACE, "Shortcut", "wait", () => { if (n > 0) again(n - 1); else show(w); });
        again(6);
    }
    dock(w);
    w.stackingOrderChanged.connect(lineOnTop);
    w.frameGeometryChanged.connect(() => { dock(w); reanchor(w); });
    const apply = () => {
        const c = String(w.caption);
        if (c.startsWith("LuSoft \u00b7 ")) { w.skipTaskbar = true; w.skipPager = true; callDBus(SVC, OBJ, IFACE, "Shortcut", "winget:barTop", r => { w.keepAbove = String(r) !== "0"; }); return; } // fenêtres d'onglet : ouvertes et fermées depuis la barre flottante
        if (c === "LuSoft Appairage") { w.keepAbove = true; show(w); workspace.activeWindow = w; return; } // code à lire à côté du stream
        if (c && c !== "LuSoft" && c !== "LuSoft Barre" && c !== "LuSoft Roue") { show(w); return; } // autre fenêtre du hub : rien à placer
        if (c !== "LuSoft Barre" && c !== "LuSoft Roue") return;
        w.keepAbove = c === "LuSoft Roue"; w.skipTaskbar = true; w.skipSwitcher = true; w.skipPager = true;
        if (c === "LuSoft Barre") callDBus(SVC, OBJ, IFACE, "Shortcut", "winget:barTop", r => { w.keepAbove = String(r) !== "0"; }); // option « Barre toujours au premier plan »
        if (c === "LuSoft Barre" && !docked.has(wid(w))) {
            docked.add(wid(w));
            // position mémorisée par le hub, puis mémorisation à chaque déplacement fini
            callDBus(SVC, OBJ, IFACE, "Shortcut", "barget", r => {
                const p = String(r || "").split(",");
                if (p.length === 2) { const g = w.frameGeometry; setGeo(w, { x: +p[0], y: +p[1], width: Math.round(g.width), height: Math.round(g.height) }); }
                else show(w);
                barAt = wid(w);
                workspace.windowList().filter(isHub).forEach(dock); // le hub attendait la barre
                readTuck(); // barre réaffichée : les fenêtres restées au bord lui font la place
            });
            if (w.tileChanged) w.tileChanged.connect(() => { if (w.tile) w.tile = null; }); // pas de pavage (Maj pendant le glissement)
            w.interactiveMoveResizeFinished.connect(() => { const g = w.frameGeometry; placed.set(wid(w), { x: Math.round(g.x), y: Math.round(g.y), width: Math.round(g.width), height: Math.round(g.height) }); callDBus(SVC, OBJ, IFACE, "Shortcut", "barpos:" + Math.round(g.x) + "," + Math.round(g.y)); followBar(w); });
        }
        if (c === "LuSoft Roue") {
            const p = workspace.cursorPos, g = w.frameGeometry;
            w.frameGeometry = { x: Math.round(p.x - g.width / 2), y: Math.round(p.y - g.height / 2), width: g.width, height: g.height };
            show(w);
        }
    };
    apply();
    w.captionChanged.connect(() => { apply(); dock(w); });
}

const watched = new Set();
function watch(w) {
    if (!isGame(w) || watched.has(wid(w))) return;
    watched.add(wid(w));
    w.captionChanged.connect(push);
}

let lastGame = true; // force le premier envoi
workspace.windowActivated.connect(w => {
    const d = isGame(w);
    if (d || lastGame) push(); // navigateur -> Discord : rien ne change pour le hub
    lastGame = d;
});
workspace.windowAdded.connect(w => { watch(w); decorate(w, true); if (isGame(w)) push(); });
workspace.windowRemoved.connect(w => { placed.delete(wid(w)); if (isGame(w)) { watched.delete(wid(w)); push(); } });
workspace.windowList().forEach(w => { watch(w); decorate(w); });

// Seul le raccourci interne reste ici : les vrais raccourcis (Meta+F1..F5) sont enregistrés par le hub
// sous son propre composant « LuSoft » (Configuration du système → Raccourcis).
registerShortcut("LuSoft-top", "LuSoft : (interne) premier plan de la barre", "", () => callDBus(SVC, OBJ, IFACE, "Shortcut", "winget:barTop", r => {
    workspace.windowList().filter(w => { const c = String(w.caption); return c === "LuSoft Barre" || c.startsWith("LuSoft \u00b7 "); }).forEach(w => { w.keepAbove = String(r) !== "0"; callDBus(SVC, OBJ, IFACE, "Shortcut", "dbg:top " + w.caption + " r=" + r + " above=" + w.keepAbove, () => {}); });
}));
registerShortcut("LuSoft-tuck", "LuSoft : (interne) barre cachée ou revenue", "", readTuck);
registerShortcut("LuSoft-activate", "LuSoft : (interne) activer la fenêtre demandée", "", () => callDBus(SVC, OBJ, IFACE, "Shortcut", "activate", activate));

push();
