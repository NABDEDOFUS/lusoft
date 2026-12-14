// Linux : onglets de guides ouverts façon Ganymède, injectés par-dessus la page amont (guides.html reste intacte).
(function(){
  const ICONS=window.__gIcons={{GUIDE_ICONS}};
  let dragged=false;
  const tabs=[...{{GUIDE_TABS}}]; // {id,name,step,max,img} : repris du dernier lancement
  const bar=document.createElement("div"); bar.id="gtabs";
  const css=document.createElement("style");
  css.textContent=`#gtabs{display:flex;align-items:center;gap:6px;padding:6px 10px;background:var(--head);border-bottom:1px solid var(--border);overflow-x:auto;scrollbar-width:none}
#gtabs::-webkit-scrollbar{display:none}
#gtabs .gt{position:relative;flex:none;width:38px;height:38px;border-radius:50%;border:2px solid transparent;display:flex;align-items:center;justify-content:center;font:700 13px var(--display,sans-serif);color:#fff;cursor:pointer;opacity:.75;touch-action:none;user-select:none}
#gtabs .gt:hover{opacity:1}#gtabs .gt.on{opacity:1;border-color:var(--gold);box-shadow:0 0 0 2px var(--accsh,transparent)}
#gtabs .gt img{position:absolute;inset:3px;width:calc(100% - 6px);height:calc(100% - 6px);object-fit:contain;border-radius:50%}
#gtabs .gt i{position:absolute;left:4px;right:4px;bottom:-5px;height:3px;border-radius:2px;background:var(--bdark);overflow:hidden}
#gtabs .gt i b{display:block;height:100%;background:var(--green)}
#gtabs .gt u{position:absolute;top:-4px;right:-4px;width:16px;height:16px;border-radius:50%;background:var(--card);color:var(--text);border:1px solid var(--border);font:12px/14px sans-serif;text-align:center;text-decoration:none;display:none}
#gtabs .gt:hover u{display:block}
#gtabs .hm,#gtabs .pl{flex:none;width:34px;height:34px;border-radius:8px;border:0;background:none;color:var(--sub);cursor:pointer;display:flex;align-items:center;justify-content:center}
#gtabs .hm:hover,#gtabs .pl:hover{background:var(--hover);color:var(--text)}#gtabs .hm.on{color:var(--gold)}
#gtabs .gt.drag{z-index:5;opacity:.9;transition:none;pointer-events:none}#gtabs .gt.drag u{display:none!important}
#gtabs{position:relative}#gtabs .gind{position:absolute;top:6px;bottom:6px;width:3px;border-radius:2px;background:var(--gold);pointer-events:none}
#gtabs .gt img{pointer-events:none;-webkit-user-drag:none}
#gtabs .sep{flex:none;width:1px;height:22px;background:var(--border)}`;
  document.head.appendChild(css);
  // profil actif : à droite de la rangée d'icônes (hors de la zone qui défile, donc jamais recouvert)
  const wrap=document.createElement("div"); wrap.id="gwrap"; const prof=document.createElement("button"); prof.id="gprof";
  prof.innerHTML='<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="8" r="4"/><path d="M4 21c0-4.4 3.6-7 8-7s8 2.6 8 7"/></svg>';
  prof.onclick=()=>send({t:"accounts"}); wrap.append(bar,prof);
  const gcss=document.createElement("style");
  gcss.textContent="#gwrap{display:flex;align-items:center;background:var(--head);border-bottom:1px solid var(--border)}#gwrap #gtabs{flex:1;min-width:0;border-bottom:0}#gprof{flex:none;width:34px;height:34px;margin:0 8px 0 2px;border:0;border-radius:8px;background:none;color:var(--sub);cursor:pointer;display:flex;align-items:center;justify-content:center}#gprof:hover{background:var(--hover);color:var(--text)}.tab.right{display:none}";
  gcss.textContent+=".qline,#qline{display:none!important}"; document.getElementById("qline").style.setProperty("display","none","important"); // bandeau des quêtes retiré
  document.head.appendChild(gcss);
  const app=document.querySelector(".app"); app.insertBefore(wrap,app.firstChild);
  const color=s=>{let h=0;for(const c of s)h=(h*31+c.charCodeAt(0))%360;return `hsl(${h},45%,40%)`};
  const ini=n=>{const t=n.replace(/\[[^\]]*\]/g,"").trim()||n;const w=t.split(/\s+/).filter(Boolean);return(w.length>1?w[0][0]+w[1][0]:t.slice(0,2)).toUpperCase()};
  const home='<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M3 11l9-8 9 8M5 10v10h14V10"/></svg>';
  const plus='<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>';
  const reading=()=>!document.getElementById("reader").classList.contains("hidden");
  function draw(){
    try{send({t:'gtabs',json:JSON.stringify(tabs)})}catch(e){}
    bar.textContent="";
    prof.classList.toggle("hidden",!state.profile); prof.title="Profil actif : "+state.profile+"\nClic : changer ou créer un profil (onglet Comptes)";
    const h=document.createElement("button"); h.className="hm"+(reading()?"":" on"); h.title="Accueil (liste des guides)"; h.innerHTML=home; h.onclick=()=>showList(); bar.append(h);
    if(tabs.length){const s=document.createElement("div");s.className="sep";bar.append(s)}
    for(const t of tabs){
      const d=document.createElement("div"); d.className="gt"+(reading()&&state.guide&&state.guide.id===t.id?" on":"");
      d.style.background=color(t.name); d.title=t.name; d.textContent=ini(t.name);
      if(t.img){const im=document.createElement('img');im.src=t.img;im.draggable=false;im.onerror=()=>im.remove();d.append(im);d.style.background='var(--card)'}
      d.innerHTML+=`<i><b style="width:${t.max?100*t.step/t.max:0}%"></b></i>`;
      const x=document.createElement("u"); x.textContent="×"; x.title="Fermer";
      x.onclick=e=>{e.stopPropagation();const was=reading()&&state.guide&&state.guide.id===t.id;tabs.splice(tabs.indexOf(t),1);if(was)showList();else draw()};
      d.append(x);
      d.onpointerdown=e=>{
        if(e.button!==0||e.target.tagName==="U")return;
        e.preventDefault();
        const sx=e.clientX; let moved=false, to=tabs.indexOf(t);
        const ind=document.createElement("div"); ind.className="gind"; ind.style.display="none"; bar.append(ind);
        const others=[...bar.querySelectorAll(".gt")].filter(x=>x!==d);
        const place=()=>{ // barre verticale à l'endroit où l'icône sera posée
          const r=d.getBoundingClientRect(), c=r.left+r.width/2, br=bar.getBoundingClientRect();
          to=others.filter(x=>{const q=x.getBoundingClientRect();return q.left+q.width/2<c}).length;
          const ref=others[to]||null, prev=others[to-1]||null;
          const x=ref?ref.getBoundingClientRect().left-4:prev?prev.getBoundingClientRect().right+4:br.left;
          ind.style.left=(x-br.left+bar.scrollLeft-1)+"px";
        };
        const move=ev=>{
          const dx=ev.clientX-sx;
          if(!moved&&Math.abs(dx)>6){moved=true;d.classList.add("drag");ind.style.display="block"}
          if(moved){d.style.transform=`translateX(${dx}px)`;place()}
        };
        const end=ok=>{
          removeEventListener("pointermove",move); removeEventListener("pointerup",up); removeEventListener("pointercancel",cancel); removeEventListener("keydown",key); removeEventListener("blur",cancel);
          ind.remove();
          if(moved){ if(ok){tabs.splice(tabs.indexOf(t),1);tabs.splice(to,0,t)} }
          else if(ok&&!(reading()&&state.guide&&state.guide.id===t.id)) send({t:"open",id:t.id,step:t.step});
          draw(); // toujours : remet les icônes à plat, même si le relâchement a été perdu
        };
        const up=()=>end(true), cancel=()=>end(false), key=ev=>{if(ev.key==="Escape")end(false)};
        addEventListener("pointermove",move); addEventListener("pointerup",up); addEventListener("pointercancel",cancel); addEventListener("keydown",key); addEventListener("blur",cancel);
      };
      /* l'ouverture se fait au relâchement (voir pointerdown) : preventDefault y supprime le « click » */
      bar.append(d);
    }
    const p=document.createElement("button"); p.className="pl"; p.title="Ouvrir un autre guide"; p.innerHTML=plus; p.onclick=()=>showList(); bar.append(p);
  }

  // ---------- notes d'étape (comme Ganymède) : 📝 dans l'en-tête, encart sous la barre de position, liste des notes du guide ----------
  const NOTES={{GUIDE_NOTES}}; // {profil:{idGuide:{étape:{content,reminder}}}}
  let profile="";
  chrome.webview.addEventListener("message",ev=>{ if(ev.data&&ev.data.t==="init"){profile=ev.data.profile||""; showNote(); setTimeout(()=>{ if(ACTIVE>0&&!state.guide) send({t:"open",id:ACTIVE}); },1200); } });
  const gn=()=>((NOTES[profile]||(NOTES[profile]={}))[state.guide.id]||(NOTES[profile][state.guide.id]={}));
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
  const nav=document.querySelector("#reader .nav"); nav.insertBefore(lb,nav.firstChild); nav.insertBefore(nb,nav.firstChild);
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
    document.getElementById("gnd").onclick=()=>{delete gn()[state.step];saveNotes();modal.classList.add("hidden");showNote()};
    document.getElementById("gns").onclick=()=>{const c=ta.value.trim(); if(c)gn()[state.step]={content:c,reminder:document.getElementById("gnr").checked}; else delete gn()[state.step]; saveNotes();modal.classList.add("hidden");showNote()};
  };
  lb.onclick=()=>{
    const all=Object.entries(gn()).sort((a,b)=>a[0]-b[0]);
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
 .tabs{flex-wrap:wrap}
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
 #reader .rtitle{display:none}
 #reader .rhead .nav{flex:1 1 100%;justify-content:flex-end}
 #reader .place{padding:6px 10px;gap:8px}
 #gtabs{padding:4px 8px}#gtabs .gt{width:30px;height:30px;font-size:11px}#gtabs .hm,#gtabs .pl{width:28px;height:28px}
 #reader .rfoot{padding:8px 10px}
 .step{padding:10px 12px 18px}
}`;
  document.head.appendChild(lcss);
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

  // ---------- barre de progression façon Ganymède : épaisse, verte, « 130/156 » au centre ----------
  const pcss=document.createElement("style");
  pcss.textContent=`#reader .prog .bar{height:22px;border-radius:6px;position:relative;margin-top:0;background:var(--bdark)}
#reader .prog .bar i{background:var(--green)!important;border-radius:6px;transition:width .15s}
#reader .prog .bar span{position:absolute;inset:0;display:flex;align-items:center;justify-content:center;font:600 12px sans-serif;color:#fff;text-shadow:0 1px 2px rgba(0,0,0,.6);pointer-events:none}`;
  document.head.appendChild(pcss);
  const ptxt=document.createElement("span"); document.querySelector("#reader .prog .bar").append(ptxt);
  const pset=()=>{ ptxt.textContent=state.guide?state.step+"/"+state.guide.steps.length:"" };

  // flèches de part et d'autre de la barre ; clic (ou glisser) sur la barre = aller à cette étape
  { const prog=document.querySelector("#reader .prog"), bar=prog.querySelector(".bar");
    prog.parentNode.insertBefore(document.getElementById("prev"),prog);
    prog.parentNode.insertBefore(document.getElementById("next"),prog.nextSibling);
    prog.style.flex="1"; bar.style.cursor="pointer"; bar.style.background="var(--card)";
    const at=e=>{const r=bar.getBoundingClientRect();return Math.max(1,Math.min(state.guide.steps.length,Math.ceil((e.clientX-r.left)/r.width*state.guide.steps.length)))};
    let down=false;
    bar.addEventListener("pointerdown",e=>{ if(!state.guide)return; down=true; bar.setPointerCapture(e.pointerId); goStep(at(e)); });
    bar.addEventListener("pointermove",e=>{ if(!state.guide)return; bar.title="Aller à l'étape "+at(e); if(down){const n=at(e); if(n!==state.step)goStep(n)} });
    bar.addEventListener("pointerup",()=>down=false); bar.addEventListener("pointercancel",()=>down=false);
  }
  const zc=document.createElement('style'); zc.textContent='#step{font-size:var(--gpx,14px)!important}'; document.head.appendChild(zc); // taille du texte des guides (Options)
  // boutons latéraux de la souris : précédent / suivant = étape précédente / suivante
  addEventListener("mouseup",e=>{ if(!state.guide||!reading()||(e.button!==3&&e.button!==4))return; e.preventDefault(); goStep(state.step+(e.button===3?-1:1)); });
  const fc=document.createElement('style'); fc.textContent='html[data-nofoot] #reader .rfoot{display:none}'; document.head.appendChild(fc); // option « boutons Précédente / Suivante en bas »
  const og=window.openGuide, sl=window.showList, gs=window.goStep;
  const live=()=>performance.now()>4000; // les 4 premières secondes = restauration automatique, pas une action de l'utilisateur
  const ACTIVE={{GUIDE_ACTIVE}}; let firstOpen=true; // où on était au dernier lancement
  window.openGuide=function(guide,step,checks,note){
    og.apply(this,arguments);
    if(live()) send({t:"gactive",id:guide.id});
    if(firstOpen && !live()){ firstOpen=false;
      // le code du pote rouvre toujours le 1er guide de « Mes guides » : on corrige vers le guide (ou la liste) du dernier lancement
      if(!ACTIVE) setTimeout(()=>window.showList(),0); else if(ACTIVE!==guide.id) send({t:"open",id:ACTIVE}); }
    let t=tabs.find(t=>t.id===guide.id); if(!t){t={id:guide.id,name:guide.name,step:1,max:0,img:guide.node_image||ICONS[guide.id]||''};tabs.push(t)}
    t.img=guide.node_image||ICONS[guide.id]||t.img; t.max=guide.steps?guide.steps.length:0; t.step=state.step||1; draw();
  };
  window.showList=function(){ sl.apply(this,arguments); if(live()) send({t:"gactive",id:0}); draw(); };
  window.goStep=function(n){
    gs.apply(this,arguments);
    pset(); showNote(); { const r=state.guide&&gn()[state.step]; if(r&&r.reminder&&r.content&&typeof toast==='function') toast('🔔 '+r.content); }
    const t=state.guide&&tabs.find(t=>t.id===state.guide.id); if(t){t.step=state.step;draw()}
  };
  draw();
})();
