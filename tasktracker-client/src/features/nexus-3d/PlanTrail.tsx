import { useRef, useState, type PointerEvent } from "react";
import { ListOrdered, Route, X } from "lucide-react";
import { useUiText } from "../../i18n/uiText";
import { useTaskFocus } from "../../components/focusSession";
import { crossed, stepColor } from "./engine/tracePlan";
import type { WorkMap, Point, Satellite } from "./engine/workMap";

type Pen = {
  map: WorkMap; pointer: number; start: Point; last: Point; moved: boolean; hits: Satellite[];
};

export function usePlanTrail(map:WorkMap, select:(id:string)=>void) {
  const focus=useTaskFocus();
  const ui=useUiText();
  const pen=useRef<Pen>(null);
  const [preview,show]=useState<Pen>();
  const cancel=()=>{pen.current=null;show(undefined);};
  const move=(e:PointerEvent<HTMLButtonElement>)=>{
    const stroke=pen.current;
    if(!stroke || e.pointerId!==stroke.pointer) return;
    if(stroke.map!==map) {cancel();return;}
    const rect=e.currentTarget.parentElement!.getBoundingClientRect();
    const end={x:e.clientX-rect.left,y:e.clientY-rect.top};
    if (!stroke.moved && Math.hypot(end.x-stroke.start.x,end.y-stroke.start.y)<6) return;
    const hits=[...stroke.hits];
    for(const s of crossed(map.satellites,stroke.last,end)) {
      if(!hits.includes(s))hits.push(s);
    }
    const next={...stroke,hits,last:end,moved:true};
    pen.current=next;
    show(next);
  };
  const controls=(s:Satellite)=>({
    onPointerDown:(e:PointerEvent<HTMLButtonElement>)=>{
      if (e.button!==0 || !e.isPrimary) return;
      const rect=e.currentTarget.parentElement!.getBoundingClientRect();
      const start={x:e.clientX-rect.left,y:e.clientY-rect.top};
      e.currentTarget.setPointerCapture(e.pointerId);
      pen.current={map,start,last:start,moved:false,pointer:e.pointerId,hits:[s]};
    },
    onPointerMove:move,
    onPointerCancel:cancel,
    onLostPointerCapture:cancel,
    onPointerUp:(e:PointerEvent<HTMLButtonElement>)=>{
      move(e);
      const stroke=pen.current;
      if(!stroke || stroke.pointer!==e.pointerId)return;
      cancel();
      const targets=stroke.hits.map(({node})=>({title:node.focusTitle,path:node.detailPath}));
      if(stroke.moved)focus?.addToPlan(targets);
      else focus?.togglePlan(targets[0]);
      select(stroke.hits.at(-1)!.node.id);
    },
  });
  const draft=preview?.map===map ? preview : undefined;
  const drawing=draft && <svg className="trail-ink" aria-hidden="true" width={map.width} height={map.height}>
    <polyline points={[...draft.hits,draft.last].map(p=>p.x+","+p.y).join(" ")} stroke="#c7ff78"
      strokeWidth="2" fill="none" strokeLinejoin="round" strokeDasharray="6 3"/>
    {draft.hits.map((s,i)=><circle key={s.node.id} cx={s.x} cy={s.y} r={9} fill={stepColor(i)} stroke="#101a2b"/>)}
  </svg>;
  const legend=(close:()=>void)=>focus && <div className="trail-legend">
    <Route size={16}/><span>{ui("trail.guide")}</span>
    <button type="button" onClick={focus.openPlan}><ListOrdered size={15}/>{ui("trail.plan")} · {focus.plan.length}</button>
    <button type="button" onClick={close} aria-label={ui("trail.exit")} title={ui("trail.exit")}><X size={16}/></button>
  </div>;
  return {controls,drawing,cancel,legend};
}
