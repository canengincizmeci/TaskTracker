import { lazy, Suspense, useState } from "react";
import { ArrowRight } from "lucide-react";
import { blueprintLayout, schedule, type Step } from "../features/nexus-3d/engine/blueprint";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import { useBlueprintText } from "./blueprintText";

const Sky=lazy(()=>import("../features/nexus-3d/BlueprintSky"));

export default function BlueprintPreview({steps,start,label,accept}:{
  steps:Step[]; start:string; label:string; accept:()=>void;
}){
  const t=useBlueprintText();
  const [webgl,canDraw]=useState(()=>detectWebGLSupport()&&typeof IntersectionObserver!=="undefined"&&typeof ResizeObserver!=="undefined");
  const [paused]=useState(prefersReducedMotion);
  const {slots,total}=schedule(steps,start);
  const {points,w,h}=blueprintLayout(slots,850,389);
  const colors=points.map(p=>p.slack?"#60dafa":"#ffb577");
  const fallback=<svg className="bp-sky" viewBox={`0 0 ${w} ${h}`} preserveAspectRatio="none" aria-hidden="true">
    {points.map((p,i)=><g key={p.id}>{p.after.map(id=>{
      const a=points.find(n=>n.id===id)!;
      return <line key={id} x1={a.x} y1={a.y} x2={p.x} y2={p.y} stroke={colors[i]} strokeWidth={3}/>;
    })}</g>)}
    {points.map((p,i)=><circle key={p.id} cx={p.x} cy={p.y} r={36} stroke={colors[i]} strokeWidth={3} fill="#101b36"/>)}
  </svg>;
  return <button type="button" className="bp-preview" onClick={accept}>
    <span className="bp-thumbnail" aria-hidden="true">
      {webgl?<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
        <Sky preview points={points.map(p=>({...p,x:p.x*850/w,y:p.y*389/h}))} selected={points[0]?.id} colors={colors}
          conflicts={[]} day={0} paused={paused} onFail={()=>canDraw(false)}/>
      </Suspense></NexusErrorBoundary>:fallback}
      {points.map(p=><b key={p.id} style={{left:p.x*100/w+"%",top:p.y*100/h+"%"}}>{p.no}</b>)}
    </span>
    <span className="bp-caption"><strong>{label}</strong>{t.steps} · {points.length} &nbsp; {t.days} · {total}<ArrowRight size={15}/></span>
  </button>;
}
