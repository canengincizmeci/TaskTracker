import { lazy, Suspense, useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { ArrowRight, ArrowUpRight, Check, ChevronLeft, ChevronRight, Crosshair, ListPlus,
  Pause, Play, RadioTower, RotateCcw, X } from "lucide-react";
import type { Task } from "../types/task";
import type { WorkspaceMember } from "../types/workspace";
import { useLocale } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import { formatDate } from "../i18n/format";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import { localCalendarDate } from "../utils/localCalendarDate";
import { dayIndex, dayString } from "../features/nexus-3d/engine/horizon";
import { byDay, constellation, filterTransfers, flowColor, network, peers, trackLimit,
  type Category, type Window, type Track } from "../features/nexus-3d/engine/relay";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import { focusPlanLimit, useTaskFocus } from "./focusSession";

const Sky=lazy(()=>import("../features/nexus-3d/RelaySky"));
const en={
  title:"Team relay", subtitle:"Work travels to the assignee and returns to the owner for review.",
  select:"Center on", inspect:"Select a teammate to isolate a handoff.", incoming:"Incoming", outgoing:"Outgoing",
  local:"Solo", review:"In review", all:"All", to:"Due through", late:"Late", now:"Today", undated:"No date",
  any:"Any date", empty:"No open work in this selection.", clear:"Reset filters",
  noPeer:"No handoffs for this view", solo:"Unassigned or self-assigned", involved:"Open tasks", between:"Shared work",
  next:"Add to plan", page:"More connections", orbit:"Teammate orbits", earlier:"Earlier connections",
  hint:"Select a day to include earlier dates. Undated tasks are separate.", allPeer:"All teammates", count:"Tasks",
  none:"No open tasks in this workspace.", queue:"Add the first eligible tasks in deadline order to a personal focus plan.",
  carousel:"Use the arrow keys to browse, Enter to select and Escape to clear.",
};
const tr:typeof en={
  title:"İş akışı", subtitle:"İş atanan kişiye gider ve inceleme için görev sahibine döner.",
  select:"Merkeze al", inspect:"Aranızdaki işleri görmek için bir ekip üyesi seçin.", incoming:"Gelen", outgoing:"Giden",
  local:"Tek kişilik", review:"İncelemede", all:"Tümü", to:"Son teslim", late:"Geciken", now:"Bugün", undated:"Tarihsiz",
  any:"Tüm tarihler", empty:"Bu seçimde açık iş yok.", clear:"Filtreleri sıfırla",
  noPeer:"Bu görünümde iş aktarımı yok", solo:"Atanmamış veya kendine atanmış", involved:"Açık görevler", between:"Ortak işler",
  next:"Plana ekle", page:"Sonraki bağlantılar", orbit:"Ekip yörüngeleri", earlier:"Önceki bağlantılar",
  hint:"Önceki günleri de dahil etmek için bir gün seçin. Tarihsiz görevler ayrıdır.", allPeer:"Tüm ekip", count:"Görevler",
  none:"Bu çalışma alanında açık görev yok.", queue:"Teslim sırasındaki ilk uygun görevleri kişisel odak planına ekle.",
  carousel:"Ok tuşlarıyla gezinin, Enter ile seçin ve Escape ile temizleyin.",
};

function Orbits({tracks}:{tracks:Track[]}) {
  return <svg className="crew-static" aria-hidden="true" viewBox="0 0 100 100" preserveAspectRatio="none">
    {tracks.map(({person,x,y,incoming,outgoing})=><g key={person.id}>
      {!!incoming && <path d={`M50 45 Q${25+50*x} ${18+50*y} ${100*x} ${100*y}`} stroke={flowColor.in}/>}
      {!!outgoing && <path d={`M50 45 Q${25+50*x} ${27+50*y} ${100*x} ${100*y}`} stroke={flowColor.out}/>}
    </g>)}
  </svg>;
}
const label=(name:string)=>name.trim().split(/\s+/).slice(0,2).map(n=>Array.from(n)[0]).join("").toUpperCase();
const path=(task:Task)=>"/tasks/task-detail/"+task.id;
const item=(task:Task)=>({title:task.title,path:path(task)});
const readDay=()=>dayIndex(localCalendarDate());

export default function WorkspaceRelay({tasks,members,person}:{tasks:Task[];members:WorkspaceMember[];person?:number}){
  const {language}=useLocale();
  const ui=useUiText(),status=useTaskStatusLabel();
  const t=language==="tr"?tr:en;
  const [today,setToday]=useState(readDay);
  const [current,center]=useState(person);
  const [category,filter]=useState<Category>("all");
  const [until,change]=useState<Window>("all");
  const [peer,pick]=useState<number>();
  const [page,go]=useState(0);
  const focus=useTaskFocus();
  const [motion,animate]=useState(()=>!prefersReducedMotion());
  const [gpu,useGPU]=useState(()=>detectWebGLSupport()&&typeof ResizeObserver!=="undefined"&&typeof IntersectionObserver!=="undefined");
  const list=useRef<HTMLDivElement>(null);
  useEffect(()=>{
    const sync=()=>setToday(readDay());
    const next=new Date();next.setHours(24,0,0,100);
    const timer=setTimeout(sync,next.valueOf()-Date.now());
    window.addEventListener("focus",sync);
    return ()=>{clearTimeout(timer);window.removeEventListener("focus",sync);};
  },[today]);
  const {edges,centers,people}=useMemo(()=>network(tasks,members),[tasks,members]);
  const hub=people.get(current??-1)??centers[0];
  const id=hub?.id;
  const local=useMemo(()=>edges.filter(e=>e.from===id||e.to===id),[edges,id]);
  const selected=peer===undefined?undefined:people.get(peer);
  const scope=useMemo(()=>selected?local.filter(n=>n.from===selected.id||n.to===selected.id):local,[local,selected]);
  const timeline=useMemo(()=>byDay(local,today,until),[local,today,until]);
  const {visible,days,undated}=selected?byDay(scope,today,until):timeline;
  const view=filterTransfers(timeline.visible,id,category);
  const links=peers(view,people,id,today);
  // Keep the pair locked when filtering. In particular a filter returning
  // no shared tasks must never silently queue someone else's work instead.
  let pinned=links.findIndex(link=>link.person.id===selected?.id);
  if(selected&&pinned===-1){
    pinned=links.length;
    links.push({person:selected,incoming:0,outgoing:0,review:0,late:0,x:0,y:0});
  }
  const pages=Math.max(1,Math.ceil(links.length/trackLimit));
  const index=pinned===-1?Math.min(page,pages-1):Math.floor(pinned/trackLimit);
  const tracks=constellation(links,index);
  const results=selected?filterTransfers(visible,id,category):view;
  const planned=new Set(focus?.plan.map(block=>block.path));
  const next=results.filter(r=>!planned.has(path(r.task))).slice(0,Math.min(3,Math.max(0,focusPlanLimit-planned.size)));
  const resetPage=()=>{go(0);pick(undefined);};
  const reset=()=>{resetPage();filter("all");change("all");};
  const onDay=(value:Window)=>{go(0);change(value===until?"all":value);};
  const fallback=<Orbits tracks={tracks}/>;
  const bins=Math.max(1,...days);
  const options: [Category,string][]=[["all",t.all],["in",t.incoming],["out",t.outgoing],["review",t.review],["local",t.local]];
  const date=(day:number)=>formatDate(dayString(day),{day:"numeric",month:"short"},language);
  if(!hub||!edges.length)return <div className="workspace-empty-row">{t.none}</div>;
  return <div className="crew">
    <header className="crew-title">
      <div><h2><RadioTower size={20}/>{t.title}</h2><p>{t.subtitle}</p></div>
      <label><Crosshair size={16}/>{t.select}
        <select value={id} onChange={e=>{center(Number(e.currentTarget.value));resetPage();}}>
          {centers.map(p=><option key={p.id} value={p.id}>{p.name} · {p.count}</option>)}
        </select>
      </label>
    </header>
    <div className="crew-console">
      <div className="crew-left">
        <div className="crew-switch">
          {options.map(([key,title])=><button key={key} type="button" aria-pressed={key===category}
            data-scope={key} title={key==="local"?t.solo:title}
            onClick={()=>{go(0);filter(key);}}>
            {title}<b>{filterTransfers(visible,id,key).length}</b>
          </button>)}
        </div>
        <div className="crew-space" ref={list} role="group" aria-label={t.orbit} onKeyDown={e=>{
          if(e.key==="Escape"){pick(undefined);return;}
          if(e.altKey||e.metaKey||e.ctrlKey||!list.current)return;
          const nodes=Array.from(list.current.querySelectorAll<HTMLButtonElement>(".crew-node"));
          const at=nodes.indexOf(e.target as HTMLButtonElement);
          if(at<0)return;
          const idx=e.key==="Home"?0:e.key==="End"?nodes.length-1:e.key==="ArrowLeft"||e.key==="ArrowUp"?at-1:
            e.key==="ArrowRight"||e.key==="ArrowDown"?at+1:null;
          if(idx===null)return;
          e.preventDefault();nodes[(idx+nodes.length)%nodes.length].focus();
        }}>
          {gpu?<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
            <Sky frame={{tracks,current:id,selected:selected?.id,paused:!motion||!!focus?.covered}} fail={useGPU}/>
          </Suspense></NexusErrorBoundary>:fallback}
          <button type="button" className="crew-node crew-core" aria-label={t.allPeer+" · "+hub.name} title={t.allPeer}
            aria-pressed={!selected} onClick={()=>pick(undefined)}>
            <span>{label(hub.name)}</span>
            <strong>{hub.name}</strong>
            <small>{t.count} · {results.length}</small>
          </button>
          {tracks.map(({person:p,x,y,incoming,outgoing,late})=>{
            const title=p.name+" · "+t.incoming+" "+incoming+" · "+t.outgoing+" "+outgoing+(late?" · "+t.late+" "+late:"");
            return <button key={p.id} className="crew-node crew-peer" type="button" data-peer={p.id}
              style={{left:x*100+"%",top:y*100+"%"}} title={title} aria-label={title}
              aria-pressed={p.id===selected?.id} onClick={()=>pick(p.id===selected?.id?undefined:p.id)}>
              <span>{label(p.name)}</span><strong>{p.name}</strong>
              <small>{!incoming&&!outgoing&&"0"}
                {incoming>0&&<em className="crew-in">↓{incoming}</em>}
                {outgoing>0&&<em className="crew-out">↑{outgoing}</em>}
                {late>0&&<em className="crew-late">!{late}</em>}</small>
            </button>;
          })}
          {gpu&&<button className="crew-motion" type="button" title={ui(motion?"atlas.pause":"atlas.play")}
            aria-label={ui(motion?"atlas.pause":"atlas.play")} onClick={()=>animate(!motion)}>{motion?<Pause size={14}/>:<Play size={14}/>}</button>}
          <div className="crew-caption">
            <span title={t.carousel}>{selected?t.between+" · "+results.length:links.length?t.inspect:t.noPeer}</span>
            {pages>1&&<div>
              <button type="button" aria-label={t.earlier} disabled={!index} onClick={()=>{go(index-1);pick(undefined);}}><ChevronLeft size={14}/></button>
              {index+1} / {pages}
              <button type="button" aria-label={t.page} disabled={index===pages-1} onClick={()=>{go(index+1);pick(undefined);}}><ChevronRight size={14}/></button>
            </div>}
          </div>
        </div>
        <div className="crew-days">
          <div title={t.hint}><strong>{t.to}</strong><span>{typeof until==="number"?(until===-1?t.late:date(today+until)):until==="all"?t.any:t.undated}</span></div>
          <div className="crew-bars">
            {days.map((count,i)=>{
              const title=i===0?t.late:i===1?t.now:date(today+i-1);
              return <button key={i} type="button" aria-pressed={until===i-1} data-through={typeof until==="number"&&i-1<=until}
                onClick={()=>onDay(i-1)} title={title+" · "+count} aria-label={title+" · "+count}>
                <b>{count}</b><i style={{height:3+15*count/bins}}/><span>{i===0?t.late:i===1?t.now:dayString(today+i-1).slice(-2)}</span>
              </button>;
            })}
          </div>
          <div className="crew-dates">
            <button type="button" aria-pressed={until==="all"} onClick={()=>onDay("all")}>{t.any}</button>
            <button type="button" aria-pressed={until==="undated"} onClick={()=>onDay("undated")}>{t.undated} · {undated}</button>
          </div>
        </div>
      </div>
      <aside className="crew-agenda">
        <header>
          <div><strong aria-live="polite">{selected?t.between:t.involved} <b>{results.length}</b></strong>
            {(selected||category!=="all"||until!=="all")&&<button type="button" title={t.clear} aria-label={t.clear} className="crew-clear" onClick={reset}><RotateCcw size={15}/></button>}
          </div>
          {selected?<div>
            <button type="button" className="crew-center" onClick={()=>{center(selected.id);resetPage();}}>
              <Crosshair size={14}/>{t.select} · {selected.name}</button>
            <button type="button" aria-label={t.allPeer} onClick={()=>pick(undefined)}><X size={15}/></button>
          </div>:<span>{hub.name}</span>}
        </header>
        <div className="crew-items" key={JSON.stringify([id,index,category,until,selected?.id])}>
          {results.map(({task,day,from,to,review})=>{
            const added=planned.has(path(task));
            return <article key={task.id} data-review={review}>
              <Link to={path(task)}>
                <span>{from===to?task.assigneeUserId==null?ui("common.unassigned"):hub.name:
                  <>{people.get(from)?.name}<ArrowRight size={12}/>{people.get(to)?.name}</>}</span>
                <strong>{task.title}</strong>
                <small>{status(task.status)} · <em data-late={day!==null&&day<today}>{day==null?t.undated:day===today?t.now:date(day)}</em></small>
                <ArrowUpRight size={15}/>
              </Link>
              {focus&&<button type="button" aria-pressed={added} title={ui(added?"horizon.remove":"horizon.add")}
                aria-label={ui(added?"horizon.remove":"horizon.add")+" · "+task.title} onClick={()=>focus.togglePlan(item(task))}>
                {added?<Check size={16}/>:<ListPlus size={16}/>}
              </button>}
            </article>;
          })}
          {!results.length&&<p>{t.empty}</p>}
        </div>
        {focus&&<footer>
          {!!next.length && <button type="button" className="crew-batch" title={t.queue}
            onClick={()=>{focus.addToPlan(next.map(({task})=>item(task)));focus.openPlan();}}>
            <ListPlus size={16}/>{t.next} · {next.length}</button>}
          {!!planned.size&&<button type="button" onClick={focus.openPlan}>{ui("horizon.focus")} · {planned.size}</button>}
        </footer>}
      </aside>
    </div>
  </div>;
}
