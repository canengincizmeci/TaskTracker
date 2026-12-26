import {
  lazy, Suspense, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type KeyboardEvent,
} from "react";
import {createPortal} from "react-dom";
import { ArrowLeft,ArrowRight,Check,ChevronRight,Clock3,Eye,FastForward,Layers,Lock,LockOpen,
  ListPlus,Pause,Play,RotateCcw,Waypoints,X,Route,Undo2,ListOrdered } from "lucide-react";
import {useLocale} from "../../i18n/localeContext";
import {formatDate} from "../../i18n/format";
import {useUiText} from "../../i18n/uiText";
import {focusPlanLimit,type useTaskFocus} from "../../components/focusSession";
import {dayString,type Deadline} from "./engine/horizon";
import {candidates,colors,compareRoutes,related,modes,stopX,streamY,transfers} from "./engine/routes";
import {NexusErrorBoundary} from "./webglSupport";
import {useRouteTrace} from "./useRouteTrace";
import "../../styles/route-lab.css";

const Sky=lazy(()=>import("./RouteSky"));
const en={
  mix:"Draw your own",cancel:"Exit drawing",trace:"Drag through planets across any route, or tap them in order. Tap again to remove.",
  undo:"Undo last stop",inspect:"Show full route",same:"Also on",drawn:"Custom route",
  heading:"Same time, different routes",guide:"Choose a route. Lock a planet to put it first on every route, or swap it for another task.",
  due:"Due first",related:"Stay together",review:"Reviews first",
  how:["Horizon order, with urgent work first.","Keep tasks with the same parent or category together.","Start with reviews, then revisions and other work."],
  min:"min",count:"Blocks",length:"Minutes each",eligible:"available",add:"Add route",swap:"Swap",pin:"Lock first",unpin:"Unlock",
  late:"Late",turns:"Context changes",reviews:"Reviews",reset:"Reset",keys:"Use ↑ ↓ for routes and ← → for tasks.",
  free:"Open slots",restore:"Bring back swapped tasks",none:"No more actions in this selection.",allSame:"These choices lead to the same sequence.",
  stale:"The results are updating. Wait for the current set before adding this route.",revisit:"Swap the highlighted task",method:"Order",
  tip:"Locked tasks lead in the order you picked them. Swap only affects this preview.",
};
const tr:typeof en={
  mix:"Kendin çiz",cancel:"Çizimden çık",trace:"Gezegenleri rotalar arasında sürükleyerek veya sırayla dokunarak seçin. Kaldırmak için tekrar dokunun.",
  undo:"Son durağı geri al",inspect:"Rotanın tamamını göster",same:"Diğer rotalar",drawn:"Özel rota",
  heading:"Aynı süre, farklı rotalar",guide:"Bir rota seçin. Tüm rotaların başına almak için bir gezegeni kilitleyin veya görevi başka bir görevle değiştirin.",
  due:"Önce acil",related:"Birlikte çalış",review:"Önce incele",
  how:["Ufuk sırası, önce acil işler.","Aynı üst göreve veya kategoriye ait işleri bir araya getirir.","Önce incelemeler, sonra düzeltmeler ve diğer işler."],
  min:"dk",count:"Blok",length:"Blok süresi",eligible:"uygun",add:"Rotayı ekle",swap:"Değiştir",pin:"Başa kilitle",unpin:"Kilidi aç",
  late:"Geciken",turns:"Konu değişimi",reviews:"İnceleme",reset:"Sıfırla",keys:"Rota seçimi ↑ ↓, görevler ← →.",
  free:"Boş yer",restore:"Değiştirilen görevleri geri getir",none:"Bu seçimde yapılacak başka iş yok.",allSame:"Bu seçenekler aynı sırayı veriyor.",
  stale:"Sonuçlar güncelleniyor. Rotayı eklemeden önce güncel sonuçları bekleyin.",revisit:"Seçili görevi değiştir",method:"Sıra",
  tip:"Kilitli işler seçim sıranıza göre öne gelir. Değişiklikler yalnızca bu önizlemeyi etkiler.",
};
const icons=[Clock3,Layers,Eye];
type Props={
  rows:Deadline[];today:number;label:string;minutes:number;paused:boolean;close:()=>void;
  fallback:boolean;focus:NonNullable<ReturnType<typeof useTaskFocus>>;pending?:boolean;
};

export default function RouteLab({rows,today,label,minutes,paused,close,fallback,focus,pending}:Props) {
  const {language}=useLocale(),ui=useUiText();
  const t=language==="tr"?tr:en;
  const ref=useRef<HTMLDialogElement>(null);
  const [lane,choose]=useState(0);
  const [slot,look]=useState(0);
  const [count,resize]=useState(3);
  const [duration,setDuration]=useState(minutes);
  const [pins,pin]=useState<string[]>([]);
  const [skip,skipTasks]=useState<string[]>([]);
  const [failed,fail]=useState(false);
  const [still,pause]=useState(paused);
  const pool=useMemo(()=>candidates(rows,focus.plan),[rows,focus.plan]);
  const free=focusPlanLimit-focus.plan.length;
  const allowed=Math.min(5,pool.length,free);
  const max=Math.min(allowed,count);
  const routes=useMemo(()=>compareRoutes(pool,max,pins,skip),[pool,max,pins,skip]);
  const {drawing,trace,handlers,visit,change,undo}=useRouteTrace(routes);
  const path=routes[lane];
  const itinerary=drawing ? trace.map(hit=>hit.stop) : path;
  const index=Math.max(0,Math.min(path.length-1,slot));
  const tone=drawing?"#ffcf91":colors[lane];
  const available=pool.filter(s=>!skip.includes(s.path)).length;
  const same=routes.every(r=>r.every((n,i)=>path[i].path===n.path));
  const locked=path.filter(n=>pins.includes(n.path)).length;
  const webgl=!fallback && !failed;
  const reset=()=>{skipTasks([]);pin([]);look(0);};
  useLayoutEffect(()=>{
    const dialog=ref.current!;
    dialog.showModal();
    return ()=>dialog.close();
  },[]);
  const inspect=(row:number,col:number)=>{
    choose(row);look(col);
    ref.current?.querySelector<HTMLButtonElement>(`[data-stop="${row}-${col}"]`)?.focus({preventScroll:true});
  };
  const key=(e:KeyboardEvent,row:number,col:number)=>{
    if(e.altKey||e.metaKey||e.ctrlKey)return;
    const next=e.key==="ArrowLeft"?Math.max(0,col-1):e.key==="ArrowRight"?Math.min(path.length-1,col+1):e.key==="Home"?0:e.key==="End"?path.length-1:col;
    const line=e.key==="ArrowUp"?(row+2)%3:e.key==="ArrowDown"?(row+1)%3:row;
    if(next!==col||line!==row){e.preventDefault();inspect(line,next);}
  };
  const lock=(id:string)=>{
    const unlock=pins.includes(id);
    if(!unlock)look(locked);
    pin(unlock?pins.filter(p=>p!==id):[...pins,id]);
  };
  const details=(n:typeof path[number])=>[n.day==null ? ui("horizon.undated"): n.day===today ? ui("horizon.today"):
    formatDate(dayString(n.day),{month:"short",day:"numeric"},language),n.task.category,ui(`priority.${n.task.priority}`)].filter(Boolean).join(" · ");
  const preview=path[index];
  const matches=modes.filter((_,i)=>i!==lane&&routes[i].some(n=>n.path===preview?.path));
  const staticSky=<svg className="rl-static" viewBox="0 0 1000 400" preserveAspectRatio="none" aria-hidden="true">
    {colors.map((color,j)=><path key={color} fill="none" stroke={color} strokeWidth="2"
      opacity={j===lane?1:.45} d={Array.from({length:110},(_,i)=>{const x=.09+i*.0084;return (i?"L":"M")+x*1000+" "+streamY(j,x)*400;}).join(" ")}/>)}
    {transfers(routes,preview?.path,drawing?trace:undefined).map(({from,to,a,b},i)=>
      <path key={i} fill="none" strokeWidth={drawing?3:1.5} strokeDasharray={drawing?undefined:"5 5"} stroke={drawing?"#ffbc6b":"#daf0ff"}
        d={`M${from.x*1000} ${from.y*400}C${a.x*1000} ${a.y*400} ${b.x*1000} ${b.y*400} ${to.x*1000} ${to.y*400}`}/>)}
  </svg>;
  return createPortal(<dialog ref={ref} className="rl" aria-label={ui("horizon.lab")} onCancel={e=>{e.preventDefault();close();}}
    onKeyDown={e=>{
      e.stopPropagation();
      if(drawing && e.key==="Backspace"){e.preventDefault();undo();}
      if(drawing && e.key==="Escape"){e.preventDefault();change();}
    }} style={{"--route":tone} as CSSProperties}>
    <div className="rl-frame">
      <header><button type="button" className="rl-back" onClick={close}><ArrowLeft size={16}/>{ui("horizon.name")}</button>
        <span><Waypoints size={18}/>{ui("horizon.lab")}</span>
        <div className="rl-head-tools">
          {webgl && <button type="button" aria-label={ui(still?"atlas.play":"atlas.pause")} onClick={()=>pause(!still)}>
            {still?<Play size={15}/>:<Pause size={15}/>}</button>}
          <button type="button" aria-label={ui("common.closeDialog")} onClick={close}><X size={18}/></button>
        </div>
      </header>
      <div className="rl-title"><div><h2>{t.heading}</h2>
        <span>{label} · {pool.length} {t.eligible} · {t.free} {free}</span></div>
        <div className="rl-settings">
          <label>{t.count}<select disabled={drawing} value={max} onChange={e=>resize(Number(e.target.value))}>
            {Array.from({length:allowed},(_,i)=><option key={i} disabled={i+1<locked}>{i+1}</option>)}
          </select></label>
          <label>{t.length}<select value={duration} onChange={e=>setDuration(Number(e.target.value))}>
            {[10,15,20,25,30,40,45,60].map(n=><option key={n} value={n}>{n} {t.min}</option>)}
          </select></label>
          <strong>{itinerary.length*duration} {t.min}</strong>
        </div>
      </div>
      {path.length ? <>
        <div className="rl-picks">
          {modes.map((mode,i)=>{
            const Icon=icons[i];
            return <button key={mode} type="button" aria-pressed={!drawing&&i===lane} style={{"--ink":colors[i]} as CSSProperties}
              onClick={()=>choose(i)} title={t.how[i]}>
              <Icon size={16}/>{t[mode]}{i===lane && !drawing && <Check size={15}/>}
            </button>;
          })}
          <button type="button" className="rl-mix" aria-pressed={drawing} onClick={change}>
            <Route size={16}/>{drawing?t.cancel:t.mix}
          </button>
        </div>
        <div className="rl-scene" data-count={path.length} data-drawing={drawing} {...handlers}>
          {webgl?<NexusErrorBoundary fallback={staticSky}><Suspense fallback={staticSky}>
            <Sky routes={routes} lane={lane} index={index} pins={pins} still={still} fail={fail} trace={trace} drawing={drawing}/>
          </Suspense></NexusErrorBoundary>:staticSky}
          {routes.map((line,row)=><div className="rl-line" style={{"--ink":colors[row]} as CSSProperties} key={row}
            role="group" aria-label={t[modes[row]]} data-chosen={row===lane}>
            <button className="rl-branch" type="button" style={{top:(streamY(row,.247)*100)+"%"}} onClick={()=>choose(row)}
              aria-label={t[modes[row]]} aria-pressed={row===lane}>{row+1}</button>
            {line.map((node,col)=>{
              const x=stopX(col,line.length);
              const chosen=trace.findIndex(p=>p.row===row&&p.col===col);
              const active=drawing ? chosen>=0 : row===lane && col===index;
              const shared=!drawing&&row!==lane&&node.path===preview.path;
              return <button key={node.path} type="button" className="rl-world" data-stop={row+"-"+col}
                title={node.title+" · "+details(node)} aria-label={node.title+" · "+t[modes[row]]} aria-pressed={active}
                data-locked={!drawing&&pins.includes(node.path)} data-match={shared} tabIndex={row===lane&&col===index?0:-1}
                onClick={e=>{choose(row);look(col);if(drawing&&!e.detail)visit(row,node.path,true);}} onKeyDown={e=>key(e,row,col)}
                style={{left:x*100+"%",top:streamY(row,x)*100+"%",width:70/line.length+"%"}}>
                <span>{drawing?(chosen<0?"+":chosen+1):pins.includes(node.path)?<Lock size={12}/>:col+1}</span>
                <strong>{node.title}</strong>
              </button>;
            })}
          </div>)}
        </div>
        {drawing ? <div className="rl-readout rl-trace">
          <div aria-live="polite"><b>{trace.length}/{path.length}</b>
            <div><strong>{trace.at(-1)?.stop.title ?? t.drawn}</strong><small>{t.trace}</small></div></div>
          <button type="button" aria-label={t.undo} title={t.undo+" · Backspace"} disabled={!trace.length} onClick={undo}><Undo2 size={16}/></button>
        </div> : <div className="rl-readout">
          <div aria-live="polite"><b>{index+1}</b><div><strong>{preview.title}</strong><small>{details(preview)}
          {!!matches.length && <span> · {t.same} {matches.map(m=>t[m]).join(", ")}</span>}</small></div></div>
          <div className="rl-actions">
            <button type="button" className="rl-lock" aria-pressed={pins.includes(preview.path)} onClick={()=>lock(preview.path)}>
              {pins.includes(preview.path)?<><Lock size={15}/>{t.unpin}</>:<><LockOpen size={15}/>{t.pin}</>}</button>
            <button type="button" className="rl-swap" disabled={available<=path.length || pins.includes(preview.path)}
              title={t.revisit} onClick={()=>skipTasks([...skip,preview.path])}><FastForward size={15}/>{t.swap}</button>
            <button type="button" aria-label={t.reset} title={t.restore} disabled={!pins.length&&!skip.length} onClick={reset}><RotateCcw size={15}/></button>
          </div>
        </div>}
        {itinerary.length>0 && <details className="rl-list">
          <summary><ListOrdered size={15}/>{t.inspect} · {itinerary.length}</summary>
          {itinerary.map((s,i)=><button type="button" key={s.path}
            onClick={()=>drawing ? visit(trace[i].row,s.path,true):inspect(lane,i)}>
            <b>{i+1}</b><strong>{s.title}</strong><small>{details(s)}</small>{drawing?<X size={14}/>:<ChevronRight size={14}/>}
          </button>)}
        </details>}
        <div className="rl-stats">
          <p>{drawing?t.drawn:t.how[lane]} {!drawing && same && t.allSame}</p>
          <div>{t.late} <b>{itinerary.filter(s=>s.day!=null&&s.day<today).length}</b></div>
          <div>{t.turns} <b>{itinerary.filter((s,i)=>i>0&&!related(s,itinerary[i-1])).length}</b></div>
          <div>{t.reviews} <b>{itinerary.filter(s=>s.task.nextAction==="Review").length}</b></div>
        </div>
        <footer><div>{pending?t.stale:drawing?t.keys:pins.length||skip.length?t.tip:t.guide}{!drawing && <small>{t.keys}</small>}</div>
          <button type="button" className="rl-commit" disabled={pending||!itinerary.length}
            onClick={()=>{focus.addToPlan(itinerary.map(({title,path})=>({title,path})),duration);close();focus.openPlan();}}>
            <ListPlus size={18}/>{t.add} · {itinerary.length}<ChevronRight size={17}/></button>
        </footer>
      </>:<div className="rl-readout"><p>{pending?t.stale:t.none}</p>
        <button type="button" onClick={reset}>{t.reset}</button>
        <button type="button" onClick={close}>{ui("horizon.name")}<ArrowRight size={14}/></button></div>}
    </div>
  </dialog>,document.body);
}
