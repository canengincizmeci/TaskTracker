import { lazy, Suspense, useRef, useState, type PointerEvent } from "react";
import { Pause, Play } from "lucide-react";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import { nearestEvent, type FlightPoint, type FlightArc } from "../features/nexus-3d/engine/flight";
import { useFlightText } from "./flightText";

const Stream=lazy(()=>import("../features/nexus-3d/FlightStream"));

type Chart={points:FlightPoint[];arcs:FlightArc[]};
function LinePlot({points,arcs}:Chart){
  return <svg className="fr-static" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
    {arcs.map(({from,to,height})=>{
      const a=points[from],b=points[to];
      return <path key={a.id} d={`M${a.x*100} ${a.y*100} Q${50*(a.x+b.x)} ${50*(a.y+b.y)-height*200} ${100*b.x} ${100*b.y}`}
        stroke={b.color} strokeDasharray="3 4" vectorEffect="non-scaling-stroke"/>;
    })}
    <polyline points={points.map(p=>p.x*100+","+p.y*100).join(" ")} fill="none" stroke="#77d8ff" strokeWidth="2" vectorEffect="non-scaling-stroke"/>
  </svg>;
}

export default function FlightPlot({points,arcs,selected,anchor,description,labels,onSeek,covered,clock}:Chart & {
  selected:number; anchor:number; description:string; labels:string[]; onSeek:(index:number)=>void; covered:boolean; clock:boolean;
}){
  const t=useFlightText();
  const [available,canDraw]=useState(()=>detectWebGLSupport() && typeof IntersectionObserver!=="undefined" && typeof ResizeObserver!=="undefined");
  const [paused,pause]=useState(prefersReducedMotion);
  const slider=useRef<HTMLInputElement>(null);
  const screen=clock?points.map(p=>({...p,x:p.elapsedX})):points;
  const active=screen[selected];
  const fallback=<><LinePlot points={screen} arcs={arcs}/>
    {screen.map(p=><i className="fr-dot" aria-hidden="true" key={p.id} style={{left:p.x*100+"%",top:p.y*100+"%",background:p.color}}/>)}</>;
  function scrub(e:PointerEvent<HTMLDivElement>){
    const box=e.currentTarget.getBoundingClientRect();
    onSeek(nearestEvent(points,(e.clientX-box.left)/box.width,(e.clientY-box.top)/box.height,box.width/box.height,clock));
  }
  return <div className="fr-plot">
    {available?<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
      <Stream points={points} arcs={arcs} clock={clock} selected={selected} anchor={anchor} paused={paused||covered} onFail={()=>canDraw(false)}/>
    </Suspense></NexusErrorBoundary>:fallback}
    <div className="fr-axis" aria-hidden="true"><span>{labels[0]}</span><span>{clock?t.real:t.order}</span><span>{labels.at(-1)}</span></div>
    {anchor!==-1&&<div aria-hidden="true" className="fr-pin" style={{left:screen[anchor].x*100+"%"}}/>}
    <div aria-hidden="true" className="fr-head" style={{left:active.x*100+"%"}}>
      <b>{selected+1}</b><i style={{top:active.y*100+"%",color:active.color}}/>
    </div>
    <input ref={slider} className="fr-seek" aria-label={t.choice} aria-valuetext={description} value={selected} type="range"
      min={0} max={Math.max(1,points.length-1)} disabled={points.length<2} step={1}
      onChange={e=>onSeek(e.currentTarget.valueAsNumber)}/>
    {points.length>1&&<div className="fr-hit" aria-hidden="true"
      onPointerDown={e=>{
        if(e.button!==0||!e.isPrimary)return;
        e.currentTarget.setPointerCapture(e.pointerId);
        slider.current?.focus({preventScroll:true});scrub(e);
      }}
      onPointerMove={e=>{if(e.currentTarget.hasPointerCapture(e.pointerId))scrub(e);}}/>}
    {available && <button type="button" className="fr-motion" aria-label={paused?t.animate:t.freeze} title={paused?t.animate:t.freeze}
      onClick={()=>pause(!paused)}>{paused?<Play size={13}/>:<Pause size={13}/>}</button>}
  </div>;
}
