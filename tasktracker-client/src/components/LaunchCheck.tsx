import {lazy,Suspense,useLayoutEffect,useMemo,useRef,useState,type KeyboardEvent} from "react";
import {createPortal} from "react-dom";
import {Link} from "react-router-dom";
import {ArrowLeft,ArrowUpRight,Check,ChevronLeft,ChevronRight,ClipboardCopy,FileText,Focus,Layers3,ListPlus,Orbit,Pause,Play,RotateCcw,Route,UserRound,X} from "lucide-react";
import type {Task} from "../types/task";
import type {SubTask} from "../types/subTask";
import {useLocale} from "../i18n/localeContext";
import {formatDate} from "../i18n/format";
import {useUiText} from "../i18n/uiText";
import {useTaskStatusLabel} from "../utils/taskDisplay";
import {parentAllowsSubTaskChanges,subTaskLink} from "../utils/subTaskWorkflow";
import {detectWebGLSupport,NexusErrorBoundary,prefersReducedMotion} from "../features/nexus-3d/webglSupport";
import {gateSize,launchGates,launchTargets,projectLaunch,sectors,spoke,toggleDuties,type Gate,type Duty} from "../features/nexus-3d/engine/launch";
import {focusPlanLimit,useTaskFocus} from "./focusSession";
import {useLaunchText} from "./launchText";
import {handoffRoutes,type RouteKind} from "../features/nexus-3d/engine/handoffs";
import HandoffPlanner from "./HandoffPlanner";
import "../styles/launch-check.css";

const GateCanvas=lazy(()=>import("../features/nexus-3d/LaunchGate"));
type Props={task:Task;items:SubTask[];busy:boolean;close:()=>void};
const num=(n:number)=>String(n).padStart(2,"0");

function arc(i:number,count:number){
  const a=spoke(i,count);
  return {left:(50+Math.sin(a)*35.9)+"%",top:(50-Math.cos(a)*35.9)+"%"};
}

function Handoff({gates,selection,task,back}:{gates:Gate[];selection:Set<string>;task:Task;back:()=>void}){
  const t=useLaunchText(),ui=useUiText(),status=useTaskStatusLabel();
  const [group,setGroup]=useState(selection.size?"included":"live");
  const [result,setResult]=useState<"ok"|"error">();
  const area=useRef<HTMLTextAreaElement>(null);
  const groups=new Map<number,{name:string;lines:string[]}>();
  const clean=(s:string)=>s.replace(/[\r\n]+/g," ").trim();
  for(const {item,duties} of gates){
    for(const d of duties){
      if(group!=="live" && selection.has(d.key)!==(group==="included"))continue;
      const section=groups.get(d.person)??{name:d.name||ui("common.unassigned"),lines:[]};
      section.lines.push("• "+clean(item.title)+" · "+(d.revision?t.revise:status(d.status))+(item.dueDate?" · "+t.deadline+" "+item.dueDate.slice(0,10):""));
      groups.set(d.person,section);
    }
  }
  const label=group==="included"?t.included:group==="remaining"?t.remaining:t.live;
  const summary=[clean(task.title)+" · #"+task.id,label,...Array.from(groups.values()).map(({name,lines})=>
    "\n"+clean(name)+"\n"+lines.join("\n"))].join("\n");
  async function copy(){
    try{await navigator.clipboard.writeText(summary);setResult("ok");}
    catch{area.current?.focus();area.current?.select();setResult("error");}
  }
  return <section className="lc-brief">
    <button className="lc-prev" type="button" onClick={back}><ArrowLeft size={14}/>{t.briefBack}</button>
    <h2>{t.brief}</h2>
    <div className="lc-controls">{(["live","included","remaining"] as const).map(k=>
      <button key={k} type="button" aria-pressed={group===k} onClick={()=>{setGroup(k);setResult(undefined);}}>{t[k]}</button>)}</div>
    <textarea readOnly ref={area} aria-label={t.brief} value={groups.size?summary:t.empty}/>
    <footer><p>{t.hint}</p><button type="button" className="lc-apply" disabled={!groups.size} onClick={copy}>
      <ClipboardCopy size={16}/>{result==="ok"?t.copied:t.copy}</button></footer>
    {result==="error"&&<p role="alert">{t.copyFailed}</p>}
  </section>;
}

export default function LaunchCheck({task,items,close,busy}:Props){
  const ref=useRef<HTMLDialogElement>(null);
  const {language}=useLocale();
  const t=useLaunchText(),ui=useUiText(),status=useTaskStatusLabel(),focus=useTaskFocus();
  const [brief,showBrief]=useState(false);
  const [available,canDraw]=useState(()=>detectWebGLSupport()&&typeof ResizeObserver!=="undefined"&&typeof IntersectionObserver!=="undefined");
  const [paused,pause]=useState(prefersReducedMotion);
  const [picked,setPicked]=useState(()=>new Set<string>());
  const [target,choose]=useState<number>();
  const [paint,brush]=useState(false);
  const [planning,plan]=useState(false);
  const [kind,setKind]=useState<RouteKind>("team");
  const [goal,setGoal]=useState(3);
  const [away,setAway]=useState(()=>new Set([0]));
  const [trace,highlight]=useState<number|null>(null);
  const [undo,saveUndo]=useState<{before:Set<string>;after:Set<string>}>();
  const stroke=useRef<{pointer:number;seen:Set<number>;initial:Set<string>;add:boolean}|null>(null);
  const locked=!parentAllowsSubTaskChanges(task.status);
  const gates=useMemo(()=>launchGates(items,locked),[items,locked]);
  const {active,remaining,people,picked:ordered}=useMemo(()=>projectLaunch(gates,picked),[gates,picked]);
  const analysis=useMemo(()=>planning?handoffRoutes(active,goal,away):null,[planning,active,goal,away]);
  const proposal=analysis?.routes[kind];
  const suggested=new Set(proposal?.items.map(g=>g.item.id));
  const previewLeft=remaining-suggested.size;
  const index=Math.max(0,gates.findIndex(g=>g.item.id===target));
  const start=Math.floor(index/gateSize)*gateSize;
  const visible=active.slice(start,start+gateSize);
  const gate=active[index];
  const paths=launchTargets(ordered,focus?.plan??[]);
  const max=focusPlanLimit-(focus?.plan.length??0);
  const moving=!paused && !brief;
  const selected=gate?.item.id;
  const parts=sectors(visible,picked,selected).map(part=>({...part,proposed:suggested.has(part.id)}));
  const linked=visible.flatMap((g,i)=>g.duties.some(d=>d.person===trace)?[i]:[]);
  const all=active.flatMap(g=>g.duties);
  const reviews=all.filter(d=>d.status==="InReview"),changes=all.filter(d=>d.revision);
  const single=active.filter(g=>g.duties.length===1).flatMap(g=>g.duties);
  const selectedAll=(duties:Duty[])=>duties.length>0 && duties.every(d=>picked.has(d.key));
  const toggle=(duties:Duty[])=>setPicked(old=>toggleDuties(old,duties));
  const preview=language==="tr"?"Dilimleri boya":"Sweep sectors";
  const unassigned=ui("common.unassigned");
  const label=(d:Duty)=>d.revision?t.revise:d.status==="InReview"?t.pending:status(d.status);
  const jump=(i:number,focus=false)=>{
    const entry=active[i];
    if(!entry)return;
    choose(entry.item.id);
    if(focus)requestAnimationFrame(()=>ref.current?.querySelector<HTMLElement>(`[data-gate="${entry.item.id}"]`)?.focus({preventScroll:true}));
  };
  function changePlan(open:boolean){
    brush(false);plan(open);highlight(null);
    if(open)setGoal(Math.min(3,remaining));
    requestAnimationFrame(()=>ref.current?.querySelector<HTMLElement>(open?".lc-planner .lc-prev":".lc-routes")?.focus({preventScroll:true}));
  }
  function apply(){
    if(!proposal?.items.length||busy)return;
    const next=toggleDuties(picked,proposal.items.flatMap(g=>g.left));
    saveUndo({before:picked,after:next});setPicked(next);
    choose(proposal.items[0].item.id);changePlan(false);
  }
  function keys(event:KeyboardEvent){
    if(event.altKey||event.ctrlKey||event.metaKey)return;
    const next=event.key==="ArrowLeft"||event.key==="ArrowUp"?(index+active.length-1)%active.length:
      event.key==="ArrowRight"||event.key==="ArrowDown"?(index+1)%active.length:
      event.key==="Home"?0:event.key==="End"?active.length-1:-1;
    if(next>=0){event.preventDefault();jump(next,true);}
    if(event.key===" "&&!planning){event.preventDefault();if(!event.repeat)toggle(gate.duties);}
  }
  useLayoutEffect(()=>{
    const dialog=ref.current!;
    dialog.showModal();
    return ()=>dialog.close();
  },[]);
  useLayoutEffect(()=>{
    const dialog=ref.current!;
    dialog.scrollTop=0;
    dialog.querySelector<HTMLElement>(brief?".lc-prev":".lc-brief-open")?.focus({preventScroll:true});
  },[brief]);
  useLayoutEffect(()=>{
    const row=ref.current?.querySelector<HTMLElement>(".lc-row[data-selected=true]");
    const box=row?.parentElement;
    if(!box||!row)return;
    const r=row.getBoundingClientRect(),b=box.getBoundingClientRect();
    if(r.top<b.top||r.height>b.height)box.scrollTop+=r.top-b.top;
    else if(r.bottom>b.bottom)box.scrollTop+=r.bottom-b.bottom;
  },[selected,brief,planning]);
  const fallback=<div aria-hidden="true" className="lc-static" style={{background:"conic-gradient("+parts.map((p,i)=>
    (p.proposed?"#ffcf6c":p.set.every(Boolean)?"#bbff6c":p.colors[0])+" "+100*i/parts.length+"% "+(100*(i+1)/parts.length-.4)+"%,transparent 0 "+100*(i+1)/parts.length+"%").join(",")+")"}}/>;
  const shortcut=(duties:Duty[],text:string)=><button type="button" disabled={!duties.length}
    aria-pressed={selectedAll(duties)} onClick={()=>toggle(duties)}>{text}<b>{duties.length}</b></button>;
  function back(){
    if(brief)showBrief(false);
    else if(planning)changePlan(false);
    else if(paint)brush(false);
    else close();
  }
  return createPortal(<dialog className="lc" aria-label={t.launch} ref={ref}
    onKeyDown={e=>{e.stopPropagation();if(e.key==="Escape"){e.preventDefault();if(!e.repeat)back();}}}
    onCancel={e=>{e.preventDefault();back();}}>
    <div className="lc-shell">
      <header>
        <h1><Orbit size={21}/>{t.launch}</h1><span>{task.title}</span>
        {!brief&&!planning&&<button type="button" className="lc-brief-open" onClick={()=>showBrief(true)}><FileText size={15}/>{t.brief}</button>}
        <button type="button" title={ui("common.closeDialog")} aria-label={ui("common.closeDialog")} onClick={close}><X size={18}/></button>
      </header>
      {!gate ? <p>{t.done}</p> : brief ? <Handoff task={task} gates={gates} selection={picked} back={()=>showBrief(false)}/> : <>
      <div className="lc-title"><div><h2>{t.title}</h2><p>{planning?t.instructions:t.explain}</p></div>
        <div className="lc-totals"><div>{t.actual}<b>{active.length}</b></div><div>{t.scenario}<b>{previewLeft}</b></div>
          {!planning&&<button type="button" title={t.reset} aria-label={t.reset} disabled={!ordered.length} onClick={()=>setPicked(new Set())}><RotateCcw size={16}/></button>}
        </div>
      </div>
      <div className="lc-deck">
        <section className="lc-stage" aria-label={t.sim}>
          {available?<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
            <GateCanvas parts={parts} links={linked} fraction={1-previewLeft/active.length} paused={!moving} onFail={()=>canDraw(false)}/>
          </Suspense></NexusErrorBoundary>:fallback}
          <div className="lc-wheel" data-paint={paint}
            onClick={e=>{if(!paint && e.target===e.currentTarget)sweep(e.currentTarget,e.clientX,e.clientY);}}
            onPointerDown={e=>{
              if(!e.isPrimary||e.button!==0||!paint)return;
              e.currentTarget.setPointerCapture(e.pointerId);
              stroke.current={pointer:e.pointerId,initial:picked,seen:new Set(),add:true};
              sweep(e.currentTarget,e.clientX,e.clientY);
            }}
            onPointerMove={e=>{if(stroke.current?.pointer===e.pointerId)sweep(e.currentTarget,e.clientX,e.clientY);}}
            onPointerUp={()=>{stroke.current=null;}}
            onLostPointerCapture={()=>{if(stroke.current)setPicked(stroke.current.initial);stroke.current=null;}}>
            <div className="lc-core" aria-live="polite"><strong>{previewLeft||<Check size={38}/>}</strong>
              <span>{previewLeft?t.left:t.done}</span></div>
            {visible.map((g,i)=><button key={g.item.id} type="button" className="lc-spoke"
              title={g.item.title} data-gate={g.item.id} data-clear={!g.left.length} data-proposed={suggested.has(g.item.id)} data-linked={linked.includes(i)}
              style={arc(i,visible.length)} aria-label={(start+i+1)+" · "+g.item.title}
              aria-pressed={g.item.id===selected} tabIndex={g.item.id===selected?0:-1}
              onClick={e=>{if(e.detail===0||!paint)jump(start+i);}} onKeyDown={keys}>
              {g.left.length?num(start+i+1):<Check size={16}/>}
            </button>)}
          </div>
          <div className="lc-stage-tools">
            {!planning?<button type="button" aria-pressed={paint} onClick={()=>brush(!paint)} title={preview}><Layers3 size={14}/>{preview}</button>:<span/>}
            {available&&<button type="button" aria-label={ui(paused?"atlas.play":"atlas.pause")} onClick={()=>pause(!paused)}>{paused?<Play size={15}/>:<Pause size={15}/>}</button>}
          </div>
          <div className="lc-pages">
            <button type="button" disabled={!index} aria-label={t.prev} onClick={()=>jump(index-1)}><ChevronLeft size={16}/></button>
            <span>{index+1} / {active.length}</span>
            <button type="button" disabled={index+1===active.length} aria-label={t.next} onClick={()=>jump(index+1)}><ChevronRight size={16}/></button>
          </div>
        </section>
        {analysis?<HandoffPlanner analysis={analysis} open={active} kind={kind} setKind={setKind} setGoal={setGoal} selected={selected}
          select={choose} apply={apply} close={()=>changePlan(false)} busy={busy}/>:<section className="lc-inspector">
          <div className="lc-list-title"><h3>{t.summary}</h3>
            {undo?.after===picked&&<button type="button" className="lc-prev" onClick={()=>{setPicked(undo.before);saveUndo(undefined);}}><RotateCcw size={14}/>{t.undo}</button>}
            <button type="button" disabled={!remaining} className="lc-routes" onClick={()=>changePlan(true)}><Route size={14}/>{t.consider}</button></div>
          <div className="lc-cards">
            {visible.map((g,i)=>{
              const {item,duties,left}=g;
              return <div className="lc-row" key={item.id} data-selected={item.id===selected}>
                <button type="button" aria-expanded={item.id===selected} onClick={()=>jump(start+i)}>
                  <b>{num(start+i+1)}</b><strong>{item.title}</strong><small title={t.after}>{left.length}/{duties.length}</small>
                  <i style={{background:left.length?left[0].color:"#c2ff70"}}/>
                </button>
                {item.id===selected&&<div className="lc-assigned">
                  <div className="lc-when">
                    <span>{status(item.status)} · {item.dueDate?formatDate(item.dueDate,{dateStyle:"medium"},language):ui("tasks.noDeadline")}</span>
                    <Link to={subTaskLink(task.id,item.id)} onClick={close}>{t.jump}<ArrowUpRight size={13}/></Link>
                  </div>
                  {duties.map(d=><div key={d.key} className="lc-duty">
                    <button type="button" aria-pressed={picked.has(d.key)} title={picked.has(d.key)?t.unset:t.set}
                      onClick={()=>toggle([d])}>
                      <i>{picked.has(d.key)&&<Check size={13}/>}</i><strong>{d.name||unassigned}</strong>
                      <span style={{color:d.color}}>{label(d)}</span>
                    </button>
                    {d.review&&<Link title={t.review} aria-label={t.review+" · "+d.name} to={d.path} onClick={close}><ArrowUpRight size={16}/></Link>}
                  </div>)}
                  {duties.length>1&&<button type="button" className="lc-all" onClick={()=>toggle(duties)}>
                    {left.length?t.clearOne:t.restore}</button>}
                </div>}
              </div>;
            })}
          </div>
          <div className="lc-controls">{shortcut(reviews,t.tryAll)}{shortcut(single,t.one)}{changes.length>0&&shortcut(changes,t.revise)}</div>
        </section>}
      </div>
      <div className="lc-impact"><h3>{planning?t.away:t.people}</h3><span>{planning?t.exclude:t.impact}</span></div>
      <div className="lc-crew" data-planning={planning}>
        {people.map(p=><button key={p.id} type="button" title={p.name||unassigned} aria-pressed={planning?!away.has(p.id):selectedAll(p.duties)}
          onPointerEnter={()=>highlight(p.id)} onPointerLeave={()=>highlight(null)}
          onFocus={()=>highlight(p.id)} onBlur={()=>highlight(null)}
          onClick={()=>{
            if(!planning){toggle(p.duties);return;}
            const next=new Set(away);
            if(next.has(p.id))next.delete(p.id);else next.add(p.id);
            setAway(next);
          }}>
          <i>{p.id?p.name.slice(0,1):<UserRound size={14}/>}</i>
          <span>{p.name||unassigned}<small>{p.duties.length} · {t.duty}</small></span>
          <b>{planning?(away.has(p.id)?<X size={16}/>:<Check size={16}/>):selectedAll(p.duties)?<Check size={16}/>:"+"+p.clears}</b>
        </button>)}
      </div>
      <footer>
        <div><p>{busy?t.busy:!remaining?t.clearHint:paint?t.paintHint:t.link}</p><small>{t.newTab}</small></div>
        {focus&&!planning&&<button type="button" className="lc-apply" title={t.keep} disabled={busy||!paths.length||max===0}
          onClick={()=>{focus.addToPlan(paths.slice(0,max));close();focus.openPlan();}}>
          {ordered.length?<ListPlus size={17}/>:<Focus size={16}/>}
          {!max?t.full:ordered.length&&!paths.length?t.queued:t.queue+" · "+Math.min(max,paths.length)}
        </button>}
      </footer>
    </>}
    </div>
  </dialog>,document.body);

  function sweep(element:HTMLDivElement,x:number,y:number){
    const drag=stroke.current;
    const rect=element.getBoundingClientRect();
    const dx=(x-rect.x)/rect.width-.5,dy=(y-rect.y)/rect.height-.5;
    const radius=Math.hypot(dx,dy);
    if(radius<.24||radius>.475)return;
    const angle=(Math.atan2(dx,-dy)+2*Math.PI)%(2*Math.PI);
    const i=Math.floor(angle*visible.length/(2*Math.PI));
    if(!drag){jump(start+i);return;}
    const hit=visible[i];if(!hit||drag.seen.has(hit.item.id))return;
    if(!drag.seen.size)drag.add=!!hit.left.length;
    drag.seen.add(hit.item.id);
    jump(start+i);
    setPicked(old=>{
      const next=new Set(old);
      for(const duty of hit.duties)if(drag.add)next.add(duty.key);else next.delete(duty.key);
      return next;
    });
  }
}
