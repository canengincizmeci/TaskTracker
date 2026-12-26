import { lazy, Suspense, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type PointerEvent } from "react";
import { Check, Pause, Play } from "lucide-react";
import { blueprintLayout, type Milestone } from "../features/nexus-3d/engine/blueprint";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import { useBlueprintText } from "./blueprintText";
import { useLocale } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import type { Conflict } from "../features/nexus-3d/engine/capacity";

const Sky=lazy(()=>import("../features/nexus-3d/BlueprintSky"));
type Props={
  slots:Milestone[];selected:number;day:number;affected:Set<number>;connecting:boolean;
  conflicts:Conflict[];
  onSelect:(id:number)=>void;onLink:(from:number,to:number)=>void;
};
type Wire={from:number; x:number; y:number; to?:number};

export default function BlueprintMap({slots,selected,day,affected,connecting,onSelect,onLink,conflicts}:Props){
  const t=useBlueprintText(),{language}=useLocale();
  const [box,setBox]=useState({width:690,height:418});
  const host=useRef<HTMLDivElement>(null);
  const buttons=useRef<HTMLDivElement>(null);
  const [webgl,canDraw]=useState(()=>detectWebGLSupport()&&typeof ResizeObserver!=="undefined"&&typeof IntersectionObserver!=="undefined");
  const [paused,pause]=useState(prefersReducedMotion);
  const [wire,draw]=useState<Wire>();
  const drag=useRef<{from:number;x:number;y:number;moved:boolean;pointer:number}|null>(null);
  useLayoutEffect(()=>{
    const el=host.current!;
    const resize=()=>setBox({width:el.clientWidth,height:el.clientHeight});
    const observer=typeof ResizeObserver==="undefined"?null:new ResizeObserver(resize);
    observer?.observe(el);resize();
    return ()=>observer?.disconnect();
  },[]);
  const {points,w,h}=useMemo(()=>blueprintLayout(slots,box.width,box.height),[slots,box]);
  const overflow=box.width<w-2||box.height<h-2;
  const overlapIds=new Set(conflicts.flatMap(c=>[c.from,c.to]));
  const bridges=new Map<string,{from:number;to:number}>();
  for(const pair of conflicts)bridges.set(pair.from+"/"+pair.to,pair);
  const pairs=[...bridges.values()];
  const start=points.find(p=>p.id===wire?.from);
  const focus=points.find(p=>p.id===selected);
  const fx=focus?.x,fy=focus?.y;
  useLayoutEffect(()=>{
    const el=host.current;
    if(!el||fx==null||fy==null)return;
    if(fx-82<el.scrollLeft||fx+82>el.scrollLeft+el.clientWidth)el.scrollLeft=fx-el.clientWidth/2;
    if(fy-55<el.scrollTop||fy+90>el.scrollTop+el.clientHeight)el.scrollTop=fy-el.clientHeight/2;
  },[fx,fy]);
  const colors=points.map(p=>p.end<=day?"#baff73":affected.has(p.id)?"#fe86ad":p.start<day?"#ffefaa":p.slack?"#60dafa":"#f8af68");
  const fallback=<svg className="bp-sky" aria-hidden="true" width={w} height={h}>
    {points.map((p,i)=><g key={p.id}>{p.after.map(id=>{
      const a=points.find(n=>n.id===id)!;
      return <path key={id} d={`M${a.x},${a.y} C${(a.x+p.x)/2},${a.y} ${(a.x+p.x)/2},${p.y} ${p.x},${p.y}`} fill="none" stroke={colors[i]} strokeWidth="2"/>;
    })}</g>)}
    {points.map((p,i)=><g key={p.id}><circle cx={p.x} cy={p.y} r={34} fill="#101b33" stroke={colors[i]}/>
      <ellipse cx={p.x} cy={p.y} rx="47" ry="20" transform={`rotate(-30 ${p.x} ${p.y})`} fill="none" stroke={colors[i]}/></g>)}
  </svg>;
  function move(e:PointerEvent<HTMLButtonElement>){
    const d=drag.current;
    if(!d||e.pointerId!==d.pointer)return;
    if(!d.moved&&Math.hypot(e.clientX-d.x,e.clientY-d.y)<6)return;
    d.moved=true;
    const panel=host.current!,bound=panel.getBoundingClientRect();
    if(e.clientX>bound.right-26)panel.scrollLeft+=12;
    if(e.clientX<bound.left+26)panel.scrollLeft-=12;
    if(e.clientY>bound.bottom-24)panel.scrollTop+=10;
    if(e.clientY<bound.top+24)panel.scrollTop-=10;
    const rect=buttons.current!.getBoundingClientRect();
    const x=e.clientX-rect.left,y=e.clientY-rect.top;
    const to=points.find(p=>p.id!==d.from&&Math.abs(p.x-x)<68&&y-p.y>-51&&y-p.y<89)?.id;
    draw({x,y,from:d.from,to});
    return to;
  }
  function cancel(){drag.current=null;draw(undefined);}
  return <div className="bp-stage">
    <div className="bp-viewport" ref={host}>
      <div ref={buttons} className="bp-universe" style={{width:w,height:h}} role="group" aria-label={t.title}>
        {webgl?<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
          <Sky points={points} colors={colors} selected={selected} day={day} conflicts={pairs} paused={paused} onFail={()=>canDraw(false)}/>
        </Suspense></NexusErrorBoundary>:fallback}
        {!webgl&&pairs.length>0&&<svg className="bp-sky" width={w} height={h} aria-hidden="true">
          {pairs.map(({from,to})=>{
            const a=points.find(p=>p.id===from)!,b=points.find(p=>p.id===to)!;
            return <path key={from+"-"+to} d={`M${a.x} ${a.y} Q${(a.x+b.x)/2+68} ${(a.y+b.y)/2-60} ${b.x} ${b.y}`}
              stroke="#ff81a2" strokeDasharray="5 5" strokeWidth="2" fill="none"/>;
          })}
        </svg>}
        {wire&&start&&<svg className="bp-sky bp-draw" width={w} height={h} aria-hidden="true">
          <path d={`M${start.x} ${start.y} Q${(start.x+wire.x)/2} ${(start.y+wire.y)/2-44} ${wire.x} ${wire.y}`}/>
        </svg>}
        {points.map((p,i)=><button type="button" key={p.id} className="bp-node" data-id={p.id}
          style={{left:p.x,top:p.y,"--hue":colors[i]} as CSSProperties} aria-pressed={selected===p.id}
          tabIndex={selected===p.id?0:-1} data-target={wire?.to===p.id} data-connecting={connecting}
          title={p.title} aria-label={(i+1)+". "+(p.title||t.name)+" · "+p.days+" "+t.days}
          onPointerDown={e=>{
            if(!e.isPrimary||e.button!==0)return;
            drag.current={from:p.id,x:e.clientX,y:e.clientY,pointer:e.pointerId,moved:false};
            e.currentTarget.setPointerCapture(e.pointerId);
          }}
          onPointerMove={move}
          onLostPointerCapture={cancel}
          onPointerUp={e=>{
            const d=drag.current;if(!d||e.pointerId!==d.pointer)return;
            const to=move(e);
            if(to!=null)onLink(d.from,to);else if(!d.moved)onSelect(p.id);
            cancel();
          }}
          onClick={e=>{if(!e.detail)onSelect(p.id);}}
          onKeyDown={e=>{
            const direction=["ArrowRight","ArrowDown"].includes(e.key)?1:["ArrowLeft","ArrowUp"].includes(e.key)?-1:0;
            if(!direction&&e.key!=="Home"&&e.key!=="End")return;
            e.preventDefault();
            const next=points[e.key==="Home"?0:e.key==="End"?points.length-1:(i+direction+points.length)%points.length];
            if(!connecting)onSelect(next.id);
            buttons.current?.querySelector<HTMLButtonElement>(`[data-id="${next.id}"]`)?.focus();
          }}>
          <b>{p.end<=day?<Check size={20}/>:String(i+1).padStart(2,"0")}</b>
          {overlapIds.has(p.id)&&<i aria-label={t.collide}>!</i>}
          <span>{p.title||t.name}<small>{p.end===0?t.complete:p.days+(language==="tr"?"g":"d")+" · "+formatDate(p.finish,{month:"short",day:"numeric"},language)}</small></span>
        </button>)}
      </div>
    </div>
    {overflow&&<div className="bp-pan">
      <button type="button" aria-label={t.choose+" −"} onClick={()=>onSelect(points[(points.indexOf(focus!)+points.length-1)%points.length].id)}>‹</button>
      <span>{points.indexOf(focus!)+1}/{points.length}</span>
      <button type="button" aria-label={t.choose+" +"} onClick={()=>onSelect(points[(points.indexOf(focus!)+1)%points.length].id)}>›</button>
    </div>}
    {webgl&&<button type="button" className="bp-motion" aria-label={t.animation} aria-pressed={!paused}
      onClick={()=>pause(!paused)}>{paused?<Play size={13}/>:<Pause size={13}/>}</button>}
  </div>;
}
