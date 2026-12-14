// LuSoft (Linux) : script KWin chargé par le hub.
// Il liste les fenêtres Dofus, active celle qu'on lui indique et relaie les raccourcis. Rien n'est envoyé au jeu.
const SVC = "org.lusoft.Hub", OBJ = "/org/lusoft/Hub", IFACE = "org.lusoft.Hub";
const cls = w => (w && w.resourceClass ? String(w.resourceClass) : "").toLowerCase();
const isDofus = w => cls(w).startsWith("dofus.x64");
const isHub = w => cls(w) === "org.lusoft.hub";
const wid = w => String(w.internalId);

function push() {
    const wins = workspace.windowList().filter(isDofus).map(w => ({ id: wid(w), title: String(w.caption), pid: w.pid }));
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
function decorate(w) {
    if (!isHub(w)) return;
    const apply = () => {
        const c = String(w.caption);
        if (c !== "LuSoft Barre" && c !== "LuSoft Roue") return;
        w.keepAbove = true; w.skipTaskbar = true; w.skipSwitcher = true; w.skipPager = true;
        if (c === "LuSoft Roue") {
            const p = workspace.cursorPos, g = w.frameGeometry;
            w.frameGeometry = { x: Math.round(p.x - g.width / 2), y: Math.round(p.y - g.height / 2), width: g.width, height: g.height };
        }
    };
    apply();
    w.captionChanged.connect(apply);
}

const watched = new Set();
function watch(w) {
    if (!isDofus(w) || watched.has(wid(w))) return;
    watched.add(wid(w));
    w.captionChanged.connect(push);
}

let lastDofus = true; // force le premier envoi
workspace.windowActivated.connect(w => {
    const d = isDofus(w);
    if (d || lastDofus) push(); // navigateur -> Discord : rien ne change pour le hub
    lastDofus = d;
});
workspace.windowAdded.connect(w => { watch(w); decorate(w); if (isDofus(w)) push(); });
workspace.windowRemoved.connect(w => { if (isDofus(w)) { watched.delete(wid(w)); push(); } });
workspace.windowList().forEach(w => { watch(w); decorate(w); });

// Seul le raccourci interne reste ici : les vrais raccourcis (Meta+F1..F5) sont enregistrés par le hub
// sous son propre composant « LuSoft » (Configuration du système → Raccourcis).
registerShortcut("LuSoft-activate", "LuSoft : (interne) activer la fenêtre demandée", "", () => callDBus(SVC, OBJ, IFACE, "Shortcut", "activate", activate));

push();
