import {lazy,Suspense,useLayoutEffect,useMemo,useRef,useState,type KeyboardEvent} from "react";
import {Link} from "react-router-dom";
import {ArrowUpRight,Check,ChevronDown,ChevronLeft,ChevronRight,ChevronsRight,Clock,GitFork,LocateFixed,Pause,Play,RadioTower,RotateCcw,Search,X} from "lucide-react";
import type {Notification} from "../types/notification";
import {notificationText} from "../i18n/notificationText";
import {formatDate} from "../i18n/format";
import {useLocale} from "../i18n/localeContext";
import {useUiText} from "../i18n/uiText";
import {allSignals,band,beginPass,clusters,colors,decide,positionBeacons,projectPass,type Cluster,type Kind,type Pass,type Sort,type SweepFilter} from "../features/nexus-3d/engine/inbox";
import {NexusErrorBoundary,detectWebGLSupport,prefersReducedMotion} from "../features/nexus-3d/webglSupport";
import {useTaskFocus} from "./focusSession";
import "../styles/inbox-sweep.css";

const Sky=lazy(()=>import("../features/nexus-3d/InboxSky"));
const en={
  sort:"Sort threads",recent:"Latest first",most:"Most unread",waiting:"Oldest unread",
  title:"Signal sweep",all:"All types",review:"Review requests",revision:"Changes requested",access:"Access",progress:"Progress",invitation:"Invitations",assigned:"Assignments",other:"Other",
  search:"Find an update",group:"Group subtasks",family:"Bundle updates under their parent task",threads:"threads",loaded:"loaded",oldest:"Earlier update",newer:"Later update",
  prev:"Previous thread",next:"Next thread",locate:"Show in list",start:"Catch up",hint:"Review loaded unread updates in a fixed set. Only opening an update or marking it read changes read status.",
  none:"No matching updates",reset:"Reset filters",done:"Checked",exit:"End pass",later:"Later",left:"left",pass:"Catch-up pass",
  again:"Revisit later items",read:"Checked this pass",ready:"All threads checked",paused:"Saved for later in this pass",choose:"Select a crystal to explore a thread",
  scope:"New arrivals stay in the list. Leaving this page ends the pass.",description:"One crystal per thread. More unread updates lift it higher.",
  toggle:"Toggle signal sweep",phase:"Update in thread",page:"Next group of threads",back:"Previous group of threads",
};
const tr:typeof en={
  sort:"Grupları sırala",recent:"En yeni",most:"En çok okunmamış",waiting:"En eski okunmamış",
  title:"Sinyal taraması",all:"Tüm türler",review:"İnceleme istekleri",revision:"Düzeltme istekleri",access:"Erişim",progress:"İlerleme",invitation:"Davetler",assigned:"Atamalar",other:"Diğer",
  search:"Bildirim ara",group:"Alt görevleri birleştir",family:"Alt görevleri ana göreve göre grupla",threads:"grup",loaded:"yüklendi",oldest:"Önceki bildirim",newer:"Sonraki bildirim",
  prev:"Önceki grup",next:"Sonraki grup",locate:"Listede göster",start:"Gözden geçir",hint:"Yüklenen okunmamış bildirimleri sabit bir listede inceleyin. Yalnızca açtığınız veya işaretlediğiniz bildirimler okundu sayılır.",
  none:"Eşleşen bildirim yok",reset:"Filtreleri sıfırla",done:"İnceledim",exit:"Turu bitir",later:"Sonra",left:"kaldı",pass:"İnceleme turu",
  again:"Ertelenenlere dön",read:"Bu turda incelendi",ready:"Tüm gruplar incelendi",paused:"Bu turda sonraya bırakıldı",choose:"Bir grubu görmek için kristal seçin",
  scope:"Yeni bildirimler listede kalır. Sayfadan çıkınca tur biter.",description:"Her kristal bir gruptur. Okunmamış bildirim sayısı arttıkça yükselir.",
  toggle:"Sinyal taramasını aç veya kapat",phase:"Gruptaki bildirim",page:"Sonraki gruplar",back:"Önceki gruplar",
};

type Copy=typeof en;
type Picked={key:string;note?:number};
function CrystalField({groups,index,select,t,checked,later}:{
  groups:Cluster[];index:number;select:(index:number)=>void;t:Copy;checked?:string[];later?:string[];
}){
  const ui=useUiText(),{language}=useLocale(),focus=useTaskFocus();
  const [gpu,canDraw]=useState(()=>detectWebGLSupport()&&typeof ResizeObserver!=="undefined"&&typeof IntersectionObserver!=="undefined");
  const [paused,pause]=useState(prefersReducedMotion);
  const [width,resize]=useState(300);
  const ref=useRef<HTMLDivElement>(null);
  useLayoutEffect(()=>{
    const el=ref.current!;
    if(!el||typeof ResizeObserver==="undefined")return;
    const observer=new ResizeObserver(([entry])=>resize(Math.max(1,entry.contentRect.width)));
    observer.observe(el);return ()=>observer.disconnect();
  },[]);
  const count=Math.max(1,Math.min(9,Math.floor(width/75)));
  const from=Math.floor(index/count)*count;
  const page=groups.slice(from,from+count),beacons=positionBeacons(page,width);
  function keys(e:KeyboardEvent){
    if(e.altKey||e.ctrlKey||e.metaKey)return;
    const axis=({ArrowRight:index+1,ArrowDown:index+1,ArrowLeft:index-1,ArrowUp:index-1,Home:0,End:groups.length-1,PageDown:index+count,PageUp:index-count} as Record<string,number>)[e.key];
    if(typeof axis!=="number")return;
    e.preventDefault();
    select(Math.min(groups.length-1,Math.max(0,axis)));
    requestAnimationFrame(()=>ref.current?.querySelector<HTMLElement>('[aria-pressed="true"]')?.focus({preventScroll:true}));
  }
  const fallback=<div className="isw-static" aria-hidden="true">
    {beacons.map((b,i)=><i key={i} style={{left:b.x*100+"%",top:b.y*100+"%",color:b.tint,width:b.size*1.2,height:b.size*2.48}}/>)}
  </div>;
  return <div className="isw-plot" ref={ref} role="group" aria-label={t.choose}>
    {gpu?<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
      <Sky beacons={beacons} active={index-from} paused={paused||!!focus?.covered} onFail={()=>canDraw(false)}/>
    </Suspense></NexusErrorBoundary>:fallback}
    {page.map(({items,key,unread},i)=>{
      const b=beacons[i],title=items[0].templateTaskTitle || notificationText(items[0],language).title;
      const label=(from+i+1)+" · "+title+" · "+unread+" "+ui("inbox.unread")+" / "+items.length+
        (checked?.includes(key)?" · "+t.read:later?.includes(key)?" · "+t.paused:"");
      return <button key={key} className="isw-node" type="button" aria-pressed={index===from+i} title={label} aria-label={label}
        tabIndex={index===from+i?0:-1} onClick={()=>select(from+i)} onKeyDown={keys}
        style={{left:b.x*100+"%",width:Math.min(100/page.length,12000/width)+"%"}}>
        <b>{checked?.includes(key)?<Check size={14}/>:later?.includes(key)?<Clock size={13}/>:unread+"/"+items.length}</b>
        <span>{title}</span>
      </button>;
    })}
    {gpu&&<button type="button" className="isw-motion" aria-label={ui(paused?"atlas.play":"atlas.pause")}
      title={ui(paused?"atlas.play":"atlas.pause")} onClick={()=>pause(!paused)}>{paused?<Play size={14}/>:<Pause size={14}/>}</button>}
    {groups.length>count&&<div className="isw-pages">
      <button type="button" aria-label={t.back} disabled={!from} onClick={()=>select(from-count)}><ChevronLeft size={13}/></button>
      <span>{1+from/count} / {Math.ceil(groups.length/count)}</span>
      <button type="button" aria-label={t.page} disabled={from+count>=groups.length} onClick={()=>select(from+count)}><ChevronRight size={13}/></button>
    </div>}
  </div>;
}

export default function InboxSweep({items,onOpen,onLocate}:{items:Notification[];onOpen:(id:number)=>void;onLocate:(id:number)=>void}){
  const {language}=useLocale(),t=language==="tr"?tr:en,ui=useUiText();
  const [filter,change]=useState(allSignals);
  const [active,setActive]=useState<Picked>();
  const [expanded,show]=useState(true);
  const [pass,setPass]=useState<Pass>();
  const [returnTo,save]=useState<Picked>();
  const root=useRef<HTMLElement>(null);
  const begin=useRef<HTMLButtonElement>(null);
  const groups=useMemo(()=>clusters(items,filter,language),[items,filter,language]);
  const run=useMemo(()=>pass&&projectPass(pass,items),[items,pass]);
  const visible=run?.groups??groups;
  const index=Math.max(0,visible.findIndex(g=>g.key===active?.key));
  const group=visible[index];
  const order=group?.items.slice().reverse()??[];
  const selected=order.findIndex(item=>item.id===active?.note);
  const waiting=filter.sort==="oldest"?order.findIndex(n=>!n.isRead):-1;
  const current=selected>=0?selected:waiting>=0?waiting:order.length-1;
  const note=order[current];
  const copy=note&&notificationText(note,language);
  const unread=groups.reduce((sum,g)=>sum+g.unread,0);
  const open=run?.open.length;
  function filterBy(patch:Partial<SweepFilter>){change({...filter,...patch});setActive(undefined);}
  function pick(i:number){
    const g=visible[i];
    const note=filter.sort==="oldest"?g.items.findLast(n=>!n.isRead):undefined;
    setActive({key:g.key,note:(note??g.items[0]).id});
  }
  function cycle(i:number){setActive({key:group.key,note:order[i].id});}
  function move(defer:boolean){
    if(!pass||!group)return;
    const next=decide(pass,group.key,defer);
    const pending=projectPass(next,items).open;
    setPass(next);
    if(pending.length)setActive({key:pending[0].key});
    else requestAnimationFrame(()=>root.current?.querySelector<HTMLButtonElement>(next.later.length?".isw-revisit":".isw-exit")?.focus({preventScroll:true}));
  }
  function jump(){
    const row=document.getElementById("inbox-note-"+note.id);
    if(!row)return;
    setActive({key:group.key,note:note.id});
    onLocate(note.id);
    row.focus({preventScroll:true});row.scrollIntoView({block:"center",behavior:prefersReducedMotion()?"instant":"smooth"});
  }
  return <section className="isw" ref={root} aria-label={t.title}>
    <header>
      <button type="button" className="isw-toggle" aria-expanded={expanded} aria-label={t.toggle} onClick={()=>show(!expanded)}>
        <RadioTower size={19}/><strong>{t.title}</strong><ChevronDown size={13}/>
      </button>
      <span>{run?t.pass+" · "+run.checked+" / "+run.groups.length:items.length+" "+t.loaded+" · "+groups.length+" "+t.threads}</span>
      {!pass?<button ref={begin} type="button" disabled={!unread} className="isw-begin" title={t.hint}
        onClick={()=>{
          show(true);save(active);setPass(beginPass(groups));setActive(undefined);
          requestAnimationFrame(()=>root.current?.querySelector<HTMLButtonElement>('.isw-node[aria-pressed=true]')?.focus({preventScroll:true}));
        }}>
        <ChevronsRight size={16}/>{t.start}<b>{unread}</b>
      </button>:<button className="isw-exit" type="button" onClick={()=>{
        setPass(undefined);setActive(returnTo);requestAnimationFrame(()=>begin.current?.focus());
      }}><X size={14}/>{t.exit}</button>}
    </header>
    {expanded&&<>
      {pass&&run?<div className="isw-progress">
        <progress value={run.checked} max={run.groups.length||1}/><span>{open} {t.left} · {run.deferred.length} {t.later}</span>
        <small>{t.scope}</small>
      </div>:<div className="isw-filters">
        <label><Search size={14}/><input type="search" placeholder={t.search} aria-label={t.search} value={filter.query}
          onChange={e=>filterBy({query:e.target.value})}/></label>
        <select value={filter.kind} aria-label={t.all} onChange={e=>filterBy({kind:e.target.value as Kind})}>
          {(["all",...Object.keys(colors)] as Kind[]).map(k=><option key={k} value={k}>{t[k]}</option>)}
        </select>
        <select className="isw-sort" value={filter.sort} aria-label={t.sort} onChange={e=>filterBy({sort:e.target.value as Sort})}>
          <option value="recent">{t.recent}</option><option value="most">{t.most}</option><option value="oldest">{t.waiting}</option>
        </select>
        <button className="isw-unread" type="button" aria-pressed={filter.unread} onClick={()=>filterBy({unread:!filter.unread})}>{ui("inbox.unread")}</button>
        <button className="isw-family" type="button" aria-pressed={filter.family} title={t.family} onClick={()=>filterBy({family:!filter.family})}><GitFork size={14}/>{t.group}</button>
      </div>}
      {!group?<div className="isw-empty">{t.none}{!pass&&<button type="button" onClick={()=>filterBy(allSignals)}>{t.reset}</button>}</div>:
      <div className="isw-grid">
        <div className="isw-field">
          <CrystalField groups={visible} index={index} select={pick} t={t} checked={pass?.checked} later={pass?.later}/>
          <div className="isw-caption">
            <span>{t.description}</span>
            <div>
              <button type="button" aria-label={t.prev} disabled={index===0} onClick={()=>pick(index-1)}><ChevronLeft size={15}/></button>
              <b>{index+1} / {visible.length}</b>
              <button type="button" aria-label={t.next} disabled={index+1>=visible.length} onClick={()=>pick(index+1)}><ChevronRight size={15}/></button>
            </div>
          </div>
        </div>
        <div className="isw-card">
          <div className="isw-label"><span style={{color:colors[band(note)]}}>{copy.title}</span>
            <small>{ui(note.isRead?"inbox.read":"inbox.unread")}</small></div>
          <div className="isw-report" aria-live="polite">
            <p>{copy.message}</p>
            <time dateTime={note.createdAt}>{formatDate(note.createdAt,{dateStyle:"medium",timeStyle:"short"},language)}</time>
          </div>
          {order.length>1&&<div className="isw-chain">
            <button type="button" aria-label={t.oldest} disabled={current===0} onClick={()=>cycle(current-1)}><ChevronLeft size={15}/></button>
            <div>
              <div aria-hidden="true">{order.map((item,i)=><i key={item.id} data-active={current===i}
                style={{background:colors[band(item)],opacity:item.isRead?.44:1}}/>)}</div>
              <input type="range" min={0} max={order.length-1} value={current} aria-label={t.phase} aria-valuetext={copy.message}
                onChange={e=>cycle(e.target.valueAsNumber)}/>
            </div>
            <b>{current+1}/{order.length}</b>
            <button type="button" aria-label={t.newer} disabled={current===order.length-1} onClick={()=>cycle(current+1)}><ChevronRight size={15}/></button>
          </div>}
          <div className="isw-links">
            <button type="button" onClick={jump}><LocateFixed size={14}/>{t.locate}</button>
            {note.redirectUrl&&<Link to={note.redirectUrl} onClick={()=>{if(!note.isRead)onOpen(note.id);}}>{ui("common.open")}<ArrowUpRight size={15}/></Link>}
          </div>
          {pass&&run&&<div className="isw-decide">
            {open===0?<>{run.deferred.length?<button type="button" className="isw-revisit" onClick={()=>{
              setPass({...pass,later:[]});setActive({key:run.deferred[0].key});
            }}><RotateCcw size={14}/>{t.again} · {run.deferred.length}</button>:<strong><Check size={15}/>{t.ready}</strong>}</>:
            <><button type="button" className="isw-later" onClick={()=>move(true)}><Clock size={14}/>{t.later}</button>
            <button type="button" className="isw-done" onClick={()=>move(false)}><Check size={15}/>{t.done}</button></>}
          </div>}
        </div>
      </div>}
      {pass&&<div className="isw-note">{t.hint}</div>}
    </>}
  </section>;
}
