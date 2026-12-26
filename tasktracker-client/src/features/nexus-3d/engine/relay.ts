import type { Task } from "../../../types/task";
import type { WorkspaceMember } from "../../../types/workspace";
import { dayIndex } from "./horizon";

export type Person = {id:number; name:string; count:number};
export type Transfer = { task:Task; from:number; to:number; day:number|null; review:boolean };
export type Track = { person:Person; incoming:number; outgoing:number; review:number; late:number; x:number; y:number };
export type RelayFrame = { tracks: Track[]; current:number; selected:number | undefined; paused:boolean };
export const flowColor={in:"#64e8f7",out:"#d2a2ff",late:"#ff927f"};
export const trackLimit=6;
const importance:Record<string,number>={Critical:4,High:3,Medium:2,Low:1};

// In review, work goes back to the owner. A self-assignment or missing assignee
// stays local, so there is no invented second endpoint or duplicate count.
export function network(tasks:Task[],members:WorkspaceMember[]){
  const people=new Map<number,Person>();
  for(const m of members) people.set(m.userId,{id:m.userId,name:m.userName,count:0});
  function include(id:number,name:string){
    if(!people.has(id))people.set(id,{id,name:name||"#"+id,count:0});
    people.get(id)!.count++;
  }
  const edges:Transfer[]=[];
  for(const task of tasks){
    if(task.canView===false || task.activity===false || !["Pending","InProgress","InReview"].includes(task.status))continue;
    const peer=task.assigneeUserId??task.ownerId;
    include(task.ownerId,task.ownerUserName);
    if(peer!==task.ownerId)include(peer,task.assigneeUserName??"");
    const review=task.status==="InReview";
    const day=task.dueDate?dayIndex(task.dueDate):NaN;
    edges.push({task,day:Number.isFinite(day)?day:null,review,from:review?peer:task.ownerId,to:review?task.ownerId:peer});
  }
  edges.sort((a,b)=>(a.day??Infinity)-(b.day??Infinity)
    || (importance[b.task.priority]??0)-(importance[a.task.priority]??0)
    || Number(b.review)-Number(a.review)||a.task.id-b.task.id);
  return {edges,people,centers:[...people.values()].sort((a,b)=>b.count-a.count)};
}

export type Category="all"|"in"|"out"|"review"|"local";
export type Window=number|"all"|"undated";
export function byDay(data:Transfer[],today:number,until:Window){
  const days=Array.from({length:8},()=>0);
  let undated=0;
  const visible=data.filter(({day})=>{
    if(day===null)undated++;
    else if(day<today+7) days[Math.max(0,day-today+1)]++;
    return until==="all" || (until==="undated"?day===null:day!==null&&day<=today+until);
  });
  return {days,undated,visible};
}

export function filterTransfers(rows:Transfer[],id:number,category:Category){
  return rows.filter(edge=>{
    switch (category){
      case "in":return edge.to===id && edge.from!==id;
      case "out":return edge.from===id && edge.to!==id;
      case "review":return edge.review;
      case "local":return edge.from===edge.to;
      default:return true;
    }
  });
}
export function peers(rows:Transfer[],people:Map<number,Person>,center:number,today:number){
  const map=new Map<number,Track>();
  for(const row of rows){
    const id=row.from===center?row.to:row.from;
    const person=people.get(id);
    if(id===center || !person)continue;
    let track=map.get(id);
    if(!track){
      track={person,incoming:0,outgoing:0,review:0,late:0,x:0,y:0};
      map.set(id,track);
    }
    if(row.from===center)track.outgoing++;else track.incoming++;
    if(row.review)track.review++;
    if(row.day!=null&&row.day<today)track.late++;
  }
  return [...map.values()].sort((a,b)=>b.late-a.late||b.review-a.review||
    b.outgoing+b.incoming-a.outgoing-a.incoming||a.person.id-b.person.id);
}

// Clockwise from the top. Keep the bottom free for navigation and the
// central 30% clear for the selected name, even on narrow screens.
const slots=[
  [],
  [[.83,.45]],
  [[.17,.45],[.83,.45]],
  [[.50,.13],[.80,.61],[.20,.61]],
  [[.21,.27],[.79,.27],[.79,.63],[.21,.63]],
  [[.50,.13],[.82,.36],[.72,.71],[.28,.71],[.18,.36]],
  [[.315,.18],[.685,.18],[.83,.45],[.685,.72],[.315,.72],[.17,.45]],
];
export function constellation(tracks:Track[],page:number){
  const group=tracks.slice(page*trackLimit,(page+1)*trackLimit);
  return group.map((track,i)=>{
    const [x,y]=slots[group.length][i];
    return {...track,x,y};
  });
}
