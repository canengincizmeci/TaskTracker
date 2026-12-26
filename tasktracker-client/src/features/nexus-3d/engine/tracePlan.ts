import { focusColors } from "../../../components/focusArcs";
import type { FocusTarget } from "../../../components/focusSession";
import type { Point, WorkMap } from "./workMap";

export function stepColor(index:number) {
  return focusColors[index % focusColors.length];
}

// A plan can span other filters or pages. Never draw a shortcut across
// an off-map block, or imply a parent link where one doesn't exist.
export function traceMap(map:WorkMap, plan: readonly FocusTarget[]): WorkMap {
  const points=plan.map(block=>map.satellites.find(s=>s.node.detailPath===block.path));
  return {...map, routes:points.flatMap((from,i)=>{
    const to=points[i+1];
    return from && to ? [{from,to,color:stepColor(i),related:[from.node.id,to.node.id],step:i}] : [];
  })};
}

// Sample the swept segment, not just the most recent pointer position. A fast
// stylus or a sparse pointer event stream can cross several targets at once.
export function crossed<T extends Point>(satellites:T[], a:Point,b:Point,radius=12) {
  const dx=b.x-a.x, dy=b.y-a.y;
  const lengthSquared=dx*dx+dy*dy;
  if (!lengthSquared) return [];
  return satellites.flatMap(s=>{
    const t=Math.max(0,Math.min(1,((s.x-a.x)*dx+(s.y-a.y)*dy)/lengthSquared));
    return Math.hypot(s.x-a.x-t*dx,s.y-a.y-t*dy)<=radius ? [{t,s}] : [];
  }).sort((left,right)=>left.t-right.t).map(hit=>hit.s);
}
