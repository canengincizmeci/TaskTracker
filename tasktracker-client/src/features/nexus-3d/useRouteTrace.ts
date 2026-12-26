import { useRef, useState, type PointerEvent } from "react";
import { crossed } from "./engine/tracePlan";
import { stopX,streamY,type Stop } from "./engine/routes";
import type { Point } from "./engine/workMap";

export type TracePoint=Point & {row:number;col:number;stop:Stop};
type Visit={row:number;id:string};
type Stroke={pointer:number;last:Point;first?:TracePoint;seen:Set<string>;initial:Visit[];moved:boolean};

export function useRouteTrace(routes:Stop[][]){
  const [drawing,setDrawing]=useState(false);
  const [order,setOrder]=useState<Visit[]>([]);
  const stroke=useRef<Stroke|null>(null);
  const limit=routes[0].length;
  const points=routes.flatMap((line,row)=>line.map((stop,col)=>{
    const x=stopX(col,line.length);
    return {row,col,x,y:streamY(row,x),stop};
  }));
  // Re-resolve by task identity when data changes during the preview.
  const trace=order.map(v=>points.find(p=>v.row===p.row&&v.id===p.stop.path)).filter(p=>p!=null);
  const undo=()=>setOrder(list=>list.slice(0,-1));
  const clear=()=>setOrder([]);
  const change=()=>{clear();stroke.current=null;setDrawing(!drawing);};
  const visit=(row:number,id:string,remove:boolean)=>{
    setOrder(list=>{
      if(list.some(p=>p.id===id))return remove?list.filter(p=>p.id!==id):list;
      return list.length<limit?[...list,{row,id}]:list;
    });
  };
  const at=(e:PointerEvent<HTMLDivElement>)=>{
    const box=e.currentTarget.getBoundingClientRect();
    return {x:e.clientX-box.left,y:e.clientY-box.top,box};
  };
  const handlers=drawing?{
    onPointerDown(e:PointerEvent<HTMLDivElement>){
      if(!e.isPrimary||e.button!==0||stroke.current)return;
      const {x,y}=at(e);
      const first=points.find(p=>(e.target as Element).closest("[data-stop]")?.getAttribute("data-stop")===p.row+"-"+p.col);
      stroke.current={pointer:e.pointerId,last:{x,y},first,seen:new Set(),initial:order,moved:false};
      e.currentTarget.setPointerCapture(e.pointerId);
    },
    onPointerMove(e:PointerEvent<HTMLDivElement>){
      const drag=stroke.current;
      if(!drag||drag.pointer!==e.pointerId)return;
      const {x,y,box}=at(e);
      if(!drag.moved&&Math.hypot(x-drag.last.x,y-drag.last.y)<5)return;
      const hits=crossed(points.map(p=>({...p,x:p.x*box.width,y:p.y*box.height})),drag.last,{x,y},Math.min(29,box.width*.24/limit));
      if(!drag.moved&&drag.first)hits.unshift(drag.first);
      drag.moved=true;drag.last={x,y};
      for(const hit of hits){
        if(drag.seen.has(hit.stop.path))continue;
        visit(hit.row,hit.stop.path,false);
        drag.seen.add(hit.stop.path);
      }
    },
    onPointerUp(e:PointerEvent<HTMLDivElement>){
      const drag=stroke.current;
      if(!drag||drag.pointer!==e.pointerId)return;
      if(!drag.moved&&drag.first)visit(drag.first.row,drag.first.stop.path,true);
      stroke.current=null;
    },
    onLostPointerCapture(){
      if(stroke.current)setOrder(stroke.current.initial);
      stroke.current=null;
    },
  }:{};
  return {drawing,trace,undo,change,clear,visit,handlers};
}
