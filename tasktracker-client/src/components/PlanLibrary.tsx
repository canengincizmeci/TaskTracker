import { useEffect, useId, useRef, useState, type CSSProperties } from "react";
import {
  ArrowLeft, Bookmark, BookmarkPlus, Check, ChevronRight, CirclePause, Clock3, HardDrive,
  ListPlus, LoaderCircle, Orbit, Play, RotateCcw, Trash2,
} from "lucide-react";
import { useLocale } from "../i18n/localeContext";
import { focusColors } from "./focusArcs";
import { secondsLeft, type FocusPlan, type FocusBlock } from "./focusPlan";
import { focusPlanLimit } from "./focusSession";
import { useLibraryText } from "./planLibraryCopy";
import { libraryLimit, maxPlanName, validPlanName, type SavedPlan } from "./planLibraryStore";
import { resolvePlan, type SavedBlock } from "./resolvePlan";
import type { PlanLibraryController } from "./usePlanLibrary";
import "../styles/plan-library.css";

type Props={library:PlanLibraryController;plan:FocusPlan;now:number;onClose:()=>void};
type Preview=Awaited<ReturnType<typeof resolvePlan>>;

function clock(seconds:number) {
  const hh=Math.floor(seconds/3600), mm=Math.floor(seconds/60)%60;
  return (hh?hh+":":"")+String(mm).padStart(2,"0")+":"+String(seconds%60).padStart(2,"0");
}
const total=(blocks:readonly SavedBlock[])=>blocks.reduce((sum,b)=>sum+b.seconds,0);
const ink=(i:number)=>focusColors[i%focusColors.length];

// One world per block. Diameters encode duration, luminous rims show time
// already spent. The matching list remains usable at every viewport size.
function Route({blocks,skipped,toggle}:{blocks:FocusBlock[];skipped?:Set<string>;toggle?:(path:string)=>void}) {
  const id=useId();
  const t=useLibraryText();
  const [active,setActive]=useState(-1);
  const x=(i:number)=>blocks.length<=1?295:295+(i/(blocks.length-1)-.5)*Math.min(480,(blocks.length-1)*138);
  const y=(i:number)=>85+35*Math.cos(x(i)*.015);
  return <div className="pl-route">
    <svg viewBox="0 0 590 165" aria-hidden="true">
      <defs>
        <radialGradient id={id} cx=".24" cy=".25" r=".8">
          <stop stopColor="white" stopOpacity=".95"/><stop offset=".36" stopColor="white" stopOpacity="0"/>
          <stop offset=".87" stopColor="#071431" stopOpacity=".9"/><stop offset="1" stopColor="#020d24" stopOpacity=".52"/>
        </radialGradient>
        <linearGradient id={id+"-s"}>
          <stop stopColor="#4addff" stopOpacity="0"/><stop offset=".45" stopColor="#6fdfff"/>
          <stop offset=".7" stopColor="#c0aaff"/><stop offset="1" stopColor="#bdb3ff" stopOpacity="0"/>
        </linearGradient>
      </defs>
      {Array.from({length:6},(_,j)=><polyline key={j} fill="none" stroke={"url(#"+id+"-s)"}
        points={Array.from({length:81},(_,i)=>[i*7.4,85+35*Math.cos(i*7.4*.015)+j*6]).join(" ")}
        strokeWidth={j ? .7 : 2} opacity={j ? .22 : .95}/>)}
      {blocks.map((b,i)=>{
        const r=Math.min(blocks.length>8?16:25,9+Math.sqrt(b.minutes)*2);
        return <g key={b.path} transform={"translate("+x(i)+" "+y(i)+")"}
          onPointerEnter={()=>setActive(i)} onPointerLeave={()=>setActive(-1)}
          className={toggle?"pl-pick":undefined} data-off={skipped?.has(b.path)}
          onClick={()=>toggle?.(b.path)}>
          <title>{b.title}</title>
          <circle r={Math.min(30,230/Math.max(blocks.length-1,1))} fill="transparent"/>
          <g className="pl-world" data-active={active===i} style={{"--ink":ink(i)} as CSSProperties}>
            <circle r={r} fill={ink(i)}/><circle r={r} fill={"url(#"+id+")"}/>
            {i%3===1&& <ellipse rx={r*1.58} ry={r*.31} transform="rotate(-25)" fill="none" stroke={ink(i)} strokeWidth="2"/>}
            <circle r={r+5} fill="none" stroke={ink(i)} opacity=".38"/>
            <circle r={r+5} fill="none" stroke={ink(i)} strokeWidth="3" transform="rotate(-90)"
              pathLength="1" strokeDasharray="1" strokeDashoffset={b.seconds/(60*b.minutes)}/>
            <text fill={ink(i)} y={-r-12} textAnchor="middle">{i+1}</text>
          </g>
        </g>;
      })}
    </svg>
    {!!blocks.length && <ol onPointerLeave={()=>setActive(-1)} tabIndex={!toggle&&blocks.length>3?0:undefined} aria-label={t.blocks}>
      {blocks.map((b,i)=>{
        const off=!!skipped?.has(b.path);
        const row=<><span style={{color:ink(i)}}>{String(i+1).padStart(2,"0")}</span>
          <strong>{b.title}</strong><time>{b.seconds?clock(b.seconds):t.done}</time></>;
        return <li key={b.path} onPointerEnter={()=>setActive(i)} data-off={off}>
          {toggle?<button type="button" aria-pressed={!off} className="pl-select"
            aria-keyshortcuts="ArrowUp ArrowDown Home End"
            onKeyDown={e=>{
              if(e.metaKey||e.ctrlKey||e.altKey||e.shiftKey)return;
              const next=e.key==="Home"?0:e.key==="End"?blocks.length-1:
                e.key==="ArrowDown"?i+1:e.key==="ArrowUp"?i-1:undefined;
              if(next===undefined)return;
              e.preventDefault();
              e.currentTarget.closest("ol")?.querySelectorAll<HTMLButtonElement>(".pl-select")[next]?.focus();
            }}
            onFocus={()=>setActive(i)} onBlur={()=>setActive(-1)} onClick={()=>toggle(b.path)}>
            <i>{!off&&<Check size={12}/>}</i>{row}
          </button>:row}
        </li>;
      })}
    </ol>}
  </div>;
}

function Follow({value,onChange}:{value:boolean;onChange:(value:boolean)=>void}) {
  const t=useLibraryText();
  return <label className="pl-check"><input type="checkbox" className="pl-follow" checked={value}
    onChange={e=>onChange(e.currentTarget.checked)}/><span>{t.follow}{value&&<small>{t.detail}</small>}</span></label>;
}

function Current({library,plan,now}:{library:PlanLibraryController;plan:FocusPlan;now:number}) {
  const t=useLibraryText();
  const [name,rename]=useState("");
  const [track,follow]=useState(false);
  const [saved,setSaved]=useState("");
  const label=name.trim();
  const issue=library.count>=libraryLimit?t.full:!validPlanName(label)?label?t.invalid:"":
    library.entries.some(p=>p.name===label)?t.duplicate:"";
  const blocks=plan.blocks.map(b=>({...b,seconds:secondsLeft(b,now)}));
  return <>
    <h3><Orbit size={18}/>{t.current}<time>{clock(total(blocks))}</time></h3>
    <Route blocks={blocks}/>
    {blocks.length ? <form onSubmit={e=>{
      e.preventDefault();
      if(!issue && label && library.save(label,track)){
        setSaved(label);rename("");follow(false);
      }
    }}>
      <label className="pl-label">{t.name}
        <input className="pl-name" value={name} maxLength={maxPlanName} placeholder={t.placeholder} autoComplete="off"
          onChange={e=>{rename(e.currentTarget.value);setSaved("");}}/>
      </label>
      <Follow value={track} onChange={follow}/>
      <button className="pl-primary pl-save" type="submit" disabled={!label||!!issue||!library.enabled}>
        <BookmarkPlus size={16}/>{t.save}
      </button>
      <div role="status">{issue||!!saved&&<span className="pl-success"><Check size={14}/>{t.saved} · {saved}</span>}</div>
    </form>:<p>{t.empty}</p>}
  </>;
}

function Inspect({entry,library,plan,onClose}:Props&{entry:SavedPlan}) {
  const t=useLibraryText();
  // This preview is keyed by saved revision. Clock updates to other plans
  // must not restart validation or interrupt the user's selection.
  const [snapshot]=useState(entry.blocks);
  const [skipped,skip]=useState(()=>new Set<string>());
  const [attempt,retry]=useState(0);
  const [result,setResult]=useState<Preview>();
  const [changed,setChanged]=useState(false);
  const [busy,setBusy]=useState(true);
  const [fresh,reset]=useState(false);
  const [track,follow]=useState(false);
  const [confirmation,confirm]=useState<"restore"|"resume">();
  const pending=useRef<AbortController|null>(null);
  useEffect(()=>{
    const controller=new AbortController();
    pending.current=controller;
    resolvePlan(snapshot,controller.signal).then(data=>{
      if(!controller.signal.aborted)setResult(data);
    }).catch(()=>{
      if(!controller.signal.aborted)setResult(undefined);
    }).finally(()=>{if(!controller.signal.aborted)setBusy(false);});
    return ()=>pending.current?.abort();
  },[snapshot,attempt]);
  const space=focusPlanLimit-plan.blocks.length;
  const existing=new Set(plan.blocks.map(b=>b.path));
  const blocks=(result?.blocks??[]).map(b=>fresh?{...b,seconds:b.minutes*60}:b);
  const chosen=blocks.filter(b=>!skipped.has(b.path));
  const all=chosen.length===blocks.length;
  const additions=chosen.filter(b=>!existing.has(b.path)).slice(0,space);
  const replace=!!plan.blocks.length || !!plan.solo.deadline;
  function toggle(path:string){
    const next=new Set(skipped);
    if(next.has(path))next.delete(path);
    else next.add(path);
    skip(next);
    follow(false);
  }

  async function choose(mode:"restore"|"resume"|"merge") {
    if(!result || busy || result.failed || !chosen.length)return;
    if(mode!=="merge"&&replace&&!confirmation){confirm(mode);return;}
    // Access or the active review can change while a preview is open.
    // Re-resolve before replacing anything, then ask again if the plan differs.
    const controller=new AbortController();
    pending.current=controller;
    setBusy(true);setChanged(false);confirm(undefined);
    try {
      const verified=await resolvePlan(entry.blocks,controller.signal);
      if(controller.signal.aborted)return;
      if(verified.failed || JSON.stringify(verified.blocks)!==JSON.stringify(result.blocks)){
        setResult(verified);setChanged(true);return;
      }
      if(mode==="merge")plan.dispatch({type:"merge",blocks:additions});
      else {
        const first=mode==="resume"?Math.max(0,chosen.findIndex(b=>b.seconds>0)):0;
        const remaining=[...chosen.slice(first),...chosen.slice(0,first)];
        library.follow(track && all && !result.unavailable ? entry:undefined);
        plan.dispatch({type:"restore",blocks:remaining,resume:mode==="resume"});
      }
      onClose();
    } catch {
      if(!controller.signal.aborted)setResult(undefined);
    } finally {
      if(!controller.signal.aborted)setBusy(false);
    }
  }

  return <>
    <h3><Bookmark size={18}/>{entry.name}{!!blocks.length&&<time>{clock(total(chosen))}</time>}</h3>
    {busy ? <p role="status"><LoaderCircle className="pl-spinner" size={15}/>{t.checking}</p>
      : !result || result.failed ? <div role="alert">{t.verify}
        <button type="button" onClick={()=>{setBusy(true);retry(attempt+1);}}><RotateCcw size={14}/>{t.retry}</button>
      </div>:<>
        {changed&&<p role="status">{t.changed}</p>}
        {!!result.unavailable&&<p className="pl-warning">{t.unavailable} · {result.unavailable}</p>}
        {!blocks.length?<p>{t.noAccess}</p>:<>
          <Route blocks={blocks} skipped={skipped} toggle={confirmation || (blocks.length===1 && all) ? undefined : toggle}/>
          {confirmation?<div className="pl-confirmation">
            <p>{t.active}</p><div className="pl-actions">
              <button type="button" onClick={()=>confirm(undefined)}>{t.cancel}</button>
              <button type="button" className="pl-confirm pl-primary" onClick={()=>void choose(confirmation)}>
                {confirmation==="restore"?t.confirm:t.confirmResume}
              </button>
            </div>
          </div>:<>
            {blocks.length>1&&<div className="pl-picker">
              <span role="status">{t.choose} · {chosen.length}/{blocks.length}</span>
              <button type="button" onClick={()=>{follow(false);skip(new Set(all ? blocks.map(b=>b.path) : []));}}>
                {all?t.clear:t.all}
              </button>
            </div>}
            <div className="pl-options">
              <label className="pl-check"><input className="pl-fresh" type="checkbox" checked={fresh}
                onChange={e=>reset(e.currentTarget.checked)}/>{t.reset}</label>
              {all&&!result.unavailable&&<Follow value={track} onChange={follow}/>}
            </div>
            <div className="pl-actions">
              <button type="button" className="pl-restore" disabled={!chosen.length} onClick={()=>void choose("restore")}><CirclePause size={15}/>{t.restore}</button>
              <button type="button" className="pl-primary pl-resume" disabled={!total(chosen)}
                onClick={()=>void choose("resume")}><Play size={14}/>{t.resume}</button>
              {replace&&!!additions.length&&<button type="button" className="pl-merge" title={t.mergeHint}
                onClick={()=>void choose("merge")}><ListPlus size={16}/>{t.merge} · {additions.length}</button>}
            </div>
            <p>{!chosen.length?t.pick:total(chosen)?t.paused:t.completed}</p>
          </>}
        </>}
      </>}
  </>;
}

export default function PlanLibrary(props:Props) {
  const t=useLibraryText();
  const {language}=useLocale();
  const {library,onClose}=props;
  const {entries,trackingId}=library;
  const [preview,pick]=useState<string>();
  const [removing,remove]=useState<string>();
  const panel=useRef<HTMLElement>(null);
  const current=entries.find(p=>p.id===preview && p.id!==trackingId);
  const date=new Intl.DateTimeFormat(language,{month:"short",day:"numeric",hour:"2-digit",minute:"2-digit",hourCycle:"h23"});
  function show(id?:string) {
    remove(undefined);
    pick(id);
    requestAnimationFrame(()=>{
      panel.current?.focus({preventScroll:true});
      panel.current?.scrollIntoView({block:"nearest"});
    });
  }
  return <section className="pl-library" aria-label={t.title}>
    <div className="pl-head">
      <div><button type="button" className="pl-back" onClick={onClose}><ArrowLeft size={14}/>{t.back}</button>
        <h2>{t.title}<b>{entries.length}</b></h2></div>
      <small><HardDrive size={16}/>{t.local}</small>
    </div>
    {library.error&&<div role="alert">{library.error}
      <button type="button" onClick={library.retry}><RotateCcw size={15}/>{t.retry}</button>
    </div>}
    {!library.enabled&&<p>{t.signIn}</p>}
    {library.tracking&&<div className="pl-tracking">
      <span>{t.live} · {library.tracking}</span>
      <button type="button" onClick={()=>library.follow()}>{t.stop}</button>
    </div>}
    <div className="pl-grid">
      <section className="pl-panel" tabIndex={-1} ref={panel}>
        {current?<><button type="button" className="pl-back" onClick={()=>show()}><ArrowLeft size={14}/>{t.current}</button>
          <Inspect {...props} key={current.id+"-"+current.savedAt} entry={current}/></>
          :<Current {...props}/>}
      </section>
      <div className="pl-shelf">
        {!entries.length?<div className="pl-empty">
          <BookmarkPlus size={34}/><h3>{t.nothing}</h3><p>{t.hint}</p>
        </div>:<div className="pl-cards">
          {entries.map(entry=>{
            const live=entry.id===trackingId;
            return <article key={entry.id} data-picked={current===entry}>
              <button className="pl-review" type="button" aria-pressed={current===entry}
                onClick={()=>show(live?undefined:entry.id)}>
                <strong>{entry.name}</strong>
                <small>{date.format(entry.savedAt)} · {t.blocks} {entry.blocks.length}</small>
                <span><Clock3 size={13}/>{clock(total(entry.blocks))}</span>
                <b>{live?t.live:t.preview}<ChevronRight size={14}/></b>
                <i aria-hidden="true">{entry.blocks.map((block,i)=><i key={block.path} style={{
                  flexGrow:block.minutes,background:ink(i),opacity:block.seconds ? .95 : .3,
                }}/>)}</i>
              </button>
              <button type="button" className="pl-remove" title={t.remove} aria-label={t.remove+" · "+entry.name}
                onClick={()=>remove(entry.id)}><Trash2 size={15}/></button>
              {removing===entry.id&&<div className="pl-delete">
                <p>{t.deletePrompt}</p>
                <div className="pl-actions">
                  <button type="button" onClick={()=>remove(undefined)}>{t.keep}</button>
                  <button type="button" className="pl-confirm-delete" onClick={()=>{
                    if(library.remove(entry))remove(undefined);
                  }}>{t.confirmDelete}</button>
                </div>
              </div>}
            </article>;
          })}
        </div>}
        <p className="pl-privacy">{t.privacy}</p>
      </div>
    </div>
  </section>;
}
