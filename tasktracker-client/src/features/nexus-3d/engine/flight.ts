import type { TaskActivity } from "../../../types/taskCollaboration";

export type FlightFilter = "all" | "reviews" | "people" | "status";
export type FlightPoint = { x: number; elapsedX:number; y: number; color: string; id: number };
export type ReviewSpan = { start: TaskActivity; end: TaskActivity; duration: number };
export type FlightArc = { from: number; to: number; height: number };

export const decision = (a:TaskActivity) => a.activityType==="SubmissionApproved" || a.activityType==="ChangesRequested";
export const reviewEvent = (a:TaskActivity) => a.activityType==="SubmissionCreated" || decision(a);
export const personnel = (a:TaskActivity) => /^(User|Invitation|Participant|Responsibility)/.test(a.activityType);
export function flightFilter(events:TaskActivity[], type:FlightFilter, person:number|null) {
  return events.filter(a => (person===null || a.actorUserId===person || a.targetUserId===person)
    && (type==="all" || (type==="reviews" && reviewEvent(a)) || (type==="people" && personnel(a))
      || (type==="status" && a.fromStatus!==a.toStatus && Boolean(a.toStatus))));
}

// Only pair explicit endpoints for the same submission. A truncated history,
// cancellation or a later revision is never evidence that a review took place.
export function reviewSpans(events:TaskActivity[]):ReviewSpan[] {
  const pending=new Map<number,TaskActivity>();
  const spans:ReviewSpan[]=[];
  for(const event of events){
    if(!reviewEvent(event) || event.submissionId==null)continue;
    if(event.activityType==="SubmissionCreated"){
      pending.set(event.submissionId,event);
      continue;
    }
    const start=pending.get(event.submissionId);
    pending.delete(event.submissionId);
    if(!start)continue;
    const duration=Date.parse(event.createdAt)-Date.parse(start.createdAt);
    if(Number.isFinite(duration) && duration>=0)spans.push({start,end:event,duration});
  }
  return spans;
}

// Target turnaround is applied to each closed pair individually. This metric is
// elapsed calendar time above the target, not saved labor or a predicted date.
export function reviewWindow(spans:ReviewSpan[],hours:number){
  const limit=hours*3600000;
  const ordered=spans.slice().sort((a,b)=>b.duration-a.duration);
  const count=ordered.length;
  const middle=Math.floor(count/2);
  const median=count===0?0:(ordered[middle].duration+ordered[Math.floor((count-1)/2)].duration)/2;
  const over=ordered.filter(s=>s.duration>limit);
  return {ordered,median,over,excess:over.reduce((sum,s)=>sum+s.duration-limit,0)};
}

export function betweenEvents(events:TaskActivity[],from:number|null,to:number) {
  const first=events.findIndex(e=>e.id===from), second=events.findIndex(e=>e.id===to);
  if(first<0 || second<0)return;
  const slice=events.slice(Math.min(first,second),Math.max(first,second)+1);
  return {
    ids:new Set(slice.map(a=>a.id)), events:slice,
    duration:Date.parse(slice.at(-1)!.createdAt)-Date.parse(slice[0].createdAt),
    actors:new Set(slice.map(a=>a.actorUserId)).size, decisions:slice.filter(decision).length,
    changes:slice.filter(a=>a.activityType==="ChangesRequested").length,
  };
}

function channel(a:TaskActivity):[string,number]{
  if(a.activityType==="ChangesRequested")return ["#ff8895",.71];
  if(a.activityType==="SubmissionApproved" || a.toStatus==="Completed")return ["#c3ff70",.28];
  if(a.activityType==="SubmissionCreated")return ["#c197ff",.39];
  if(a.activityType==="TaskReopened" || a.activityType==="TaskCancelled")return ["#ffb86d",.67];
  if(personnel(a))return ["#77acff",.64];
  if(a.activityType==="WorkStarted")return ["#5ee9db",.43];
  return ["#73deff",.52];
}

// Points are evenly spaced by event order. Density is kept independent of
// elapsed time so even a rapid burst of updates stays reachable by keyboard.
export function flightTrack(events:TaskActivity[]) {
  const times=events.map(event=>Date.parse(event.createdAt));
  const span=times.at(-1)!-times[0];
  const scalable=span>0 && times.every((t,i)=>Number.isFinite(t) && (!i||times[i-1]<=t));
  let gap=0,longest=-1;
  const points=events.map((event,i)=>{
    const [color,baseline]=channel(event);
    const y=baseline+.054*Math.sin(event.id*2.74);
    const x=events.length<2?.5:.05+.90*i/(events.length-1);
    const elapsedX=scalable?.05+.90*(times[i]-times[0])/span:x;
    if(i && scalable && times[i]-times[i-1]>gap){gap=times[i]-times[i-1];longest=i;}
    return {id:event.id,color,y,x,elapsedX};
  });
  const arcs=reviewSpans(events).map(({start,end,duration})=>({
    from:events.indexOf(start),to:events.indexOf(end),
    height:.17+Math.min(.18,.042*Math.log1p(duration/3600000)),
  }));
  return {points,arcs,scalable,longest,gap};
}

export function nearestEvent(points:FlightPoint[],x:number,y:number,aspect:number,clock:boolean){
  let best=Infinity,index=0;
  for(let i=0;i<points.length;i++){
    const point=points[i];
    // In a burst, vertical separation resolves events sharing a timestamp.
    const dx=Math.abs((clock?point.elapsedX:point.x)-x)*aspect;
    const distance=dx*dx+Math.min(.0016,Math.abs(point.y-y)**2);
    if(distance<best){best=distance;index=i;}
  }
  return index;
}

export function flightTime(ms:number,language:string){
  if(!Number.isFinite(ms)||ms<0)return "—";
  const mins=Math.floor(ms/60000);
  const d=Math.floor(mins/1440),h=Math.floor(mins/60)%24,m=mins%60;
  const labels=language==="tr"?["g","sa","dk"]:["d","h","m"];
  if(!mins)return (ms?"<1":"0")+labels[2];
  return [d,h,m].map((n,i)=>n?n+labels[i]:"").filter(Boolean).join(" ");
}
