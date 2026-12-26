import { lazy, Suspense, useEffect, useLayoutEffect, useMemo, useRef, useState, type CSSProperties } from "react";
import { createPortal } from "react-dom";
import { ArrowLeft, ArrowUpRight, Bookmark, BookmarkCheck, ChevronLeft, ChevronRight, CircleHelp, FileText, Hourglass, MessagesSquare,
  MessageSquareQuote, Pause, Play, Radio, Search, X } from "lucide-react";
import { useLocale } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { normalizeText, textCapacityIssue } from "../validation/text";
import { validationContract } from "../validation/contract.generated";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import type {TaskMessage} from "../types/taskCollaboration";
import type {TaskAttachment} from "../types/taskAttachment";
import { appendQuotes, arrangeSignals, excerpt, extendRange, filtered, longestGap, sameMessages, signals, type SignalMode, type SignalRange } from "./discussionSignal";
import {useSignalText} from "./useSignalText";
import "../styles/signal-map.css";

const Sky=lazy(()=>import("../features/nexus-3d/SignalSky"));
type Props={
  messages:TaskMessage[];files:TaskAttachment[];draft:string;locked:boolean;initial?:number;picked:Set<number>;
  update:(next:Set<number>)=>void;jump:(id:number)=>void;insert:(text:string)=>void;close:()=>void;
};
const modes=["all","questions","assets","collection"] as const;
const ink=(hue:string)=>({"--sm-ink":hue} as CSSProperties);

export default function SignalMap({messages,files,draft,locked,initial,picked,update,jump,insert,close}:Props){
  const {language}=useLocale();
  const t=useSignalText();
  const dialog=useRef<HTMLDialogElement>(null);
  const stage=useRef<HTMLDivElement>(null);
  const cursor=useRef<{id:number;first:number;last:number;startX:number;startY:number;moved:boolean;frame:number[]} | null>(null);
  const keyRange=useRef<SignalRange|undefined>(undefined);
  const focusPlanet=useRef(false);
  const [shifted,showChange]=useState(false);
  const [context,remember]=useState<{mode:SignalMode;query:string;sender:number|null;id:number}>();
  const [span,setSpan]=useState(12);
  const [id,select]=useState<number|undefined>(initial);
  const [origin,setOrigin]=useState<number>();
  const [mode,setMode]=useState<SignalMode>("all");
  const [sender,person]=useState<number|null>(null);
  const [query,search]=useState("");
  const [brush,setBrush]=useState<number[]>([]);
  const [animate,setAnimate]=useState(()=>!prefersReducedMotion());
  const [failed,fail]=useState(()=>!detectWebGLSupport()||typeof ResizeObserver!=="function"||typeof IntersectionObserver!=="function");
  const {people,steps}=useMemo(()=>signals(messages,files,language),[messages,files,language]);
  const matches=useMemo(()=>filtered(steps,language,query,sender,mode,picked),[steps,language,query,sender,mode,picked]);
  const pile=steps.filter(s=>picked.has(s.message.id));
  const found=matches.findIndex(s=>s.message.id===id);
  const current=found<0?matches.length-1:found;
  const entry=matches[current];
  const {points,start}=useMemo(()=>arrangeSignals(matches,current,span,origin),[matches,current,span,origin]);
  const nextDraft=appendQuotes(draft,pile,language);
  const invalid=!!textCapacityIssue(nextDraft,"discussion");
  const selectedId=entry?.message.id;
  const available=pile.length>0&&!invalid&&!locked;
  const canExpand=entry && (mode!=="all"||sender!=null||!!query.trim());
  const pause=useMemo(()=>canExpand||context?null:longestGap(messages),[canExpand,context,messages]);
  const pauseX=pause&&pause.index>start&&pause.index<start+points.length?(pause.index-start)/points.length:-1;
  const gapLabel=useMemo(()=>{
    if(!pause)return "";
    const unit=(n:number,u:string)=>n?new Intl.NumberFormat(language,{style:"unit",unit:u,unitDisplay:"narrow"}).format(n):"";
    return [unit(Math.floor(pause.minutes/1440),"day"),unit(Math.floor(pause.minutes%1440/60),"hour"),unit(pause.minutes%60,"minute")].filter(Boolean).join(" ");
  },[language,pause]);
  const reset=()=>{setMode("all");person(null);search("");remember(undefined);};
  function toggleContext(){
    if(context){
      setMode(context.mode);person(context.sender);search(context.query);
      select(context.id);remember(undefined);
    }else if(entry){
      reset();
      remember({mode,query,sender,id:selectedId});
      select(selectedId);
    }
    setOrigin(undefined);
    focusPlanet.current=true;
  }
  const toggle=(n:number)=>{
    const set=new Set(pile.map(s=>s.message.id));
    if(set.has(n))set.delete(n);else set.add(n);
    update(set);
  };
  const include=(from:number,to:number,keyboard=false)=>{
    const range=extendRange(matches,picked,from,to,keyboard?keyRange.current:undefined);
    keyRange.current=keyboard?range:undefined;
    update(range.picked);
  };
  const seek=(index:number,moveFocus=false)=>{
    const item=matches[Math.min(matches.length-1,Math.max(0,index))];
    if(!item)return;
    setOrigin(start);
    select(item.message.id);
    focusPlanet.current=moveFocus;
  };
  useLayoutEffect(()=>{
    const modal=dialog.current!;
    modal.showModal();
    return ()=>modal.close();
  },[]);
  useLayoutEffect(()=>{
    if(!focusPlanet.current)return;
    focusPlanet.current=false;
    const button=stage.current?.querySelector<HTMLButtonElement>(".sm-node[tabindex='0']")
      ??dialog.current?.querySelector<HTMLButtonElement>(".sm-none button");
    button?.focus({preventScroll:true});
  });
  useEffect(()=>{
    const width=()=>{
      const w=dialog.current?.clientWidth??window.innerWidth;
      setSpan(w<460?6:w<720?8:w<980?10:14);
    };
    width();window.addEventListener("resize",width);
    return ()=>window.removeEventListener("resize",width);
  },[]);
  const pointAt=(x:number)=>{
    const b=stage.current!.getBoundingClientRect();
    return Math.min(points.length-1,Math.max(0,Math.floor((x-b.x)/b.width*points.length)));
  };
  const cancel=()=>{cursor.current=null;setBrush([]);};
  function activeDrag(id:number){
    const drag=cursor.current;
    if(!drag||drag.id!==id)return;
    if(sameMessages(drag.frame,points))return drag;
    // A live update displaced the pointer targets before the user committed.
    cancel();showChange(true);
  }
  const clock=(value:string)=>formatDate(value,{hour:"2-digit",minute:"2-digit",hourCycle:"h23"},language);
  const date=(value:string)=>formatDate(value,{month:"short",day:"numeric"},language);
  const fallback=<svg className="sm-static" viewBox="0 0 1000 300" preserveAspectRatio="none" aria-hidden="true">
    {points.slice(1).map((p,i)=>{
      const q=points[i];const mid=500*(p.x+q.x);
      return <path key={p.message.id} stroke={q.hue} fill="none" strokeWidth={2} opacity={.78}
        d={`M${1000*q.x} ${300*q.y} C${mid} ${300*q.y} ${mid} ${300*p.y} ${1000*p.x} ${300*p.y}`}/>;
    })}
  </svg>;
  return createPortal(<dialog className="sm" ref={dialog} aria-label={t.title} onCancel={e=>{e.preventDefault();close();}}
    onPointerDownCapture={()=>{keyRange.current=undefined;showChange(false);}}
    onKeyDownCapture={e=>{
      if(!e.shiftKey)keyRange.current=undefined;
      if(shifted)showChange(false);
    }}
    onKeyDown={e=>{
      e.stopPropagation();
      if(e.key==="Escape"){e.preventDefault();if(cursor.current)cancel();else close();}
    }}>
    <div className="sm-space">
      <header className="sm-top">
        <h2><Radio size={24}/>{t.title}</h2>
        <small>{t.messages} · {steps.length} &nbsp; / &nbsp; {t.people} · {people.size}</small>
        {!failed&&<button type="button" aria-label={animate?t.pause:t.play} title={animate?t.pause:t.play} onClick={()=>setAnimate(!animate)}>
          {animate?<Pause size={16}/>:<Play size={16}/>}</button>}
        <button type="button" aria-label={t.close} onClick={close}><X size={19}/></button>
      </header>
      <div className="sm-controls" onChange={()=>remember(undefined)}>
        <label><Search size={16}/><input value={query} placeholder={t.search} aria-label={t.search} maxLength={200}
          onChange={e=>search(e.target.value)}/>
          {query&&<button type="button" aria-label={t.clearSearch} onClick={()=>{remember(undefined);search("");}}><X size={14}/></button>}</label>
        <select value={sender??""} onChange={e=>person(e.target.value?Number(e.target.value):null)} aria-label={t.people}>
          <option value="">{t.everyone}</option>
          {Array.from(people,([id,p])=><option key={id} value={id}>{p.name} · {p.count}</option>)}
        </select>
        <div className="sm-modes">{modes.map(key=><button key={key} type="button" data-filter={key} onClick={()=>{remember(undefined);setMode(key);}}
          title={key==="questions"?t.hint:t[key]} aria-pressed={mode===key}>
          {key==="questions"?<CircleHelp size={15}/>:key==="assets"?<FileText size={15}/>:key==="collection"?<Bookmark size={15}/>:null}
          {t[key]}{key==="collection"&&<b>{pile.length}</b>}
        </button>)}</div>
      </div>
      {entry?<div className="sm-sky">
        <div className="sm-legend">
          {Array.from(new Set(points.map(p=>p.message.senderUserId)),id=>
            <button key={id} type="button" style={ink(people.get(id)!.hue)}
              title={people.get(id)!.name} aria-pressed={sender===id} onClick={()=>{remember(undefined);person(sender===id?null:id);}}>
              <i/>{people.get(id)!.name}
            </button>)}
          {pause&&<button className="sm-gap" type="button" title={current===pause.index?t.before:t.after}
            aria-label={[t.pauseLength,gapLabel,current===pause.index?t.before:t.after].join(" · ")}
            onClick={()=>{
              seek(current===pause.index?pause.index-1:pause.index,true);
              setOrigin(Math.max(0,pause.index-Math.floor(span/2)));
            }}>
            <Hourglass size={13}/>{t.pauseLength} · {gapLabel}
          </button>}
        </div>
        <div className="sm-stage" ref={stage} role="group" aria-label={t.explain}
          onPointerDown={e=>{
            if(!e.isPrimary||e.button!==0)return;
            const first=pointAt(e.clientX);
            cursor.current={id:e.pointerId,first,last:first,moved:false,startX:e.clientX,startY:e.clientY,frame:points.map(p=>p.message.id)};
            e.currentTarget.setPointerCapture(e.pointerId);
          }}
          onPointerMove={e=>{
            const drag=activeDrag(e.pointerId);
            if(!drag)return;
            if(Math.hypot(e.clientX-drag.startX,e.clientY-drag.startY)<6&&!drag.moved)return;
            const next=pointAt(e.clientX);
            if(drag.moved&&next===drag.last)return;
            drag.moved=true;drag.last=next;
            setBrush(points.slice(Math.min(drag.first,next),Math.max(drag.first,next)+1).map(p=>p.message.id));
          }}
          onPointerUp={e=>{
            const drag=activeDrag(e.pointerId);
            if(!drag)return;
            const end=pointAt(e.clientX);
            if(drag.moved||end!==drag.first)include(start+drag.first,start+end);
            seek(start+end,true);cancel();
          }}
          onPointerCancel={cancel} onLostPointerCapture={cancel}>
          {failed ? fallback:<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
            <Sky points={points} picked={picked} brush={brush} selected={selectedId} paused={!animate} onFail={()=>fail(true)} pauseX={pauseX}/>
          </Suspense></NexusErrorBoundary>}
          {pauseX>0&&<div className="sm-gap-marker" style={{left:pauseX*100+"%"}} aria-hidden="true"><span>{gapLabel}</span></div>}
          {points.map(({message:m,hue,x,y,question,fileCount},i)=>{
            const marked=picked.has(m.id)||brush.includes(m.id);
            const description=(context?.id===m.id?t.thread+" · ":"")+[m.senderUserName,date(m.createdAt),clock(m.createdAt),m.content||t.attached].join(" · ");
            return <button type="button" data-id={m.id} key={m.id} className="sm-node" data-marked={marked}
              style={{...ink(hue),left:x*100+"%",width:100/points.length+"%","--y":100*y+"%"} as CSSProperties}
              title={description} data-origin={context?.id===m.id} aria-pressed={m.id===selectedId} aria-label={(marked?t.collection+" · ":"")+description}
              aria-keyshortcuts="ArrowRight ArrowLeft Shift+ArrowRight Shift+ArrowLeft Home End Enter Space" tabIndex={m.id===selectedId?0:-1}
              onClick={e=>{if(!e.detail)seek(start+i);}}
              onKeyDown={e=>{
                if(e.altKey||e.ctrlKey||e.metaKey)return;
                const index=start+i;
                const dest=e.key==="ArrowLeft"?index-1:e.key==="ArrowRight"?index+1:e.key==="Home"?0:e.key==="End"?matches.length-1:null;
                if(dest!=null){e.preventDefault();if(e.shiftKey)include(index,dest,true);seek(dest,true);}
                if(e.key===" "||e.key==="Enter"){
                  e.preventDefault();
                  if(e.repeat)return;
                  if(e.key==="Enter"){jump(m.id);return;}
                  if(mode==="collection"){
                    if(matches.length>1)seek(index===matches.length-1?index-1:index+1,true);
                    else dialog.current?.querySelector<HTMLButtonElement>('[data-filter="collection"]')?.focus();
                  }
                  toggle(m.id);
                }
              }}>
              {(i===0||date(m.createdAt)!==date(points[i-1].message.createdAt))&&<b>{date(m.createdAt)}</b>}
              <span>{marked?<BookmarkCheck size={15}/>:question?"?":fileCount?<FileText size={14}/>:Array.from(m.senderUserName.trim())[0]?.toLocaleUpperCase(language)}</span>
              <time>{clock(m.createdAt)}</time>
            </button>;
          })}
        </div>
        <div className="sm-seek">
          <button type="button" aria-label={t.back} onClick={()=>seek(current-1)} disabled={current===0}><ChevronLeft size={17}/></button>
          <time>{date(matches[0].message.createdAt)}</time>
          <input type="range" min={1} max={matches.length} value={current+1} aria-label={t.range} disabled={matches.length===1}
            onChange={e=>seek(e.target.valueAsNumber-1)}/>
          <button type="button" title={t.jump} aria-label={t.jump} onClick={()=>select(undefined)}>{date(matches.at(-1)!.message.createdAt)}</button>
          <strong>{current+1} / {matches.length}</strong>
          <button type="button" aria-label={t.next} onClick={()=>seek(current+1)} disabled={current===matches.length-1}><ChevronRight size={17}/></button>
        </div>
      </div>:<div className="sm-none"><strong>{t.none}</strong><button type="button" onClick={reset}>{t.reset}</button></div>}
      <div className="sm-info">
        {shifted?<span className="sm-shift" role="status">{t.shifted}</span>
          :context||canExpand?<button type="button" className="sm-context" onClick={toggleContext}>
            {context?<><ArrowLeft size={15}/>{t.backToResults}</>:<><MessagesSquare size={15}/>{t.context}</>}
          </button>:<span>{t.explain}</span>}
        <span>{t.keys}</span>
      </div>
      <div className="sm-bottom">
        {entry?<article className="sm-preview" style={ink(entry.hue)}>
          <header><span>{entry.message.senderUserName}</span><time>{date(entry.message.createdAt)} · {clock(entry.message.createdAt)}</time></header>
          <div aria-live="polite" key={selectedId}>
            <p>{entry.message.content}</p>
            {entry.fileCount>0 && <small><FileText size={14}/>{entry.files.join(", ")||t.attached+" · "+entry.fileCount}</small>}
          </div>
          <footer><button type="button" className="sm-pick" onClick={()=>toggle(selectedId)} aria-pressed={picked.has(selectedId)}>
            {picked.has(selectedId)?<><BookmarkCheck size={16}/>{t.remove}</>:<><Bookmark size={16}/>{t.choose}</>}</button>
            <button type="button" onClick={()=>jump(selectedId)} className="sm-jump">{t.open}<ArrowUpRight size={15}/></button>
          </footer>
        </article>:<article className="sm-preview"><p>{t.hint}</p></article>}
        <section className="sm-pile">
          <header><strong>{t.quote} · {pile.length}</strong>
            {pile.length>0&&<button type="button" onClick={()=>update(new Set())}>{t.clear}</button>}</header>
          {!pile.length?<p>{t.prompt} {t.only}</p>:<div className="sm-excerpts">
            {pile.map(s=><div key={s.message.id} style={ink(s.hue)}>
              <button type="button" onClick={()=>{reset();select(s.message.id);}}>{excerpt(s,language)}</button>
              <button type="button" aria-label={t.remove+" · "+s.message.senderUserName} onClick={()=>toggle(s.message.id)}><X size={14}/></button>
            </div>)}
          </div>}
          <footer><small title={t.limit} role="status">{locked?t.busy:invalid?t.warning:
            t.draft+" · "+normalizeText(nextDraft).length+" / "+validationContract.fields.discussion.max}</small>
            <button className="sm-insert" type="button" disabled={!available} onClick={()=>{if(available)insert(nextDraft);}}>
              <MessageSquareQuote size={16}/>{t.insert}
            </button></footer>
        </section>
      </div>
      <div className="sm-note">{t.hint} {t.limit}</div>
    </div>
  </dialog>,document.body);
}
