import type { SubTask, SubTaskStatus } from "../../../types/subTask";
import { assignments, reviewTarget, subtaskColors } from "../../../utils/subtaskLens";
import { isOpenSubTask, subTaskLink } from "../../../utils/subTaskWorkflow";

export type Duty={
  key:string; person:number; name:string; status:SubTaskStatus; revision:boolean;
  path:string; review:boolean; color:string;
};
export type Gate={ item:SubTask; duties:Duty[] };
export const gateSize=8;

// One opening in the ring per unresolved child. Each latch belongs to a
// specific assignment period and submission, not just a display name.
export function launchGates(items:SubTask[],locked:boolean):Gate[]{
  return items.filter(item=>isOpenSubTask(item.status)).map(item=>{
    const duties:Duty[]=[];
    for(const p of assignments(item)){
      if(!isOpenSubTask(p.status))continue;
      const review=reviewTarget(item,p.userId,locked);
      const revision="needsRevision" in p && !!p.needsRevision;
      duties.push({
        key:[item.id,item.version,p.userId,"assignmentId" in p?p.assignmentId:0,p.status,p.latestSubmissionId,revision].join("/"),
        person:p.userId,name:p.userName??"",status:p.status,revision,review:!!review,
        color:revision?"#ff8b9e":subtaskColors[p.status],
        path:subTaskLink(item.taskRequestId,item.id,review),
      });
    }
    // An open subtask without any open participant still needs resolution.
    if(!duties.length) duties.push({key:item.id+"/"+item.version+"/open",person:0,name:"",status:item.status,
      color:subtaskColors[item.status],revision:false,path:subTaskLink(item.taskRequestId,item.id),review:false});
    return {item,duties};
  });
}

export function projectLaunch(gates:Gate[],selected:ReadonlySet<string>){
  const people=new Map<number,{id:number;name:string;duties:Duty[];clears:number}>();
  const active=gates.map(g=>{
    const left=g.duties.filter(d=>!selected.has(d.key));
    for(const d of g.duties){
      const p=people.get(d.person)??{id:d.person,name:d.name,duties:[],clears:0};
      p.duties.push(d);
      if(left.length && left.every(other=>other.person===d.person) && left[0]===d)p.clears++;
      people.set(d.person,p);
    }
    return {...g,left};
  });
  return {
    active,people:[...people.values()],remaining:active.filter(g=>g.left.length).length,
    picked:active.flatMap(g=>g.duties.filter(d=>selected.has(d.key)).map(d=>({d,gate:g}))),
  };
}

export function toggleDuties(checked:ReadonlySet<string>,duties:Duty[]){
  const next=new Set(checked);
  const remove=duties.every(d=>checked.has(d.key));
  for(const d of duties)if(remove)next.delete(d.key);else next.add(d.key);
  return next;
}

export function launchTargets(picked:ReturnType<typeof projectLaunch>["picked"],planned:readonly {path:string}[]){
  const paths=new Set(planned.map(item=>item.path));
  return picked.flatMap(({gate,d})=>{
    if(paths.has(d.path))return [];
    paths.add(d.path);
    return [{path:d.path,title:d.review && d.name ? gate.item.title+" · "+d.name:gate.item.title}];
  });
}

export type Sector={id:number;colors:string[];set:boolean[];active:boolean};
export function sectors(gates:Gate[],checked:Set<string>,selected:number):Sector[]{
  return gates.map(({item,duties})=>({
    id:item.id,colors:duties.map(d=>d.color),set:duties.map(d=>checked.has(d.key)),active:selected===item.id,
  }));
}

export function spoke(i:number,count:number){
  return (i+.5)*2*Math.PI/count;
}
