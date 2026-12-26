import { assignments } from "../../../utils/subtaskLens";
import type { Milestone, Step } from "./blueprint";

export type Conflict={person:number;name:string;from:number;to:number;days:number};

// This is a capacity exercise, not an estimate of hours worked. Only
// unfinished production assignments participate. Reviewers are not inferred.
function production(slot:Milestone) {
  const item=slot.actual;
  if(!item||item.status==="Completed"||item.status==="Cancelled")return [];
  return assignments(item).filter(p=>p.userId>0&&(p.status==="Pending"||p.status==="InProgress"));
}

export function overlaps(slots:Milestone[]){
  const prior=new Map<number,Milestone[]>(),conflicts:Conflict[]=[];
  for(const slot of slots)for(const p of production(slot)){
    const seen=prior.get(p.userId)??[];
    for(const other of seen){
      const days=Math.min(slot.end,other.end)-Math.max(slot.start,other.start);
      if(days>0)conflicts.push({person:p.userId,name:p.userName,from:other.id,to:slot.id,days});
    }
    seen.push(slot);prior.set(p.userId,seen);
  }
  return conflicts;
}

// List scheduling: select an available step, preferring the closest deadline
// on a tie, then reserve every active assignee together. Added edges always
// point from scheduled steps into the remaining set, so cannot form a cycle.
export function levelAssignments(steps:Step[],slots:Milestone[]){
  const finish=new Map<number,number>();
  const reserved=new Map<number,number>();
  const links=new Map<number,Set<number>>();
  const plan=slots.map(slot=>({slot,team:production(slot).map(p=>p.userId)}));
  while(finish.size<slots.length){
    const choices=plan.filter(({slot})=>!finish.has(slot.id)&&slot.after.every(id=>finish.has(id)))
      .map(({slot,team})=>{
        const blockers=new Set<number>();
        const start=slot.after.reduce((max,id)=>Math.max(max,finish.get(id)!),0);
        let available=start;
        for(const actor of team){
          const previous=reserved.get(actor);
          if(previous===undefined)continue;
          const end=finish.get(previous)!;
          if(end>start)blockers.add(previous);
          available=Math.max(available,end);
        }
        return {slot,team,available,blockers};
      })
      .sort((a,b)=>a.available-b.available ||
        (a.slot.actual?.dueDate??"9999").localeCompare(b.slot.actual?.dueDate??"9999") ||
        a.slot.slack-b.slot.slack || a.slot.id-b.slot.id);
    if(!choices.length)return steps;
    const {slot,team,available,blockers}=choices[0];
    finish.set(slot.id,slot.end===0?0:available+slot.days);
    for(const actor of team)reserved.set(actor,slot.id);
    if(blockers.size)links.set(slot.id,blockers);
  }
  return steps.map(s=>links.has(s.id)?{...s,after:[...s.after,...links.get(s.id)!]}:s);
}
