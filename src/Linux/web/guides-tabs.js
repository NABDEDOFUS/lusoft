// Linux : onglets de guides ouverts façon Ganymède, injectés par-dessus la page amont (guides.html reste intacte).
(function(){
  const ICONS=window.__gIcons={{GUIDE_ICONS}};
  let dragged=false;
  const tabs=[...{{GUIDE_TABS}}]; // {id,name,step,max,img} : repris du dernier lancement
  const color=s=>{let h=0;for(const c of s)h=(h*31+c.charCodeAt(0))%360;return `hsl(${h},45%,40%)`};
  const ini=n=>{const t=n.replace(/\[[^\]]*\]/g,"").trim()||n;const w=t.split(/\s+/).filter(Boolean);return(w.length>1?w[0][0]+w[1][0]:t.slice(0,2)).toUpperCase()};
  const reading=()=>!document.getElementById("reader").classList.contains("hidden");
  state.open.push(...tabs.map(t=>({id:t.id,name:t.name,step:t.step||1,max:t.max||0,img:t.img||""}))); // onglets du dernier lancement ; la page (partagée avec Windows) les dessine
  { const dt=window.drawTabs; window.drawTabs=function(){ dt.apply(this,arguments); try{send({t:"gtabs",json:JSON.stringify(state.open)})}catch(e){} }; }

  // ---------- notes d'étape (comme Ganymède) : 📝 dans l'en-tête, encart sous la barre de position, liste des notes du guide ----------
  const NOTES={{GUIDE_NOTES}}; // {profil:{idGuide:{étape:{content,reminder}}}}
  chrome.webview.addEventListener("message",ev=>{ if(ev.data&&ev.data.t==="init"){ showNote(); setTimeout(()=>{ if(ACTIVE>0&&!state.guide) send({t:"open",id:ACTIVE}); },1200); } });
  const gn=()=>{ const p=NOTES[state.profile]||(NOTES[state.profile]={}); return p[state.guide.id]||(p[state.guide.id]={}); }; // state.profile : suit le changement de profil
  window.renameNotes=(a,b)=>{ if(a!==b&&NOTES[a]){ NOTES[b]=NOTES[a]; delete NOTES[a]; showNote(); } };
  const saveNotes=()=>send({t:"gnotes",json:JSON.stringify(NOTES)});
  const ncss=document.createElement("style");
  ncss.textContent=`#gnoteView{margin:8px 14px 0;padding:8px 12px;border-radius:12px;background:color-mix(in srgb,#e6b422 12%,var(--card));border:1px solid color-mix(in srgb,#e6b422 45%,transparent);cursor:pointer;white-space:pre-wrap;user-select:text;font-size:13px}
#gnoteView b{color:#e6b422;margin-right:6px}
#gnote.has,#gnote.has svg{color:#e6b422}
#gnm textarea{width:100%;min-height:110px;resize:vertical;box-sizing:border-box;background:var(--input);color:var(--text);border:1px solid var(--border);border-radius:8px;padding:8px;font:13px sans-serif}
#gnm .row{display:flex;gap:8px;align-items:center;margin-top:8px;justify-content:flex-end}
#gnm .dlg{box-shadow:var(--sh)}
#gnm #gnl{display:flex;flex-direction:column;gap:8px;padding:4px}
#gnm .li{padding:8px 12px;border-radius:12px;cursor:pointer;display:flex;gap:10px;background:var(--card);border:1px solid var(--border);box-shadow:var(--shs);transition:transform .1s}
#gnm .li b{flex:none;color:var(--gold)}
#gnm .li:hover{background:var(--hover);transform:translateY(-1px);box-shadow:var(--sh)}
#gnm textarea{box-shadow:var(--shin);border-color:transparent}`;
  document.head.appendChild(ncss);
  const ico=p=>`<svg class="i" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${p}</svg>`;
  const nb=document.createElement("button"); nb.className="wood icon"; nb.id="gnote"; nb.title="Note de cette étape";
  nb.innerHTML=ico('<path d="M5 3h14v12l-6 6H5z"/><path d="M13 21v-6h6"/>');
  const lb=document.createElement("button"); lb.className="wood icon"; lb.id="gnotes"; lb.title="Notes du guide";
  lb.innerHTML=ico('<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>');
  // plus de ligne de titre : notes à droite de la barre de progression, position à sa gauche
  const nx=document.getElementById("next"); nx.after(nb,lb);
  const pv=document.getElementById("prev"); pv.before(document.getElementById("pos"));
  const view=document.createElement("div"); view.id="gnoteView"; view.className="hidden";
  const stepEl=document.getElementById("step"); stepEl.parentNode.insertBefore(view,stepEl);
  const modal=document.createElement("div"); modal.className="modal hidden"; modal.id="gnm"; document.body.append(modal);
  modal.onclick=e=>{ if(e.target===modal) modal.classList.add("hidden") };
  function showNote(){
    if(!state.guide)return;
    const n=gn()[state.step]; const has=!!(n&&n.content&&n.content.trim());
    nb.classList.toggle("has",has); view.classList.toggle("hidden",!has);
    if(has){ view.textContent=""; const b=document.createElement("b"); b.textContent=n.reminder?"🔔 Rappel":"📝 Note"; view.append(b,document.createTextNode(n.content)); }
  }
  view.onclick=()=>nb.click();
  nb.onclick=()=>{
    const n=gn()[state.step]||{content:"",reminder:false};
    modal.innerHTML=`<div class="dlg"><h3>Note · étape ${state.step}</h3><textarea id="gnt"></textarea>
<div class="row" style="justify-content:flex-start"><label><input type="checkbox" id="gnr"> Rappel à l'arrivée sur cette étape</label></div>
<div class="row"><button class="wood" id="gnx">Annuler</button><button class="wood" id="gnd">Supprimer</button><button class="wood gold" id="gns">Enregistrer</button></div></div>`;
    modal.classList.remove("hidden"); const ta=document.getElementById("gnt"); ta.value=n.content||""; document.getElementById("gnr").checked=!!n.reminder; ta.focus();
    document.getElementById("gnx").onclick=()=>modal.classList.add("hidden");
    // supprimée = gardée vide : absente, l'import de Ganymède la remettrait au prochain lancement
    const put=c=>{gn()[state.step]={content:c,reminder:document.getElementById("gnr").checked};saveNotes();modal.classList.add("hidden");showNote()};
    document.getElementById("gnd").onclick=()=>put("");
    document.getElementById("gns").onclick=()=>put(ta.value.trim());
  };
  lb.onclick=()=>{
    const all=Object.entries(gn()).filter(([,n])=>n.content).sort((a,b)=>a[0]-b[0]);
    modal.innerHTML=`<div class="dlg"><h3>Notes du guide</h3><div id="gnl" style="max-height:50vh;overflow:auto"></div><div class="row"><button class="wood" id="gnx">Fermer</button></div></div>`;
    const box=document.getElementById("gnl");
    if(!all.length) box.textContent="Aucune note pour ce guide.";
    for(const [st,n] of all){ const li=document.createElement("div"); li.className="li"; const b=document.createElement("b"); b.textContent=(n.reminder?"🔔 ":"")+"Étape "+st; const t=document.createElement("span"); t.textContent=n.content; li.append(b,t); li.onclick=()=>{modal.classList.add("hidden");goStep(+st)}; box.append(li); }
    modal.classList.remove("hidden"); document.getElementById("gnx").onclick=()=>modal.classList.add("hidden");
  };

  // ---------- icônes dans les listes de guides (webRow, mineRow, doneRow de la page) ----------
  const lcss=document.createElement("style");
  lcss.textContent=`.gi{flex:none;width:38px;height:38px;border-radius:50%;display:flex;align-items:center;justify-content:center;font:700 13px var(--display,sans-serif);color:#fff;position:relative;overflow:hidden}
.gi img{position:absolute;inset:0;width:100%;height:100%;object-fit:contain;background:var(--card)}
.g.done .gi{width:26px;height:26px;font-size:10px}
@media (max-width:560px){
 .g{flex-wrap:wrap;row-gap:8px}
 .g .main{flex:1 1 calc(100% - 60px);min-width:0}
 .g .name{white-space:normal;overflow:visible;text-overflow:clip}
 .g .acts{flex:1 1 100%;display:flex;justify-content:flex-end}
 .g.done{flex-wrap:nowrap}.g.done .name{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
}
/* fenêtre étroite : on allège (titre masqué, il reste dans l'onglet) */
@media (max-width:460px){
 .head{padding:6px 8px;gap:4px}
 .tab{font-size:11.5px;letter-spacing:0;padding:4px 7px}
 .list{padding:8px 8px 12px}
 .tools{flex-wrap:wrap;gap:4px 8px}.tools input{min-width:0;flex:1 1 100%}
 .g{padding:8px 10px;gap:8px;border-radius:14px}.g .name{font-size:14.5px}
 .gi{width:32px;height:32px;font-size:12px}
 #reader .rhead{flex-wrap:wrap;gap:6px;padding:8px 10px}
 #reader .rhead .nav{flex:1 1 100%;justify-content:flex-end}
 #reader .place{padding:6px 10px;gap:8px}
 #reader .rfoot{padding:8px 10px}
 .step{padding:10px 12px 18px}
}`;
  document.head.appendChild(lcss);
  { const c=document.createElement("style"); c.textContent=`#reader .step,#gnoteView,#gnm textarea{font-family:Lexend,sans-serif}
#gnm .dlg{width:min(420px,calc(100% - 16px));box-sizing:border-box;padding:14px}
#gnm .row{flex-wrap:wrap;gap:6px}
#gnm .dlg input[type=checkbox]{width:auto}
#gnm .row .wood{flex:1 1 auto}`; document.head.appendChild(c); }
  { const c=document.createElement("style"); c.textContent=`#reader .rhead{display:none}
#reader .place{padding:2px 8px;gap:4px;min-height:0}
#reader .place .wood.icon{width:24px;height:24px;border-radius:8px}
#reader .place #progTrack{height:14px}
#reader .place #progTrack span{font-size:10.5px}`; document.head.appendChild(c); }
  { const pc=document.createElement('style'); pc.textContent='.pos{padding:3px 10px 6px}'; document.head.appendChild(pc); } // police de repli Linux : le texte sortait 1,5 px trop bas dans la pastille
  function chip(g){
    const d=document.createElement("div"); d.className="gi"; d.style.background=color(g.name); d.textContent=ini(g.name);
    const u=g.node_image||ICONS[g.id];
    if(u){const im=document.createElement("img");im.src=u;im.draggable=false;im.onerror=()=>im.remove();d.append(im)}
    return d;
  }
  for(const fn of ["webRow","mineRow","doneRow"]){
    const orig=window[fn]; if(!orig)continue;
    window[fn]=function(g){ const r=orig.apply(this,arguments); r.insertBefore(chip(g),r.firstChild); return r; };
  }

  // boutons latéraux de la souris : précédent / suivant = étape précédente / suivante
  addEventListener("mouseup",e=>{ if(!state.guide||!reading()||(e.button!==3&&e.button!==4))return; e.preventDefault(); goStep(state.step+(e.button===3?-1:1)); });
  const fc=document.createElement('style'); fc.textContent='html[data-nofoot] #reader .rfoot{display:none}'; document.head.appendChild(fc); // option « boutons Précédente / Suivante en bas »
  const og=window.openGuide, sl=window.showList, gs=window.goStep;
  const live=()=>performance.now()>4000; // la page affiche d'elle-même la liste à son ouverture : ce n'est pas l'utilisateur qui quitte son guide
  const ACTIVE={{GUIDE_ACTIVE}}; // où on était au dernier lancement
  window.openGuide=function(guide,step,checks,note){
    og.apply(this,arguments);
    send({t:"gactive",id:guide.id});
    const o=state.open.find(t=>t.id===guide.id); if(o&&!o.img){ o.img=ICONS[guide.id]||""; drawTabs(); }
  };
  window.showList=function(){ sl.apply(this,arguments); if(live()) send({t:"gactive",id:0}); };
  window.goStep=function(n){
    gs.apply(this,arguments);
    if(state.dragging) return; // glisser sur la barre : notes et enregistrement au relâchement
    showNote(); { const r=state.guide&&gn()[state.step]; if(r&&r.reminder&&r.content&&typeof toast==='function') toast('🔔 '+r.content); }
  };
  drawTabs();
})();
