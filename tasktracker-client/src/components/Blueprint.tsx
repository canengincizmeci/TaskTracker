import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { ArrowLeft, ArrowRight, ArrowUpRight, Check, ClipboardCopy, FileText, GitBranch, Link2, Minus, Network, Pause, Play, Plus, Redo2, RotateCcw, Sparkles, Trash2, Undo2, X } from "lucide-react";
import { dayIndex, dayString } from "../features/nexus-3d/engine/horizon";
import { dayLimit, readSketch, schedule, stepLimit, stepsFromLines, toggleLink, validSteps, withoutStep, writeSketch, type Step } from "../features/nexus-3d/engine/blueprint";
import { useLocale } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { localCalendarDate } from "../utils/localCalendarDate";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import { validationContract } from "../validation/contract.generated";
import { validText } from "../validation/text";
import { useModalFocus } from "../hooks/useModalFocus";
import BlueprintMap from "./BlueprintMap";
import BlueprintPreview from "./BlueprintPreview";
import { levelAssignments, overlaps } from "../features/nexus-3d/engine/capacity";
import { focusPlanLimit, useTaskFocus } from "./focusSession";
import { subTaskLink } from "../utils/subTaskWorkflow";
import type { BlueprintProps } from "./BlueprintButton";
import { useBlueprintText } from "./blueprintText";
import "../styles/blueprint.css";

type Props=BlueprintProps & {initial?:Step[];close:(steps?:Step[])=>void};
const blank:Step[]=[];
const palette=["#ffb977","#60dafa","#baff73","#fe86ad"];

export default function Blueprint({title,description,dueDate,items,busy,onApply,onOpen,onPrepare,initial,close}:Props){
  const t=useBlueprintText(),{language}=useLocale(),status=useTaskStatusLabel();
  const focus=useTaskFocus();
  const dialog=useRef<HTMLDialogElement>(null);
  const text=useRef<HTMLTextAreaElement>(null);
  const input=useRef<HTMLInputElement>(null);
  useModalFocus(dialog);
  const [source]=useState(description);
  const original=useMemo(()=>readSketch(source),[source]);
  const [today]=useState(localCalendarDate);
  const [steps,setSteps]=useState(initial??original.steps);
  const [selected,choose]=useState(steps[0]?.id??1);
  const [mode,setMode]=useState<"map"|"outline"|"notes">(steps.length?"map":"notes");
  const [notes,setNotes]=useState("");
  const [series,sequence]=useState(true);
  const [linking,connect]=useState(false);
  const [balance,compare]=useState(false);
  const [traced,trace]=useState<number>();
  const [error,warn]=useState("");
  const [copied,result]=useState("");
  const [past,remember]=useState<Step[][]>([]);
  const [future,redo]=useState<Step[][]>([]);
  const [delay,slip]=useState(0);
  const [cursor,seek]=useState(0);
  const [playing,play]=useState(false);
  const [naming,name]=useState(false);
  const editing=useRef<number|null>(null);
  const firstId=Math.max(0,...steps.map(s=>s.id))+1;
  const base=useMemo(()=>schedule(steps,today,items),[steps,today,items]);
  const conflicts=useMemo(()=>overlaps(base.slots),[base]);
  const leveled=useMemo(()=>conflicts.length?levelAssignments(steps,base.slots):steps,[conflicts,steps,base]);
  const suggested=useMemo(()=>schedule(leveled,today,items),[leveled,today,items]);
  const comparing=balance && conflicts.length>0;
  const team=new Map<number,string>();
  conflicts.forEach(c=>team.set(c.person,c.name));
  const visibleConflicts=conflicts.filter(c=>!team.has(traced??0)||c.person===traced);
  const id=steps.find(s=>s.id===selected)?.id??steps[0]?.id;
  const actual=base.slots.find(s=>s.id===id);
  const shift=actual?.end===0?0:delay;
  const flow=useMemo(()=>comparing?suggested:shift?schedule(steps,today,items,{id,days:shift}):base,[base,shift,id,steps,today,items,comparing,suggested]);
  const now=Math.min(cursor,flow.total);
  const current=flow.slots.find(s=>s.id===id);
  const affected=new Set(flow.slots.filter((slot,i)=>base.slots[i].end<slot.end).map(slot=>slot.id));
  const margin=dueDate?dayIndex(dueDate)-dayIndex(flow.finish):null;
  const changed=source!==description;
  const valid=validSteps(steps);
  const merged=writeSketch(original.prefix,steps,language);
  const fits=validText(merged,"taskDescription");
  const limit=validationContract.fields.taskDescription.max;
  const added=stepsFromLines(notes,series,firstId);
  const ready=flow.slots.filter(s=>s.start===0&&s.end>0&&s.actual?.status!=="Cancelled");
  const targets=ready.flatMap(s=>{
    const item=s.actual;
    if(!item||!focus)return [];
    const path=subTaskLink(item.taskRequestId,item.id);
    return focus.plan.some(entry=>entry.path===path)?[]:[{path,title:item.title}];
  }).slice(0,focusPlanLimit-(focus?.plan.length??0));
  const date=(day:string)=>formatDate(day,{month:"short",day:"numeric"},language);
  const existing=items?.filter(s=>!steps.some(a=>a.title.trim()===s.title.trim())).map((s,i)=>({
    id:firstId+i,title:s.title,days:1,after:[],
  }))??blank;
  const labels=[t.critical,t.float,t.complete,t.drift];
  const canAdd=steps.length<stepLimit;
  const newTarget=actual && !actual.ambiguous && !actual.actual && onPrepare;
  useLayoutEffect(()=>{if(dialog.current)dialog.current.scrollTop=0;},[mode]);
  useLayoutEffect(()=>{if(naming&&input.current){input.current.focus();name(false);}},[naming]);
  useEffect(()=>{
    if(!playing||mode!=="map")return;
    const timer=window.setTimeout(()=>{
      if(document.hidden){play(false);return;}
      const next=Math.min(flow.total,now+Math.max(1,Math.ceil(flow.total/60)));
      seek(next);
      if(next>=flow.total)play(false);
    },Math.max(200,Math.min(900,10000/flow.total)));
    return ()=>window.clearTimeout(timer);
  },[playing,mode,now,flow.total]);

  function reset(){
    warn("");connect(false);slip(0);seek(0);play(false);result("");compare(false);trace(undefined);
  }
  function change(next:Step[],target?:number,group=false){
    if(!group||editing.current!==id)remember(prev=>[...prev.slice(-49),steps]);
    editing.current=group?id:null;
    redo([]);setSteps(next);if(target!==undefined)choose(target);
    reset();setMode(next.length?"map":"notes");
  }
  function history(back:boolean){
    const list=back?past:future,step=list.at(-1);
    if(!step)return;
    if(back){remember(list.slice(0,-1));redo([...future,steps]);}
    else{redo(list.slice(0,-1));remember([...past,steps]);}
    reset();editing.current=null;setSteps(step);setMode(step.length?"map":"notes");
  }
  function append(batch:Step[]){
    if(steps.length+batch.length>stepLimit){warn(t.limit);return;}
    if(!batch.length)return;
    change([...steps,...batch],batch[0].id);setNotes("");
  }
  function add(branch:boolean){
    if(!current||!canAdd)return;
    append([{id:firstId,title:"",days:1,after:branch?current.after:[id]}]);name(true);
  }
  function edit(fields:Partial<Step>,group=false){
    change(steps.map(s=>s.id===id?{...s,...fields}:s),id,group);
  }
  function link(from:number,to:number){
    if(comparing)return;
    connect(false);
    if(from===to)return;
    const next=toggleLink(steps,from,to);
    if(next)change(next,to);
    else warn(t.circle);
  }
  function select(next:number){
    if(linking){link(id,next);return;}
    choose(next);warn("");slip(0);
  }
  const sample=t.template.map((label,i)=>({id:i+1,title:label,days:[1,3,2,2,1,1][i],after:[[],[1],[1],[2],[3,4],[5]][i]}));
  const preview=added.length?added:existing.length?existing.slice(0,stepLimit):sample;
  function show(mode:"map"|"notes"|"outline"){
    reset();setMode(mode);
  }
  function prepare(){
    if(!newTarget||!valid||busy||changed||!actual)return;
    const parents=steps.filter(s=>actual.after.includes(s.id));
    const details=[actual.title,parents.length?t.wait+" · "+parents.map(s=>s.title).join(", "):""].filter(Boolean).join("\n");
    close(steps);
    newTarget({title:actual.title,description:details,priority:"Medium",
      dueDate:actual.finish<=validationContract.lastTaskDueDate?actual.finish:null});
  }
  async function copy(){
    try{await navigator.clipboard.writeText(writeSketch("",steps,language));result(t.copied);}
    catch{result(t.manual);text.current?.focus();text.current?.select();}
  }
  function exit(){close(!changed&&steps.length?steps:undefined);}
  function escape(){
    if(linking)connect(false);
    else if(comparing)compare(false);
    else if(mode!=="map"&&steps.length)show("map");
    else exit();
  }
  return createPortal(<dialog className="bp" ref={dialog} aria-label={t.title}
    onCancel={e=>{e.preventDefault();escape();}}
    onKeyDown={e=>{
      e.stopPropagation();
      if(e.key==="Escape"){e.preventDefault();if(!e.repeat)escape();}
      if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==="z"&&!(e.target instanceof HTMLInputElement||e.target instanceof HTMLTextAreaElement)){
        e.preventDefault();history(!e.shiftKey);
      }
    }}>
    <div className="bp-inner">
      <header className="bp-bar">
        <h1><Network size={21}/>{t.title}</h1><span>{title||t.tagline}</span>
        <button type="button" disabled={!past.length} title={t.undo} aria-label={t.undo} onClick={()=>history(true)}><Undo2 size={15}/></button>
        <button type="button" disabled={!future.length} title={t.redo} aria-label={t.redo} onClick={()=>history(false)}><Redo2 size={15}/></button>
        <button type="button" className="bp-close" onClick={exit} title={t.dismiss} aria-label={t.dismiss}><X size={18}/></button>
      </header>
      {changed&&<p role="alert">{t.changed}</p>}
      {mode==="notes"?<div className="bp-start"><section className="bp-intro">
        {steps.length>0&&<button type="button" onClick={()=>show("map")}><ArrowLeft size={15}/>{t.back}</button>}
        <h2>{steps.length?t.add:t.startTitle}</h2>
        <p>{t.blank}</p>
        <label>{t.lines}<textarea className="bp-notes" rows={6} placeholder={t.paste} value={notes} onChange={e=>{setNotes(e.target.value);warn("");}}/></label>
        <div className="bp-actions">
          <button type="button" aria-pressed={series} onClick={()=>sequence(true)}>{t.after}</button>
          <button type="button" aria-pressed={!series} onClick={()=>sequence(false)}>{t.parallel}</button>
          <button type="button" className="bp-go" disabled={!added.length||added.length+steps.length>stepLimit} onClick={()=>append(added)}>
            {t.use} · {added.length}<ArrowRight size={15}/></button>
        </div>
        {added.length+steps.length>stepLimit&&<p role="alert">{t.limit}</p>}
        <div className="bp-choices">
          {existing.length>0&&<button type="button" className="bp-existing" onClick={()=>append(existing.slice(0,stepLimit-steps.length))}>
            <GitBranch size={15}/>{t.existing} · {Math.min(existing.length,stepLimit-steps.length)}/{existing.length}</button>}
          {!steps.length&&<button type="button" className="bp-example" onClick={()=>append(sample)}><Sparkles size={16}/>{t.example}</button>}
          <button type="button" className="bp-blank" onClick={()=>{append([{id:firstId,title:"",days:1,after:[]}]);name(true);}}>
            <Plus size={14}/>{t.solo}</button>
        </div>
      </section>
      {!steps.length&&preview.length<=stepLimit&&<BlueprintPreview steps={preview} start={today} accept={()=>append(preview)}
        label={added.length?t.use:existing.length?t.existing:t.example}/>}
      </div>:mode==="outline"?<section className="bp-intro">
        <button type="button" onClick={()=>show("map")}><ArrowLeft size={15}/>{t.back}</button>
        <h2>{t.content}</h2>
        <p>{t.explain}</p>
        <textarea ref={text} aria-label={t.content} readOnly value={merged} rows={10}/>
        <p className="bp-limit">{merged.length} / {limit} {t.chars}</p>
        <p>{t.only} {items&&onApply&&t.ask}</p>
        {original.malformed&&<p role="alert">{t.mixed}</p>}
        {!fits&&<p role="alert">{t.many}</p>}
        <div className="bp-actions">
          <button type="button" onClick={copy}><ClipboardCopy size={16}/>{t.copy}</button>
          {onApply&&<button type="button" className="bp-go" disabled={busy||changed||!fits||!valid||original.malformed||merged===description}
            onClick={()=>{onApply(merged);close();}}>{items?t.changes:original.steps.length?t.update:t.write}<ArrowRight size={15}/></button>}
        </div>
        {copied&&<p role="status">{copied}</p>}
      </section>:current&&<>
        <div className="bp-metrics">
          <div><span>{t.steps}</span><b>{steps.length}</b></div>
          <div><span>{t.days}</span><b>{flow.total}</b></div>
          <div><span>{t.finish}</span><b>{date(flow.finish)}</b></div>
          {margin!=null&&dueDate&&<div data-late={margin<0}><span>{t.due} · {date(dueDate)}</span>
            <b>{margin===0?t.fits:margin===1?t.oneEarly:margin===-1?t.oneLate:Math.abs(margin)+" "+(margin<0?t.late:t.early)}</b></div>}
          <button type="button" disabled={!canAdd||comparing} className="bp-add" onClick={()=>show("notes")}><Plus size={15}/>{t.add}</button>
        </div>
        {conflicts.length>0&&<section className="bp-capacity">
          <div><strong>{comparing?t.balanced:t.collide}</strong><p>{t.restriction}</p></div>
          {comparing?<><span>{base.total} → {suggested.total} {t.delay} · {leveled.reduce((n,s,i)=>n+s.after.length-steps[i].after.length,0)} {t.links}</span>
            <button type="button" onClick={()=>compare(false)}>{t.previous}</button>
            <button type="button" className="bp-go" disabled={busy} onClick={()=>change(leveled,id)}>{t.keep}</button></>:<>
            <div className="bp-crew">{Array.from(team,([person,label])=><button key={person} type="button"
              aria-pressed={traced===person} onClick={()=>{
                const pair=conflicts.find(c=>c.person===person)!;
                trace(traced===person?undefined:person);choose(pair.from);connect(false);slip(0);seek(0);play(false);
              }}>{label}</button>)}</div>
            <button type="button" className="bp-balance" disabled={busy} onClick={()=>{reset();compare(true);}}>{t.balance}<GitBranch size={15}/></button>
          </>}
        </section>}
        <div className="bp-work">
          <div className="bp-board">
            <div className="bp-toolbar"><p>{comparing?t.balanced:linking?t.connect:t.draw}</p>
              <button type="button" disabled={comparing} className="bp-link" aria-pressed={linking} onClick={()=>{connect(!linking);warn("");}}><Link2 size={15}/>{t.combine}</button></div>
            <BlueprintMap slots={flow.slots} day={now} selected={id} connecting={linking} onLink={link} onSelect={select} affected={affected}
              conflicts={comparing||shift?[]:visibleConflicts}/>
            <div className="bp-legend">{labels.map((label,i)=>(i!==3||shift>0)&&<span key={label}><i style={{background:palette[i]}}/>{label}</span>)}</div>
            <div className="bp-play">
              <button type="button" onClick={()=>{if(now===flow.total)seek(0);play(!playing);}} disabled={!flow.total}
                title={playing?t.stop:t.play} aria-label={playing?t.stop:t.play}>{playing?<Pause size={16}/>:<Play size={16}/>}</button>
              <input aria-label={t.day} type="range" min={0} max={flow.total||1} value={now} disabled={!flow.total} onChange={e=>{play(false);seek(e.currentTarget.valueAsNumber);}}/>
              <output>{now?t.day+" "+now+" · "+date(dayString(dayIndex(today)+now-1)):t.before+" · "+date(today)}</output>
            </div>
          </div>
          <fieldset className="bp-editor" disabled={comparing}>
            <header><h2>{t.steps} · {steps.findIndex(s=>s.id===id)+1}/{steps.length}</h2>
              <button type="button" className="bp-delete" aria-label={t.remove} title={t.remove} onClick={()=>change(withoutStep(steps,id))}><Trash2 size={14}/></button>
            </header>
            <label>{t.titleLabel}
              <input ref={input} value={current.title} placeholder={t.name} onChange={e=>edit({title:e.target.value},true)} onBlur={()=>{editing.current=null;}}/>
            </label>
            {!valid&&<p role="alert">{t.invalid}</p>}
            <div className="bp-length"><span>{t.duration}</span>
              <button type="button" aria-label="−" disabled={current.days<=1} onClick={()=>edit({days:current.days-1})}><Minus size={13}/></button>
              <input type="number" aria-label={t.duration} min={1} max={dayLimit} value={current.days} onFocus={e=>e.currentTarget.select()}
                onChange={e=>edit({days:Math.max(1,Math.min(dayLimit,Math.floor(e.target.valueAsNumber)||1))})}/>
              <button type="button" aria-label="+" disabled={current.days>=dayLimit} onClick={()=>edit({days:current.days+1})}><Plus size={13}/></button>
            </div>
            <div className="bp-needs"><h3>{t.wait}</h3>
              {steps.length>1?<div>{steps.map((s,i)=>s.id!==id&&<button type="button" key={s.id} aria-pressed={current.after.includes(s.id)}
                title={s.title} onClick={()=>link(s.id,id)}>{current.after.includes(s.id)&&<Check size={12}/>}{i+1} · <span>{s.title||t.name}</span></button>)}</div>:<p>{t.none}</p>}
            </div>
            {error&&<p role="alert">{error}</p>}
            <div className="bp-extend">
              <button type="button" onClick={()=>add(false)} disabled={!canAdd}><ArrowRight size={13}/>{t.forward}</button>
              <button type="button" onClick={()=>add(true)} disabled={!canAdd}><GitBranch size={13}/>{t.side}</button>
            </div>
            {!comparing&&current.end>0&&<div className="bp-whatif">
              <label>{t.slip}<b>+{shift}</b><input type="range" min={0} max={14} value={shift} onChange={e=>{slip(e.currentTarget.valueAsNumber);seek(0);play(false);}}/></label>
              <p>{shift?t.impact+" · +"+(flow.total-base.total):t.buffer+" · "+actual?.slack}
                {shift>0&&<button type="button" title={t.reset} aria-label={t.reset} onClick={()=>slip(0)}><RotateCcw size={13}/></button>}</p>
            </div>}
            {items&&<div className="bp-real">
              {current.actual&&onOpen?<><p>{t.match} · {status(current.actual.status)}</p>
                <button type="button" disabled={busy} onClick={()=>{close(steps);onOpen(current.actual!.id);}}>{t.open}<ArrowUpRight size={15}/></button></>:
                current.ambiguous?<p>{t.ambiguous}</p>:newTarget&&<button type="button" disabled={busy||!valid||changed} onClick={prepare}>
                  {t.prepare} · {date(actual.finish)}<ArrowRight size={15}/></button>}
            </div>}
          </fieldset>
        </div>
        <div className="bp-ready"><strong>{t.available} · {ready.length}</strong>
          {ready.map(s=><button type="button" key={s.id} aria-pressed={id===s.id} onClick={()=>{connect(false);choose(s.id);slip(0);}}>{s.title||t.name}</button>)}
          {focus&&targets.length>0&&!comparing&&<button type="button" className="bp-focus" disabled={busy}
            onClick={()=>{focus.addToPlan(targets);close(steps);focus.openPlan();}}>{t.focus} · {targets.length}<ArrowUpRight size={15}/></button>}
        </div>
        <footer><div><p>{shift?t.project:t.note}</p><p>{items&&base.slots.some(s=>s.actual)?t.found:t.draft}</p></div>
          <button type="button" disabled={!valid||comparing} className="bp-go" onClick={()=>show("outline")}><FileText size={15}/>{t.review}</button>
        </footer>
      </>}
    </div>
  </dialog>,document.body);
}
