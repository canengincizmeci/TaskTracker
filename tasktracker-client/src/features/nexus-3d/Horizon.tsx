import {
  lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState,
  type CSSProperties, type KeyboardEvent, type PointerEvent,
} from "react";
import { Link, useNavigate } from "react-router-dom";
import {
  ArrowUpRight, CalendarPlus, CalendarRange, Check, ChevronLeft, ChevronRight, CircleHelp,
  ListOrdered, ListPlus, MousePointer2, Plus, Sunrise, X, Waypoints, Layers, LoaderCircle, ExternalLink,
} from "lucide-react";
import { useLocale } from "../../i18n/localeContext";
import { formatDate } from "../../i18n/format";
import { useUiText } from "../../i18n/uiText";
import { focusPlanLimit, useTaskFocus } from "../../components/focusSession";
import { localCalendarDate } from "../../utils/localCalendarDate";
import type { WorkTaskListItem } from "../../types/workDashboard";
import { focusTitle, workItemId, workItemPath } from "../task-universe/types";
import { dayIndex, dayString, horizonDays, inWindow, nextActions, orderDeadlines, type WindowFilter } from "./engine/horizon";
import { NexusErrorBoundary } from "./webglSupport";
import type { AllWork } from "./engine/allWork";
import "../../styles/horizon.css";

const Landscape = lazy(()=>import("./HorizonCanvas"));
const RouteLab = lazy(()=>import("./RouteLab"));
const chunk=40;
const actionLabel = {
  Start:"dashboard.startTask", Submit:"dashboard.submitWork", Review:"dashboard.reviewWork",
  Revise:"dashboard.reviseWork", View:"dashboard.openTask",
} as const;
const tones=["#4af0d8","#45e5f5","#50cfff","#68abff","#9199ff","#b48cff","#da93ff"];

function useToday() {
  const read=()=>dayIndex(localCalendarDate());
  const [today,setToday]=useState(read);
  useEffect(()=>{
    const sync=()=>setToday(read());
    const now=new Date();
    const timer=setTimeout(sync,new Date(now.getFullYear(),now.getMonth(),now.getDate()+1).valueOf()-now.valueOf()+100);
    window.addEventListener("focus",sync);
    return ()=>{clearTimeout(timer);window.removeEventListener("focus",sync);};
  },[today]);
  return today;
}

function TerrainFallback({levels}:{levels:number[]}) {
  const paths=Array.from({length:22},(_,k)=>{
    const points=levels.map((v,i)=>[50+i*100,182+k*5.6-v*96*Math.exp(-k*.095)+k*.32*Math.sin(i*3+k*.45)]);
    return points.reduce((path,[x,y],i)=>
      path+" C"+(x-50)+" "+(points[i-1]?.[1]??y)+" "+(x-50)+" "+y+" "+x+" "+y,"M-50 "+points[0][1]);
  });
  return <svg className="hz-static" viewBox="0 0 700 300" preserveAspectRatio="none" aria-hidden="true">
    <defs>
      <linearGradient id="hz-spectrum">
        <stop stopColor="#16f1d7"/><stop offset=".52" stopColor="#3c97ff"/><stop offset="1" stopColor="#c48afa"/>
      </linearGradient>
    </defs>
    {paths.map((path,i)=><path d={path+" L710 300 H-50 Z"} key={i}
      fill="url(#hz-spectrum)" fillOpacity=".035" stroke="url(#hz-spectrum)" strokeOpacity={.9-i*.035}/>)}
  </svg>;
}

function span(start:number,end:number) {
  return {start:Math.min(start,end),end:Math.max(start,end)};
}

export default function Horizon({tasks, selectedId, select, paused, fallback, onFail, multiplePages, allWork, onLocate}: {
  tasks: WorkTaskListItem[];
  selectedId?: string;
  select:(id:string)=>void;
  paused:boolean;
  fallback:boolean;
  onFail:()=>void;
  multiplePages:boolean;
  allWork?:AllWork;
  onLocate?:(id:string,page:number)=>void;
}) {
  const ui=useUiText();
  const navigate=useNavigate();
  const {language}=useLocale();
  const focus=useTaskFocus();
  const today=useToday();
  const [week,setWeek]=useState(0);
  const [filter,setFilter]=useState<WindowFilter>("all");
  const [preview,setPreview]=useState<number>();
  const [explain,setExplain]=useState(false);
  const [block,setBlock]=useState(25);
  const [lab,setLab]=useState(false);
  const [part,setPart]=useState(0);
  const chart=useRef<HTMLDivElement>(null);
  const feed=useRef<HTMLDivElement>(null);
  const drag=useRef<{start:number; last:number; pointer:number} | null>(null);
  const offset=today+week*7;
  const rows=useMemo(()=>orderDeadlines(tasks,today),[tasks,today]);
  const days=useMemo(()=>horizonDays(rows,offset),[rows,offset]);
  const range=typeof filter==="object" ? filter : undefined;
  const visible=useMemo(()=>rows.filter(row=>inWindow(row,today,filter)),[rows,today,filter]);
  const start=Math.min(part,Math.max(0,Math.floor((visible.length-1)/chunk)*chunk));
  const pageRows=visible.slice(start,start+chunk);
  const counts=useMemo(()=>({
    all:rows.length, late:rows.filter(r=>inWindow(r,today,"late")).length,
    unscheduled:rows.filter(r=>r.day==null).length,
  }),[rows,today]);
  const current=visible.find(row=>workItemId(row.task)===selectedId);
  const status=allWork?.status;
  const across=multiplePages && status==="ready";
  const planned=focus?.plan ?? [];
  const suggested=nextActions(visible,planned,Math.min(3,focusPlanLimit-planned.length));
  const highlight=preview ?? (range && range.start===range.end ? range.start : current?.day);
  const view={
    levels:days.map(d=>d.level), critical:days.map(d=>Number(d.critical)),
    highlight:highlight!=null && highlight>=offset && highlight<offset+7 ? highlight-offset : -5,paused:paused||lab,
  };
  const date=(day:number)=>formatDate(dayString(day),{month:"short",day:"numeric"},language);
  const dayLabel=(start:number,end:number)=>start===end ? date(start) : date(start)+" – "+date(end);
  const setWindow=(next:WindowFilter)=>{
    setPart(0);
    setFilter(next);
    const first=rows.find(row=>inWindow(row,today,next));
    if(first) select(workItemId(first.task));
    if(feed.current) feed.current.scrollTop=0;
  };
  const changeWeek=(next:number)=>{
    setWeek(next);
    const start=today+7*next;
    setWindow(span(start,start+6));
    setPreview(undefined);
  };
  const buttonAt=(day:number)=>chart.current?.querySelector<HTMLButtonElement>(`[data-day="${day}"]`);
  const moveTo=(day:number)=>{
    setWeek(Math.floor((day-today)/7));
    setWindow(span(day,day));
    requestAnimationFrame(()=>buttonAt(day)?.focus({preventScroll:true}));
  };
  const choose=(day:number)=>{
    setWindow(range && range.start===day && range.end===day ? "all" : span(day,day));
  };
  const focusTask=(index:number)=>{
    const row=visible[index];
    if(!row)return;
    setPreview(undefined);
    select(workItemId(row.task));
    const section=Math.floor(index/chunk)*chunk;
    const jump=()=>{
      const button=feed.current?.querySelectorAll<HTMLButtonElement>("button[data-node]")[index-section];
      button?.focus({preventScroll:true});
      button?.scrollIntoView({block:"nearest",inline:"nearest"});
    };
    if(section===start)jump();
    else {setPart(section);requestAnimationFrame(jump);}
  };
  const keyDay=(e:KeyboardEvent<HTMLButtonElement>,day:number)=>{
    if (e.altKey||e.metaKey||e.ctrlKey) return;
    if(e.key==="Escape" && range) {e.stopPropagation();setWindow("all");return;}
    if(e.key==="ArrowDown" && visible.length) {
      e.preventDefault();
      focusTask(current ? visible.indexOf(current) : 0);
      return;
    }
    const next=e.key==="Home" ? offset : e.key==="End" ? offset+6 :
      e.key==="ArrowLeft" ? day-1 : e.key==="ArrowRight" ? day+1 : undefined;
    if(next==null)return;
    e.preventDefault();
    const anchor=e.shiftKey ? range ? day===range.start ? range.end : range.start : day : next;
    setPreview(undefined);
    setWindow(span(anchor,next));
    if(next<offset || next>offset+6) {
      setWeek(Math.floor((next-today)/7));
      requestAnimationFrame(()=>buttonAt(next)?.focus({preventScroll:true}));
    } else buttonAt(next)?.focus({preventScroll:true});
  };
  const dayAt=(e:PointerEvent<HTMLDivElement>)=>{
    const box=e.currentTarget.getBoundingClientRect();
    return offset+Math.max(0,Math.min(6,Math.floor(7*(e.clientX-box.left)/box.width)));
  };
  const [brush,setBrush]=useState<ReturnType<typeof span>>();
  const selected=brush ?? range;
  const resetDrag=()=>{ drag.current=null;setBrush(undefined); };
  const failure=useCallback(()=>onFail(),[onFail]);
  const alternative=<TerrainFallback levels={view.levels}/>;
  const dayForNew=range?.start ?? offset;
  const filters=[
    ["all",ui("horizon.open")],["late",ui("horizon.late")],["unscheduled",ui("horizon.undated")],
  ] as const;
  return <>
    <div className="hz-scope">
      <div role="status">
        {status==="loading"?<LoaderCircle className="is-spinning" size={14}/>:<Layers size={14}/>}
        {across ? ui("horizon.across")+" · "+allWork?.total :
          status==="loading" ? ui("horizon.scanning")+" "+allWork?.loaded+" / "+allWork?.total :
          status==="limit" ? ui("horizon.large") :
          status==="error" ? ui("horizon.failed") :
          multiplePages ? ui("horizon.onPage") : ui("horizon.results")+" · "+tasks.length}
        {(status==="error"||status==="confirm") && <button type="button" onClick={allWork?.retry}>
          {status==="confirm" ? ui("horizon.load")+" ("+allWork?.total+")" : ui("common.retry")}
        </button>}
      </div>
      {focus && <button className="hz-route" type="button" onClick={()=>setLab(true)}
        title={ui("horizon.compare")} disabled={!suggested.length || status==="loading"}>
        <Waypoints size={16}/>{ui("horizon.lab")}
      </button>}
    </div>
    {lab && focus && <Suspense fallback={<div className="hz-preparing" role="status">{ui("horizon.lab")}…</div>}>
      <RouteLab rows={visible} today={today} label={range ? dayLabel(range.start,range.end) :
        filters.find(([key])=>key===filter)?.[1] ?? ui("horizon.open")} minutes={block} paused={paused}
        close={()=>setLab(false)} fallback={fallback} focus={focus} pending={multiplePages && (!allWork||status==="loading")}/>
    </Suspense>}
    <div className="hz">
    <div className="hz-left">
      <div className="hz-scene">
        {fallback ? alternative : <NexusErrorBoundary fallback={alternative}>
          <Suspense fallback={alternative}><Landscape view={view} onFail={failure}/></Suspense>
        </NexusErrorBoundary>}
        <div className="hz-calendar">
          <div className="hz-period">
            <button type="button" onClick={()=>changeWeek(week-1)} aria-label={ui("horizon.previous")}><ChevronLeft size={16}/></button>
            <button type="button" className="hz-week" onClick={()=>setWindow(span(offset,offset+6))}>
              <CalendarRange size={15}/>{dayLabel(offset,offset+6)}
            </button>
            <button type="button" onClick={()=>changeWeek(week+1)} aria-label={ui("horizon.next")}><ChevronRight size={16}/></button>
          </div>
          {week!==0 && <button className="hz-return" type="button" onClick={()=>changeWeek(0)}>{ui("horizon.today")}</button>}
          {week===0 && <small><MousePointer2 size={12}/>{ui("horizon.range")}</small>}
        </div>
        <div className="hz-samples" ref={chart} role="group" aria-label={ui("horizon.chart")}
          onPointerLeave={()=>setPreview(undefined)}
          onPointerDown={e=>{
            if(!e.isPrimary || e.button!==0)return;
            const day=dayAt(e);
            drag.current={start:day,last:day,pointer:e.pointerId};
            e.currentTarget.setPointerCapture(e.pointerId);
            setBrush(span(day,day));
          }}
          onPointerMove={e=>{
            const day=dayAt(e);
            if(e.pointerType==="mouse")setPreview(day);
            if(drag.current?.pointer===e.pointerId && drag.current.last!==day) {
              drag.current.last=day;
              setBrush(span(drag.current.start,day));
            }
          }}
          onPointerCancel={resetDrag} onLostPointerCapture={resetDrag}
          onPointerUp={e=>{
            if(drag.current?.pointer!==e.pointerId)return;
            const day=dayAt(e);
            if(day===drag.current.start)choose(day);
            else setWindow(span(drag.current.start,day));
            resetDrag();
          }}>
          {days.map(({day,count,level,critical},index)=>{
            const pressed=!!selected && day>=selected.start && day<=selected.end;
            const description=[formatDate(dayString(day),{dateStyle:"full"},language),count,critical && ui("horizon.priority")].filter(v=>v!==false).join(" · ");
            return <button type="button" data-day={day} data-current={day===today} key={day}
              title={description} aria-label={description} aria-pressed={pressed} data-empty={!count}
              style={{"--peak":(59-31*level)+"%","--ink":critical?"#ff8ba9":tones[index]} as CSSProperties}
              onClick={e=>{if(e.detail===0)choose(day);}} onKeyDown={e=>keyDay(e,day)}>
              <span className="hz-count">{count}</span>
              <span className="hz-axis">{day===today ? ui("horizon.today") : formatDate(dayString(day),{weekday:"short"},language)}
                <strong>{dayString(day).slice(-2)}</strong>
              </span>
            </button>;
          })}
        </div>
      </div>
      <div className="hz-filters">
        {filters.map(([id,title])=><button type="button" key={id} data-filter={id}
          aria-pressed={filter===id} onClick={()=>setWindow(id)}>
          {title}<b>{counts[id]}</b>
        </button>)}
        <Link className="hz-create" to={"/tasks/create-task?due="+dayString(Math.max(dayForNew,today))}
          title={ui("horizon.create")+" "+date(Math.max(dayForNew,today))}>
          <CalendarPlus size={15}/>{date(Math.max(dayForNew,today))}
        </Link>
      </div>
    </div>
    <section className="hz-right" aria-label={ui("horizon.agenda")}>
      <div className="hz-agenda">
        <strong aria-live="polite">{range ? dayLabel(range.start,range.end) : ui("horizon.agenda")} <b>{visible.length}</b></strong>
        {range && <button type="button" aria-label={ui("horizon.clear")} onClick={()=>setWindow("all")}><X size={14}/></button>}
        {visible.length>chunk && <div className="hz-parts">
          <button type="button" disabled={!start} aria-label={ui("dashboard.previous")} onClick={()=>focusTask(start-chunk)}><ChevronLeft size={14}/></button>
          <small>{start+1}–{start+pageRows.length}</small>
          <button type="button" disabled={start+chunk>=visible.length} aria-label={ui("dashboard.next")} onClick={()=>focusTask(start+chunk)}><ChevronRight size={14}/></button>
        </div>}
        <button type="button" aria-expanded={explain} title={ui("horizon.rank")} aria-label={ui("horizon.rank")}
          onClick={()=>setExplain(!explain)}><CircleHelp size={15}/></button>
      </div>
      {explain && <div className="hz-rules" role="status">{ui("horizon.order")} {ui("horizon.guide")} {ui("horizon.keys")}</div>}
      <div className="hz-feed" ref={feed}>
        {!visible.length && <div className="hz-empty"><Sunrise size={24}/>{ui("horizon.empty")}
          {filter!=="all" && <button type="button" onClick={()=>setWindow("all")}>{ui("horizon.open")}</button>}</div>}
        {pageRows.map(({task,day},local)=>{
          const i=start+local;
          const path=workItemPath(task),id=workItemId(task);
          const page=across ? allWork?.pageFor(id) : undefined;
          const inPlan=planned.some(item=>item.path===path);
          const order=suggested.findIndex(item=>item.path===path);
          const toggle=ui(inPlan ? "horizon.remove":"horizon.add");
          return <div key={id} className="hz-task" data-picked={id===selectedId} data-urgent={day!==null && day<today}>
            {focus && <button type="button" className="hz-queue" aria-label={toggle+" · "+task.title} title={toggle}
              aria-pressed={inPlan} data-order={order+1}
              onClick={()=>focus.togglePlan({path,title:focusTitle(task)},block)}>
              {inPlan ? <Check size={14}/> : order>=0 ? <><span>{order+1}</span><Plus size={13}/></> : <Plus size={14}/>}
            </button>}
            <div>
              <button type="button" data-node={id} aria-pressed={id===selectedId} title={task.title}
                aria-keyshortcuts="ArrowUp ArrowDown Home End Space Enter"
                aria-label={[task.title, task.subTaskId!=null && task.assigneeUserName, toggle].filter(Boolean).join(" · ")}
                onKeyDown={e=>{
                  if(e.altKey||e.metaKey||e.ctrlKey)return;
                  const next=e.key==="ArrowUp"?i-1:e.key==="ArrowDown"?i+1:e.key==="Home"?0:e.key==="End"?visible.length-1:undefined;
                  if(next!=null) {
                    e.preventDefault();
                    if(next<0)buttonAt(day!=null && day>=offset && day<offset+7 ? day : offset)?.focus();
                    else focusTask(next);
                  } else if(e.key===" " && focus) {
                    e.preventDefault();
                    if(!e.repeat)focus.togglePlan({path,title:focusTitle(task)},block);
                  } else if(e.key==="Enter") {
                    e.preventDefault();
                    if(!e.repeat)navigate(path);
                  }
                }}
                onClick={()=>select(id)} onMouseEnter={()=>setPreview(day??undefined)} onMouseLeave={()=>setPreview(undefined)}>
                {task.title}
              </button>
              <small>
                {day!=null && <button type="button" title={ui("horizon.dateJump")} onClick={()=>moveTo(day)}>
                  {day===today ? ui("horizon.today") : date(day)}
                </button>}
                <span>{[ui(`priority.${task.priority}`),ui(actionLabel[task.nextAction]),task.subTaskId!=null && task.assigneeUserName].filter(Boolean).join(" · ")}</span>
              </small>
            </div>
            {page && onLocate && <button type="button" className="hz-jump" onClick={()=>onLocate(id,page)}
              title={ui("horizon.reveal")+" "+page} aria-label={ui("horizon.reveal")+" "+page+" · "+task.title}>
              <ExternalLink size={11}/>{page}
            </button>}
            <Link to={path} title={ui(actionLabel[task.nextAction])} aria-label={ui("atlas.open")+" "+task.title}><ArrowUpRight size={16}/></Link>
          </div>;
        })}
      </div>
      {focus && <div className="hz-start">
        {suggested.length>0 && <select aria-label={ui("horizon.block")} title={ui("horizon.block")} value={block}
          onChange={e=>setBlock(Number(e.target.value))}>
          {[15,25,45].map(m=><option value={m} key={m}>{m} min</option>)}
        </select>}
        <button type="button" title={suggested.length ? ui("horizon.guide") : ui("horizon.focus")}
          onClick={()=>{if(suggested.length)focus.addToPlan(suggested,block);focus.openPlan();}}>
          {suggested.length ? <><ListPlus size={17}/>{ui("horizon.suggest")} · {suggested.length}</> :
            <><ListOrdered size={16}/>{ui("horizon.focus")}</>}
        </button>
        {!!planned.length && !!suggested.length && <button type="button" title={ui("horizon.focus")} aria-label={ui("horizon.focus")} onClick={focus.openPlan}>
          <ListOrdered size={15}/>{planned.length}
        </button>}
      </div>}
    </section>
  </div></>;
}
