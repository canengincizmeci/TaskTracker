import { lazy, Suspense, useEffect, useLayoutEffect, useRef, useState, type CSSProperties, type PointerEvent } from "react";
import { Link } from "react-router-dom";
import {
  ArrowDown, ArrowUp, ArrowUpRight, CalendarClock, ChevronLast, Clock3, Expand, GripVertical, Library, Save,
  Minimize2, Orbit, Pause, Play, RotateCcw, Scan, SkipForward, Waves, X,
} from "lucide-react";
import { useLocale } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import { useFocusCopy } from "./focusCopy";
import { focusColors, planArcs } from "./focusArcs";
import { secondsLeft, type FocusPlan } from "./focusPlan";
import { dialAngle, dialPosition, dialMinutes, minimumDuration } from "./focusDial";
import FocusSchedule from "./FocusSchedule";
import type { PlanLibraryController } from "./usePlanLibrary";

const Chronograph = lazy(() => import("../features/nexus-3d/FocusChronograph"));
const PlanLibrary = lazy(() => import("./PlanLibrary"));

type Props = {
  library: PlanLibraryController;
  plan: FocusPlan; seconds:number; running:boolean; display:string; now:number; onNavigate:() => void;
};

function sector(start: number, span:number) {
  const point = (time:number) => `${300 + 260 * Math.sin(2*Math.PI*time)} ${300 - 260 * Math.cos(2*Math.PI*time)}`;
  return `M ${point(start+.003)} A 260 260 0 ${span-.006 > .5 ? 1 : 0} 1 ${point(start+span-.003)}`;
}

const durations = [1,5,10,15,20,25,30,35,40,45,50,55,60,75,90];

export default function FocusStudio({plan,library,seconds,running,display,now,onNavigate}: Props) {
  const {language} = useLocale();
  const ui = useUiText();
  const copy = useFocusCopy();
  const {blocks,solo,dispatch} = plan;
  const dialog = useRef<HTMLDialogElement>(null);
  const scheduleButton = useRef<HTMLButtonElement>(null);
  const libraryButton = useRef<HTMLButtonElement>(null);
  const quietButton = useRef<HTMLButtonElement>(null);
  const [showSchedule,setShowSchedule] = useState(false);
  const [books,setBooks] = useState(!!plan.library);
  const schedule = showSchedule && blocks.length>0;
  const [quiet,setQuiet] = useState(false);
  const [hover, highlight] = useState<string>();
  const [moving, setMoving] = useState<string>();
  const [motion,setMotion] = useState(() => !prefersReducedMotion());
  const [available, setAvailable] = useState(detectWebGLSupport);
  const target = blocks[0];
  const minutes = target?.minutes ?? solo.minutes;
  const [tuning,setTuning] = useState<{minutes:number; path?:string}>();
  const [message,announce] = useState("");
  const knob=useRef<{id:number; path?:string; angle:number; minutes:number} | null>(null);
  const minimum = minimumDuration(minutes,seconds);
  const editing = tuning && tuning.path===target?.path;
  const duration = editing ? Math.max(tuning.minutes,minimum) : minutes;
  const dot = dialPosition(duration);
  const remaining = seconds ? seconds+(duration-minutes)*60 : duration*60;
  const progress = 1 - seconds / (60 * minutes);
  const done = seconds === 0;
  const total = blocks.length ? blocks.reduce((sum, block) => sum + secondsLeft(block,now),0) : seconds;
  const finish = new Date(now + (total + (editing ? remaining-seconds : 0))*1000);
  const endTime = new Intl.DateTimeFormat(language,{hour:"2-digit",minute:"2-digit"}).format(finish);
  const arcs = planArcs(blocks);
  const preview = arcs.find(a => a.block.path === hover);
  const status = done ? copy.done : running ? copy.running : progress > 0 ? copy.paused : copy.ready;
  const close = () => dispatch({type:"close"});
  const navigate = () => { close(); onNavigate(); };
  const reset = () => dispatch({type:"reset"});
  const toggle = () => dispatch({type:"toggle"});
  const advance = () => dispatch({type:"remove", index:0});
  const exitSchedule = () => {
    setShowSchedule(false);
    requestAnimationFrame(()=>scheduleButton.current?.focus({preventScroll:true}));
  };
  const exitLibrary = () => {
    setBooks(false);
    requestAnimationFrame(()=>libraryButton.current?.focus({preventScroll:true}));
  };
  const openLibrary=()=>{
    setQuiet(false);setShowSchedule(false);setBooks(true);
    dialog.current?.scrollTo?.({top:0});
  };
  const cancelDrag = () => {knob.current=null;setTuning(undefined);};
  function changeDuration(value:number) {
    if (value!==minutes) dispatch({type:"length",index:0,minutes:value});
  }
  function adjustDuration(event: PointerEvent<SVGCircleElement>) {
    const grip=knob.current;
    if (!grip || grip.id!==event.pointerId || grip.path!==target?.path) return;
    const rect=event.currentTarget.ownerSVGElement!.getBoundingClientRect();
    const dx=event.clientX-rect.x-rect.width/2, dy=rect.y+rect.height/2-event.clientY;
    if (Math.hypot(dx,dy)<rect.width*.15) return;
    const angle=Math.atan2(dx,dy)*180/Math.PI;
    grip.minutes=dialMinutes(angle,grip.angle,grip.minutes,minimum);
    grip.angle=angle;
    setTuning({minutes:Math.round(grip.minutes),path:grip.path});
  }
  const move = (from:number, to:number) => {
    highlight(undefined);
    dispatch({type:"move",from,to});
  };

  useLayoutEffect(() => {
    const modal = dialog.current!;
    modal.showModal();
    return () => modal.close();
  }, []);

  useEffect(() => {
    const media = window.matchMedia?.("(prefers-reduced-motion: reduce)");
    const sync = () => setMotion(!media.matches);
    media?.addEventListener?.("change",sync);
    return () => media?.removeEventListener?.("change",sync);
  }, []);

  const durationOptions = (index:number, value:number) => (
    <select aria-label={copy.size+" · "+(blocks[index]?.title || copy.noTasks)} value={value}
      onChange={e => dispatch({type:"length",index,minutes:Number(e.currentTarget.value)})}>
      {!durations.includes(value) && <option value={value}>{value} {copy.minute}</option>}
      {durations.map(m => <option key={m} value={m}>{m} {copy.minute}</option>)}
    </select>
  );

  return (
    <dialog ref={dialog} className="focus-studio" aria-label={copy.title} data-quiet={quiet && !schedule}
      onCancel={e => {e.preventDefault();if(books)exitLibrary();else if(schedule)exitSchedule();else close();}}
      onKeyDown={e => {
        e.stopPropagation();
        if (e.key === "Escape") {
          e.preventDefault();
          if(books) exitLibrary();
          else if(schedule) exitSchedule();
          else if (editing) cancelDrag();
          else close();
          return;
        }
        if (books || schedule || editing || e.repeat || e.altKey || e.ctrlKey || e.metaKey ||
          (e.target as Element).closest("input,select,textarea,[contenteditable]")) return;
        if(e.key.toLowerCase()==="q"){
          e.preventDefault();
          quietButton.current?.focus({preventScroll:true});
          setQuiet(!quiet);
        }
        if(e.key.toLowerCase()==="k"){e.preventDefault();toggle();}
        if(e.key.toLowerCase()==="l"){e.preventDefault();openLibrary();}
      }}>
      <div className="fp-shell">
        <header className="fp-top">
          <h1><Scan size={24}/>{copy.title}</h1>
          {!schedule && <button className="fp-library" type="button" ref={libraryButton}
            aria-label={copy.library} aria-pressed={books} title={copy.openLibrary+" · L"}
            aria-keyshortcuts="L" onClick={books ? exitLibrary : openLibrary}>
            <Library size={17}/><span>{copy.library}</span>{!!library.count && <b>{library.count}</b>}
          </button>}
          {!books && !!blocks.length && <button className="fp-schedule-toggle" type="button" ref={scheduleButton}
            aria-label={copy.schedule} title={copy.schedule} aria-pressed={schedule}
            onClick={()=>setShowSchedule(!schedule)}>
            <CalendarClock size={18}/><span>{copy.schedule}</span>
          </button>}
          {!books && !schedule && available && <button className="fp-icon" type="button" title={motion ? copy.still : copy.motion}
            aria-label={motion ? copy.still : copy.motion} aria-pressed={motion}
            onClick={() => setMotion(!motion)}><Waves size={19}/></button>}
          {!books && !schedule && <button className="fp-icon" type="button" ref={quietButton} title={quiet ? copy.exit : copy.focus}
            aria-label={quiet ? copy.exit : copy.focus} aria-pressed={quiet}
            aria-keyshortcuts="Q" onClick={() => setQuiet(!quiet)}>{quiet ? <Minimize2 size={18}/> : <Expand size={18}/>}</button>}
          <button className="fp-icon fp-close" type="button" title={ui("common.closeDialog")}
            aria-label={ui("common.closeDialog")} onClick={close}><X size={21}/></button>
        </header>
        {books ? <Suspense fallback={<p role="status">{copy.library}…</p>}>
          <PlanLibrary library={library} plan={plan} now={now} onClose={exitLibrary}/>
        </Suspense> : schedule ? <FocusSchedule plan={plan} now={now} onClose={exitSchedule}/> : <div className="fp-main">
          <section className="fp-clock" aria-label={ui("atlas.timer")}>
            <div className="fp-dial" data-tuning={Boolean(editing)}>
              {available && <NexusErrorBoundary fallback={null}>
                <Suspense fallback={null}>
                  <Chronograph motion={motion} running={running} progress={progress}
                    bearing={editing ? dialAngle(duration) : undefined}
                    color={preview?.color ?? focusColors[0]} onFail={setAvailable}/>
                </Suspense>
              </NexusErrorBoundary>}
              <svg viewBox="0 0 600 600" className="fp-arcs" aria-hidden="true">
                <circle cx="300" cy="300" r="278" stroke="#c9e7ff" strokeWidth="7" opacity=".35"
                  pathLength="120" strokeDasharray=".06 .94"/>
                <circle cx="300" cy="300" r="260" stroke="#dbf5ff" strokeOpacity=".14" strokeWidth="7"/>
                {arcs.map(({block,start,span,color},i) => (
                  <g key={block.path} style={{"--accent":color} as CSSProperties} data-active={block.path === hover || !i}
                    onPointerEnter={() => highlight(block.path)} onPointerLeave={() => highlight(undefined)}
                    onClick={() => move(i,0)}>
                    <title>{block.title} · {block.minutes} {copy.minute}</title>
                    <path d={sector(start,span)} stroke="transparent" strokeWidth="42" pointerEvents="stroke"/>
                    <path d={sector(start,span)} stroke={color} pointerEvents="none"/>
                  </g>
                ))}
                <circle cx="300" cy="300" r="195" stroke="#dbf5ff" strokeOpacity=".18" strokeWidth="2" />
                <circle cx="300" cy="300" r="195" transform="rotate(-90 300 300)" pathLength="1"
                  stroke="#d8ffa9" strokeWidth="4" strokeDasharray="1" strokeDashoffset={progress}/>
                <circle cx={300-195*Math.sin(progress*Math.PI*2)} cy={300-195*Math.cos(progress*Math.PI*2)} r="6" fill="#dcffab"/>
              </svg>
              <svg className="fp-scale" viewBox="0 0 600 600">
                <path d="M215.5 446.36 A169 169 0 1 1 384.5 446.36" pathLength="90"
                  stroke="#b1eeff" opacity=".42" strokeWidth="10" strokeDasharray=".11 .89"/>
                <circle cx="300" cy="300" r="169" transform="rotate(120 300 300)" pathLength="108"
                  stroke="#69ddff" strokeWidth="3" strokeDasharray={duration+" 108"}/>
                {editing && [15,30,45,60,75].map(value=>{
                  const p=dialPosition(value,169);
                  return <circle key={value} cx={p.x} cy={p.y} r="4" fill="#cbf7ff"/>;
                })}
                <circle className="fp-thumb" tabIndex={0} role="slider" aria-label={copy.size}
                  aria-valuemin={minimum} aria-valuemax={90} aria-valuenow={duration} aria-valuetext={duration+" "+copy.minute}
                  aria-description={copy.adjustHint} cx={dot.x} cy={dot.y} r="25" fill="transparent"
                  onPointerDown={e=>{
                    if (e.button!==0 || !e.isPrimary) return;
                    e.preventDefault();
                    e.currentTarget.setPointerCapture(e.pointerId);
                    e.currentTarget.focus({preventScroll:true});
                    const rect=e.currentTarget.ownerSVGElement!.getBoundingClientRect();
                    const angle=Math.atan2(e.clientX-rect.x-rect.width/2,rect.y+rect.height/2-e.clientY)*180/Math.PI;
                    knob.current={id:e.pointerId,path:target?.path,angle,minutes};
                    setTuning({minutes,path:target?.path});
                  }}
                  onPointerMove={adjustDuration} onPointerCancel={cancelDrag} onLostPointerCapture={cancelDrag}
                  onPointerUp={e=>{
                    adjustDuration(e);
                    const grip=knob.current;
                    if (grip && grip.id===e.pointerId && grip.path===target?.path) changeDuration(Math.round(grip.minutes));
                    cancelDrag();
                  }}
                  onKeyDown={e=>{
                    const delta=e.key==="ArrowUp" || e.key==="ArrowRight" ? 1 :
                      e.key==="ArrowDown" || e.key==="ArrowLeft" ? -1 : e.key==="PageUp" ? 5 :
                      e.key==="PageDown" ? -5 : e.key==="Home" ? -90 : e.key==="End" ? 90 : 0;
                    if (!delta || editing) return;
                    e.preventDefault();
                    changeDuration(Math.max(minimum,Math.min(90,minutes+delta)));
                  }}>
                  <title>{copy.adjustHint}</title>
                </circle>
                <circle className="fp-grabber" cx={dot.x} cy={dot.y} r="11" stroke="#70e5ff" strokeWidth="3" fill="#092137"/>
                <circle cx={dot.x} cy={dot.y} r="4" fill="white"/>
                <text x="300" y="473" textAnchor="middle" fill="#a3deff" fontSize="14" letterSpacing="1">
                  {editing ? "Esc · "+copy.cancel : "↔ "+copy.dragTime}
                </text>
              </svg>
              <div className="fp-time">
                <small aria-live="polite">{editing ? copy.adjust : status}</small>
                <time role="timer">{editing ? String(duration).padStart(2,"0")+":00" : display}</time>
                {editing ? <span>{copy.finishBlock} · {new Intl.DateTimeFormat(language,{hour:"2-digit",minute:"2-digit"}).format(now+remaining*1000)}</span>
                : preview && preview.block !== target && !quiet
                  ? <span style={{color:preview.color}}>{preview.block.minutes} {copy.minute} · {copy.move}</span>
                  : <span>{Math.floor(progress*100)}% · {minutes} {copy.minute}</span>}
              </div>
            </div>
            <div className="fp-now" aria-live="polite">
              {target ? <Link to={target.path} title={target.title} onClick={navigate}>{target.title}<ArrowUpRight size={18}/></Link>
                : <span>{copy.noTasks}</span>}
            </div>
            <div className="fp-controls">
              <button className="fp-icon" type="button" title={ui("atlas.reset")} aria-label={ui("atlas.reset")} onClick={reset}><RotateCcw size={18}/></button>
              <button className="fp-go" type="button" onClick={toggle} aria-keyshortcuts="K">
                {running ? <Pause size={17} fill="currentColor"/> : <Play size={17} fill="currentColor"/>}
                {running ? ui("atlas.pause") : done ? copy.restart : progress ? ui("atlas.play") : copy.start}
              </button>
              <button className="fp-icon fp-extra" type="button" aria-label={copy.plus} title={copy.plus}
                disabled={minutes > 85} onClick={() => dispatch({type:"extend"})}>+5′</button>
            </div>
            {target && <button type="button" className="fp-advance" onClick={advance} title={copy.note}>
              <SkipForward size={15}/>{blocks.length>1 ? copy.next : copy.complete}
              {quiet && blocks[1] && <span className="fp-upcoming">{blocks[1].title}</span>}
            </button>}
            <div className="fp-keys"><span><kbd>K</kbd> {copy.playKey}</span><span><kbd>Q</kbd> {quiet ? copy.exit : copy.quietKey}</span></div>
          </section>
          {!quiet && <section className="fp-plan" aria-label={copy.blocks}>
            <header>
              <h2>{copy.blocks} <b>{blocks.length}</b></h2>
              <div className="fp-schedule">
                <Clock3 size={17}/>
                <div>{copy.remaining}<strong>{Math.ceil(total/60)} {copy.minute}</strong></div>
                <div>{copy.finish}<strong>{finish.toDateString()!==new Date(now).toDateString() && copy.tomorrow+" "}{endTime}</strong></div>
              </div>
            </header>
            {plan.full && <p role="alert">{copy.full}</p>}
            {!blocks.length && <div className="fp-empty">
              <Orbit size={31}/><p>{copy.empty}</p>
              <label>{copy.size}{durationOptions(0,minutes)}</label>
              <Link to="/dashboard" onClick={navigate}>{ui("nav.myWork")}<ArrowUpRight size={16}/></Link>
            </div>}
            <ol>
              {arcs.map(({block,color},index) =>
                <li key={block.path} style={{"--accent":color} as CSSProperties}
                  data-highlight={hover===block.path} data-dragging={moving===block.path}
                  onPointerEnter={() => highlight(block.path)} onPointerLeave={() => highlight(undefined)}
                  onDragOver={e => {if (moving) {e.preventDefault(); highlight(block.path);}}}
                  onDrop={e => {
                    if (!moving) return;
                    e.preventDefault();
                    move(blocks.findIndex(item => item.path === moving),index);
                    setMoving(undefined);
                  }}>
                  <span className="fp-grip" draggable title={copy.drag}
                    onDragStart={e => { e.dataTransfer.setData("text/plain",String(index)); setMoving(block.path); }}
                    onDragEnd={() => {setMoving(undefined);highlight(undefined);}}><GripVertical size={16}/></span>
                  <button type="button" className="fp-task" onClick={() => move(index,0)}
                    aria-keyshortcuts="Alt+ArrowUp Alt+ArrowDown"
                    onKeyDown={e=>{
                      const next=e.key==="ArrowUp" ? index-1 : e.key==="ArrowDown" ? index+1
                        : e.key==="Home" ? 0 : e.key==="End" ? blocks.length-1 : -1;
                      if (next<0 || next>=blocks.length || e.ctrlKey || e.metaKey) return;
                      e.preventDefault();
                      if (e.altKey) {
                        move(index,next);
                        announce(block.title+" · "+copy.position+" "+(next+1)+" / "+blocks.length);
                      }
                      requestAnimationFrame(()=>dialog.current?.querySelectorAll<HTMLButtonElement>(".fp-task")[next]?.focus());
                    }}
                    aria-pressed={!index} title={index ? copy.move+" · "+block.title : block.title}>
                    <b>{index ? String(index+1).padStart(2,"0") : copy.now}</b>
                    <strong>{block.title}</strong>
                  </button>
                  {durationOptions(index,block.minutes)}
                  <div className="fp-order">
                    <button type="button" className="fp-icon" disabled={!index} aria-label={copy.up+" · "+block.title}
                      title={copy.up} onClick={() => move(index,index-1)}><ArrowUp size={15}/></button>
                    <button type="button" className="fp-icon" disabled={index===blocks.length-1} aria-label={copy.down+" · "+block.title}
                      title={copy.down} onClick={() => move(index,index+1)}><ArrowDown size={15}/></button>
                    <button type="button" className="fp-icon" aria-label={copy.remove+" · "+block.title}
                      title={copy.remove} onClick={() => dispatch({type:"remove",index})}><X size={16}/></button>
                  </div>
                  <i style={{width:(1-secondsLeft(block,now)/(60*block.minutes))*100+"%"}}/>
                </li>)}
            </ol>
            <footer>
              {blocks.length>1 && <span><ChevronLast size={15}/>{copy.blocksHelp} <span className="fp-desktop-help">{copy.keyboard}</span></span>}
              <button type="button" className="fp-save" onClick={openLibrary}>
                <Save size={15}/>{library.tracking ? copy.tracking+" · "+library.tracking : copy.openLibrary}<kbd>L</kbd>
              </button>
              {library.error && <span role="alert">{library.error}</span>}
              <span>{copy.note}</span>
              <span className="fp-announcement" role="status">{message}</span>
            </footer>
          </section>}
        </div>}
      </div>
    </dialog>
  );
}
