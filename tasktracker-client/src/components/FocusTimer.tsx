import { useEffect, useState } from "react";
import { createPortal } from "react-dom";
import { Link } from "react-router-dom";
import { Expand, Library, Pause, Play, RotateCcw, Save, Scan, Timer, X } from "lucide-react";
import { useUiText } from "../i18n/uiText";
import { secondsLeft, type FocusPlan } from "./focusPlan";
import { useFocusCopy } from "./focusCopy";
import FocusStudio from "./FocusStudio";
import { usePlanLibrary } from "./usePlanLibrary";
import "../styles/focus-plan.css";

export default function FocusTimer({ plan, onNavigate, userId }: {plan: FocusPlan; onNavigate: () => void;userId?: number}) {
  const library=usePlanLibrary(userId,plan);
  const ui = useUiText();
  const copy = useFocusCopy();
  const {blocks, solo, dispatch} = plan;
  const target = blocks[0];
  const active = target ?? solo;
  const {minutes, deadline} = active;
  const [time, setTime] = useState(() => Date.now());
  // The deadline is authoritative. Rendering the countdown here keeps the shell
  // and task workspace out of the timer's update loop.
  const now = deadline ? Math.max(time, deadline - active.seconds * 1000) : time;
  const seconds = secondsLeft(active, now);
  const done = seconds === 0;
  const running = deadline !== undefined && !done;
  const label = running ? ui("atlas.pause") : seconds < minutes * 60 && !done ? ui("atlas.play") : ui("atlas.start");

  useEffect(() => {
    if (!running && !plan.open) return;
    const tick = () => setTime(Date.now());
    const start = window.setTimeout(tick, 0);
    const interval = window.setInterval(tick, 500);
    document.addEventListener("visibilitychange", tick);
    return () => {
      window.clearTimeout(start);
      window.clearInterval(interval);
      document.removeEventListener("visibilitychange", tick);
    };
  }, [running, plan.open]);

  const display = [Math.floor(seconds / 60), seconds % 60].map(n => String(n).padStart(2, "0")).join(":");
  const open = () => dispatch({type:"open"});
  return (
    <>
      <button type="button" className="rail-icon focus-mini" onClick={open} aria-label={copy.title} title={copy.title}>
        <Timer size={18}/>{(running || blocks.length>0) && <small>{display}</small>}
      </button>
      <section className="focus-clock" aria-label={ui("atlas.timer")} data-active={running || done || !!target}>
        <header>
          <button className="focus-clock-expand" type="button" aria-label={copy.title} title={copy.title} onClick={open}>
            <Scan size={15} /> <span aria-live="polite">{done ? ui("atlas.done") : blocks.length ? copy.title : ui("atlas.timer")}</span>
            {blocks.length>0 && <b>{blocks.length}</b>}<Expand size={13}/>
          </button>
          {target && <button type="button" onClick={() => dispatch({type:"remove", index:0})} aria-label={ui("atlas.clearFocus")}><X size={14}/></button>}
        </header>
        {target && <Link title={target.title} to={target.path} onClick={onNavigate}>{target.title}</Link>}
        <div>
          <button type="button" aria-label={label + " · " + display} title={label} onClick={() => dispatch({type:"toggle"})}>
            {running ? <Pause size={14} fill="currentColor" /> : <Play size={14} fill="currentColor" />}
          </button>
          <time role="timer" onClick={open}>{display}</time>
          <button type="button" aria-label={ui("atlas.reset")} title={ui("atlas.reset")} onClick={() => dispatch({type:"reset"})}><RotateCcw size={15} /></button>
        </div>
        <progress max={minutes * 60} value={seconds} aria-label={ui("atlas.timer")} />
        {!running && (seconds === minutes * 60 || done) && (
          <footer>{[15,25,45].map(m =>
            <button type="button" key={m} aria-pressed={minutes === m} onClick={() => dispatch({type:"length", index:0, minutes:m})}>{m}′</button>)}
          </footer>
        )}
        {!!library.count && <button type="button" className="focus-recall" onClick={()=>dispatch({type:"library"})}
          title={library.tracking ? copy.tracking+" · "+library.tracking : copy.library}>
          {library.tracking?<Save size={14}/>:<Library size={14}/>}
          <span>{library.tracking || copy.library}</span><b>{library.count}</b>
        </button>}
      </section>
      {plan.open && createPortal(<FocusStudio plan={plan} library={library} now={now} seconds={seconds} display={display}
        running={running} onNavigate={onNavigate}/>, document.body)}
    </>
  );
}
