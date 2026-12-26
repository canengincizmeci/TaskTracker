import type { Deadline } from "./horizon";
import { focusTitle, workItemPath } from "../../task-universe/types";
import type { FocusTarget } from "../../../components/focusSession";

export const modes=["due","related","review"] as const;
export type Strategy=typeof modes[number];
export type Stop=Deadline & FocusTarget;
export const colors=["#71e5ff","#b2ff71","#d29cff"];

export function candidates(rows:readonly Deadline[],planned:readonly FocusTarget[]):Stop[]{
  const seen=new Set(planned.map(x=>x.path));
  const pool:Stop[]=[];
  for (const row of rows){
    const {task}=row;
    const path=workItemPath(task);
    if(task.nextAction==="View"||task.status==="Completed"||task.status==="Cancelled"||seen.has(path))continue;
    seen.add(path);
    pool.push({...row,path,title:focusTitle(task)});
  }
  return pool;
}

function sameArea(a:Stop,b:Stop){
  return !!a.task.category && a.task.category===b.task.category;
}
export function related(a:Stop,b:Stop){
  return a.task.taskId===b.task.taskId || sameArea(a,b);
}

export function compareRoutes(pool:readonly Stop[],size:number,pins:readonly string[],skip:readonly string[]){
  const blocked=new Set(skip);
  const options=pool.filter(n=>!blocked.has(n.path));
  const lookup=new Map(options.map(n=>[n.path,n]));
  const anchors=[...new Set(pins)].map(path=>lookup.get(path)).filter(n=>n!=null).slice(0,size);
  // Ties preserve Horizon's priority order. Prefer a shared parent, then
  // category. Without an anchor, begin with a cluster that fits the window.
  const families=new Map<number,number>(), categories=new Map<string,number>();
  for(const {task} of options){
    families.set(task.taskId,1+(families.get(task.taskId)??0));
    if(task.category)categories.set(task.category,1+(categories.get(task.category)??0));
  }
  const limit=Math.min(size,options.length);
  return modes.map(mode=>{
    const route=anchors.slice();
    const chosen=new Set(route.map(n=>n.path));
    while(route.length<limit){
      let best:Stop|undefined, score=-1;
      const previous=route.at(-1);
      for(const next of options){
        if(chosen.has(next.path))continue;
        const {task}=next;
        let rank=0;
        if(mode==="review"){
          rank=task.nextAction==="Review"?2:task.nextAction==="Revise"?1:0;
        }else if(mode==="related"){
          if(previous)rank=previous.task.taskId===task.taskId?2:sameArea(previous,next)?1:0;
          else {
            const siblings=Math.min(limit,families.get(task.taskId)??1);
            const peers=Math.min(limit,categories.get(task.category)??1);
            rank=Math.max(siblings,peers)*10+siblings;
          }
        }
        if(rank>score){score=rank;best=next;}
        if(mode==="due"||score===2)break;
      }
      if(!best)break;
      route.push(best);
      chosen.add(best.path);
    }
    return route;
  });
}

// Normalized coordinates shared by the WebGL ribbons and DOM targets.
export const streamY=(lane:number,x:number)=>{
  const s=Math.max(0,Math.min(1,(x-.085)/.25));
  const reach=s*s*(3-2*s);
  return .48+(lane-1)*.308*reach+Math.sin((x-.085)*Math.PI*3+lane*2.4)*.036*reach;
};
export const stopX=(i:number,count:number)=>.24+.72*(i+.5)/count;

type Position={x:number;y:number};
export function transfers(routes:Stop[][],selected:string,manual?:Position[]){
  const stops=manual ? [{x:.11,y:.48},...manual] : routes.flatMap((line,row)=>{
    const col=line.findIndex(s=>s.path===selected);
    const x=stopX(col,line.length);
    return col<0?[]:[{x,y:streamY(row,x)}];
  });
  return stops.slice(1).map((to,i)=>{
    const from=stops[i];
    const side=from.x>to.x?-1:1;
    const bend=Math.abs(from.x-to.x)<.03?-.043:.04*side;
    const a={x:from.x+bend,y:from.y*.83+to.y*.17-.053};
    const b={x:to.x+(bend<0?bend:-bend),y:to.y*.83+from.y*.17-.053};
    return {from,to,a,b};
  });
}
