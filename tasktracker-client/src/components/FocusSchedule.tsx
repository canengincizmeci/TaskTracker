import { lazy, Suspense, useCallback, useEffect, useRef, useState, type CSSProperties } from "react";
import { ArrowLeft, Check, Clock3, Download, Lock, LockOpen, Pause, Play, ScanLine, Undo2 } from "lucide-react";
import { useLocale } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import { localCalendarDate } from "../utils/localCalendarDate";
import { downloadCalendar } from "../utils/focusCalendar";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import { arrange, arc, schedule } from "./schedule";
import type { FocusPlan } from "./focusPlan";
import "../styles/focus-schedule.css";

const Sky=lazy(()=>import("../features/nexus-3d/ScheduleSky"));
const en={
  title:"Schedule preview", back:"Back to timer", available:"Available time", starts:"Start", now:"Now",
  fits:"Fits", over:"over", space:"free", fit:"Fit to time", undo:"Original lengths", apply:"Apply to timer",
  lock:"Lock original duration", unlock:"Allow shortening", browse:"Jump to a block", started:"Already started", min:"min",
  guide:"Select a planet to lock its duration. Fit to time shortens the others proportionally, down to five minutes each.",
  active:"Started blocks keep their remaining time rounded up to the next minute.",
  empty:"All blocks have ended.", tooShort:"Minimum time with these locks", preview:"Preview only",
  include:"Include task titles", file:"Download .ics", exportHint:"Private calendar file. Uses generic titles by default.",
  invalid:"Choose a valid local date and time.", failure:"Could not create the calendar file.", until:"Finish", save:"Timer lengths change only when you apply them. Tasks and due dates stay unchanged.",
};
const tr: typeof en={
  title:"Program önizlemesi", back:"Sayaca dön", available:"Kullanılabilir süre", starts:"Başlangıç", now:"Şimdi",
  fits:"Sığıyor", over:"fazla", space:"boş", fit:"Süreye sığdır", undo:"İlk sürelere dön", apply:"Sayaca uygula",
  lock:"İlk süreyi sabitle", unlock:"Kısaltmaya izin ver", browse:"Bir süreye git", started:"Başladı", min:"dk",
  guide:"Süreyi sabitlemek için gezegeni seçin. Süreye sığdır seçeneği diğer süreleri orantılı olarak en az beş dakikaya kadar kısaltır.",
  active:"Başlamış işlerde kalan süre bir sonraki dakikaya yuvarlanarak korunur.",
  empty:"Tüm süreler doldu.", tooShort:"Bu kilitlerle gereken en kısa süre", preview:"Yalnızca önizleme",
  include:"Görev adlarını ekle", file:".ics indir", exportHint:"Özel takvim dosyası. Varsayılan olarak genel başlıklar kullanılır.",
  invalid:"Geçerli bir yerel tarih ve saat seçin.", failure:"Takvim dosyası oluşturulamadı.", until:"Bitiş", save:"Sayaç süreleri yalnızca uygularsanız değişir. Görevler ve teslim tarihleri değişmez.",
};

function stamp(time:number){
  const date=new Date(time);
  return localCalendarDate(date)+"T"+String(date.getHours()).padStart(2,"0")+":"+String(date.getMinutes()).padStart(2,"0");
}
const min=60_000;
const percent=(ratio:number)=>(100*ratio)+"%";

export default function FocusSchedule({plan,now,onClose}:{plan:FocusPlan;now:number;onClose:()=>void}) {
  const {language}=useLocale();
  const t=language==="tr"?tr:en;
  const ui=useUiText();
  const [start,setStart]=useState<string>();
  const [budget,setBudget]=useState(60);
  const [dragExtent,setDragExtent]=useState(0);
  const [pinned,pin]=useState(()=>new Set<string>());
  const [fit,setFit]=useState(false);
  const [include,setInclude]=useState(false);
  const [error,setError]=useState(false);
  const [available,setAvailable]=useState(()=>detectWebGLSupport() && typeof ResizeObserver!=="undefined" && typeof IntersectionObserver!=="undefined");
  const [moving,setMoving]=useState(()=>!prefersReducedMotion());
  const [active,setActive]=useState(-1);
  const fail=useCallback(()=>setAvailable(false),[]);
  const scene=useRef<HTMLDivElement>(null);
  const viewport=useRef<HTMLDivElement>(null);
  const [width,measure]=useState(0);
  useEffect(()=>{
    const pane=viewport.current;
    if(!pane||typeof ResizeObserver==="undefined")return;
    const observer=new ResizeObserver(()=>measure(pane.clientWidth));
    observer.observe(pane);
    return ()=>observer.disconnect();
  },[]);
  const model=schedule(plan.blocks,now,budget,pinned,fit);
  const {nodes,cutoff,minuteAt}=arrange(model.slots,budget,dragExtent);
  const smallest=Math.min(...nodes.map(n=>n.width));
  const sceneWidth=Math.max(280,Math.ceil(90/smallest/.88));
  const selected=nodes.find(n=>n.index===active);
  const overflow=width>0 && sceneWidth>width;
  const jump=(index:number)=>{
    const target=scene.current?.querySelectorAll<HTMLButtonElement>(".fs-body")[index];
    target?.focus({preventScroll:true});
    target?.scrollIntoView({block:"nearest",inline:"center",behavior:moving ? "smooth":"instant"});
  };
  const changed=fit && model.canFit;
  const base=start===undefined?Math.ceil(now/min)*min:Date.parse(start);
  const valid=Number.isFinite(base) && (start===undefined || stamp(base)===start) &&
    new Date(base).getFullYear()>=1900 && new Date(base+model.duration*min).getFullYear()<=9999;
  const clock=new Intl.DateTimeFormat(language,{hour:"2-digit",minute:"2-digit",hourCycle:"h23"});
  const display=(mins:number)=>valid?clock.format(base+mins*min):"—";
  const tomorrow=valid && localCalendarDate(new Date(base+model.duration*min))!==localCalendarDate(new Date(base));
  const delta=budget-model.duration;
  const max=Math.max(Math.ceil(model.total/15)*15+30,120,budget);
  const setTime=(value:number)=>{
    setFit(false);
    setBudget(Math.max(5,Math.min(max,value)));
  };
  function apply() {
    if(changed) for(const slot of model.slots) {
      if(!slot.fixed && slot.original!==slot.minutes)plan.dispatch({type:"length",index:slot.index,minutes:slot.minutes});
    }
    onClose();
  }
  function download(){
    if(!valid || !nodes.length)return;
    try{
      downloadCalendar(nodes.map(n=>({title:n.title,start:base+n.from*min,end:base+n.to*min})),include);
      setError(false);
    }catch{setError(true);}
  }
  const overlay=<div aria-hidden="true" className="fs-static"/>;
  return <section className="fs-page" aria-label={t.title}>
    <div className="fs-head">
      <div>
        <button className="fs-return" onClick={onClose} type="button"><ArrowLeft size={14}/>{t.back}</button>
        <h2>{t.title}</h2>
      </div>
      <div className="fs-clock">
        <label><span>{t.starts}</span><input type="datetime-local" value={start??stamp(base)}
          onChange={e=>setStart(e.currentTarget.value)} aria-invalid={!valid}/></label>
        {start!==undefined && <button type="button" onClick={()=>setStart(undefined)}>{t.now}</button>}
        <div><span>{t.until}</span><strong>{display(model.duration)}{tomorrow && <small> +1</small>}</strong></div>
      </div>
    </div>
    {!valid && <p role="alert">{t.invalid}</p>}
    {nodes.length ? <>
      <div className="fs-stage">
      <div className="fs-viewport" ref={viewport}>
        <div className="fs-scene" ref={scene} data-over={delta<0} style={{minWidth:sceneWidth}}>
          {!available ? overlay : <NexusErrorBoundary fallback={overlay}><Suspense fallback={overlay}>
            <Sky flight={{nodes,cutoff,minuteAt}} active={active} motion={moving} onFail={fail}/>
          </Suspense></NexusErrorBoundary>}
          {nodes.map((n,i)=>{
            const label=(n.started?t.started:n.fixed?t.unlock:t.lock+" ("+n.original+" "+t.min+")")+" · "+n.title;
            return <button type="button" className="fs-body" key={n.path}
              aria-label={label+" · "+display(n.from)+" – "+display(n.to)+" · "+n.minutes+" "+t.min}
              title={label} aria-pressed={n.fixed} aria-disabled={n.started}
              data-excess={n.to>budget} data-active={n.index===active}
              style={{left:percent(.055+.89*n.center),top:percent(arc(n.center)),
                width:percent(n.width*.88),"--ink":n.color} as CSSProperties}
              onFocus={()=>setActive(n.index)} onBlur={()=>setActive(-1)}
              onPointerEnter={()=>setActive(n.index)} onPointerLeave={()=>setActive(-1)}
              onKeyDown={e=>{
                const next=e.key==="ArrowLeft"?i-1:e.key==="ArrowRight"?i+1:
                  e.key==="Home"?0:e.key==="End"?nodes.length-1:undefined;
                if(next!=null){e.preventDefault();jump(next);}
              }}
              onClick={()=>{
                if(n.started)return;
                const locks=new Set(pinned);
                if(n.fixed)locks.delete(n.path);else locks.add(n.path);
                pin(locks);
              }}>
              <b>{n.fixed?<Lock size={12}/>:String(n.index+1).padStart(2,"0")}</b>
              <span>
                <strong>{n.title}</strong>
                <small>{display(n.from)} – {display(n.to)}</small>
                <em>{n.minutes!==n.original && <s>{n.original}</s>} {n.minutes} {t.min}</em>
              </span>
            </button>;
          })}
          <div className="fs-limit" style={{left:percent(.055+.89*cutoff)}} aria-hidden="true"/>
          <div className="fs-ruler" aria-hidden="true">
            {nodes.map(n=><span key={n.path} style={{width:percent(n.width),background:n.color}}/>)}
          </div>
          {available && <button type="button" className="fs-motion" title={ui(moving?"atlas.pause":"atlas.play")}
            aria-label={ui(moving?"atlas.pause":"atlas.play")} onClick={()=>setMoving(!moving)}>
            {moving?<Pause size={15}/>:<Play size={15}/>}
          </button>}
          <div className="fs-drag" style={{left:percent(.055+.89*cutoff)}} aria-hidden="true"
            onPointerDown={e=>{
              if(!e.isPrimary || e.button!==0)return;
              e.currentTarget.setPointerCapture(e.pointerId);
              setDragExtent(Math.max(model.total,budget));
              setFit(false);
            }}
            onLostPointerCapture={()=>setDragExtent(0)}
            onPointerMove={e=>{
              if(!e.currentTarget.hasPointerCapture(e.pointerId))return;
              const box=scene.current!.getBoundingClientRect();
              setTime(minuteAt(((e.clientX-box.left)/box.width-.055)/.89));
            }}/>
        </div>
      </div>
      {selected && <div className="fs-readout" aria-hidden="true">
        <strong style={{color:selected.color}}>{selected.index+1}</strong>
        {selected.title}
        {selected.fixed && <Lock size={13}/>}
      </div>}
      </div>
      {overflow && <div className="fs-index" role="group" aria-label={t.browse}>
        {nodes.map((n,i)=><button key={n.path} type="button" onClick={()=>jump(i)}
          title={n.title} aria-label={t.browse+" · "+n.title+" · "+display(n.from)}
          data-active={n.index===active} style={{"--ink":n.color} as CSSProperties}>
          <span>{n.index+1}</span>
        </button>)}
      </div>}
      <div className="fs-console">
        <div>
          <div className="fs-meter">
            <label htmlFor="fs-minutes"><Clock3 size={16}/>{t.available}</label>
            <strong>{budget} {t.min}</strong>
            <span role="status" data-warning={delta<0}>{delta===0?t.fits:Math.abs(delta)+" "+t.min+" "+(delta<0?t.over:t.space)}</span>
          </div>
          <input type="range" id="fs-minutes" min={5} max={max} step={1} value={Math.min(max,budget)}
            onChange={e=>setTime(e.currentTarget.valueAsNumber)} aria-valuetext={budget+" "+t.min}/>
          <div className="fs-presets">
            {[30,45,60,90,120].map(m=><button type="button" key={m} aria-pressed={m===budget} onClick={()=>setTime(m)}>{m}′</button>)}
          </div>
        </div>
        <div className="fs-options">
          <p><LockOpen size={15}/><span>{t.guide} {nodes.some(n=>n.started)&&t.active}</span></p>
          {budget<model.minimum && <p className="fs-warning">{t.tooShort} · {model.minimum} {t.min}</p>}
          <div className="fs-actions">
            <button type="button" disabled={!model.canFit} onClick={()=>setFit(!fit)} aria-pressed={changed}>
              {changed?<><Undo2 size={16}/>{t.undo}</>:<><ScanLine size={16}/>{t.fit}</>}
            </button>
            {changed && <button type="button" className="fs-apply" onClick={apply} title={t.save}><Check size={15}/>{t.apply}</button>}
          </div>
        </div>
      </div>
      <footer className="fs-footer">
        <span>{changed && <strong>{t.preview} · </strong>}{t.exportHint}</span>
        <label><input type="checkbox" checked={include} onChange={e=>setInclude(e.target.checked)}/>{t.include}</label>
        <button type="button" className="fs-download" disabled={!valid} onClick={download}><Download size={15}/>{t.file}</button>
      </footer>
      {error && <p role="alert">{t.failure}</p>}
    </>:<p>{t.empty}</p>}
  </section>;
}
