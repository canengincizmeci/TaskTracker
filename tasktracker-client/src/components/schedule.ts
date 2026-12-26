import { secondsLeft, type FocusBlock } from "./focusPlan";
import { focusColors } from "./focusArcs";

export type Slot = {
  path:string; title:string; index:number; fixed:boolean; started:boolean;
  from:number; to:number; original:number; minutes:number; color:string;
};

// Remaining time is rounded *up* for the calendar. Never rewrite the clock of
// a started session. A paused block may have spent part of a minute already.
export function schedule(blocks:FocusBlock[], now:number, budget:number, pinned:Set<string>, fit:boolean) {
  const pending = blocks.flatMap((block,index)=>{
    const left=secondsLeft(block,now);
    if (!left) return [];
    const started=!!block.deadline || left<block.minutes*60;
    const original=Math.ceil(left/60);
    const fixed=started || pinned.has(block.path);
    const minimum=fixed ? original : Math.min(original,5);
    return [{index,block,started,original,fixed,minimum,weight:original-minimum}];
  });
  const minimum=pending.reduce((sum,t)=>sum+t.minimum,0);
  const total=pending.reduce((sum,t)=>sum+t.original,0);
  const canFit=budget>=minimum && budget<total;
  const fraction=fit && canFit ? (budget-minimum)/(total-minimum) : 1;
  // Allocate fractional minutes via rounded cumulative sums. The last slot
  // absorbs rounding error without ever exceeding its original allocation.
  let elapsed=0;
  const slots:Slot[]=pending.map(({index,block,started,original,fixed,minimum,weight})=>{
    const from=Math.round(elapsed);
    elapsed+=minimum+weight*fraction;
    const to=Math.round(elapsed);
    return {path:block.path,title:block.title,index,started,original,fixed,from,to,minutes:to-from,
      color:focusColors[index%focusColors.length]};
  });
  return {minimum,total,canFit,slots,duration:Math.round(elapsed)};
}

// Keep even a 1-minute block selectable. The inverse is used for dragging
// the glowing time boundary, so the line always snaps to the correct minute.
export function arrange(slots:Slot[], budget:number, extent=0) {
  const end=slots.at(-1)?.to || 0;
  const total=Math.max(end,budget,extent,1);
  // Reserve space for every planet, then distribute the rest by duration.
  const base=.64/Math.max(1,slots.length);
  const span=(1-base*slots.length)/total;
  const nodes=slots.map((slot,i)=>{
    const x=slot.from*span+i*base, width=base+slot.minutes*span;
    return {...slot,x,width,center:x+width/2};
  });
  const cell=nodes.find(n=>budget<=n.to);
  const cutoff=budget===total ? 1 : cell ? cell.x+(budget-cell.from)/cell.minutes*cell.width
    : base*nodes.length+budget*span;
  const minuteAt=(x:number)=>{
    const value=Math.max(0,Math.min(x,1));
    const hit=nodes.find(n=>value<=n.x+n.width);
    return Math.round(hit ? hit.from+(value-hit.x)*hit.minutes/hit.width : end+(value-(end*span+nodes.length*base))/span);
  };
  return {nodes,cutoff,minuteAt};
}

export type FlightPath=ReturnType<typeof arrange>;
export function arc(t:number) {
  return .505-.237*Math.sin(t*Math.PI);
}
