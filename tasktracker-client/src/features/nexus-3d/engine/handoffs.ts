import type { Duty, Gate } from "./launch";

export type RouteKind="team"|"short"|"due";
export type Opening=Gate & {left:Duty[]};
export type HandoffRoute={items:Opening[]; people:Set<number>; steps:number};
const urgency={Critical:0,High:1,Medium:2,Low:3};

function byDeadline(a:Opening,b:Opening){
  const left=a.item.dueDate?.slice(0,10)??"9999",right=b.item.dueDate?.slice(0,10)??"9999";
  return left.localeCompare(right) || urgency[a.item.priority]-urgency[b.item.priority] || a.item.id-b.item.id;
}
function summarize(items:Opening[]):HandoffRoute{
  const people=new Set<number>();
  let steps=0;
  for(const g of items){
    for(const d of g.left)people.add(d.person);
    steps+=g.left.length;
  }
  return {items,people,steps};
}

// For small sets search every combination. Larger lists use a bounded greedy
// pass favoring overlap and people already involved in the proposed route.
function sharedTeam(sorted:Opening[],n:number,short:HandoffRoute){
  if(n===sorted.length||n===1)return short;
  if(sorted.length<=15){
    let best=short;
    const partial:Opening[]=[];
    function walk(start:number){
      if(partial.length===n){
        const test=summarize([...partial]);
        if(test.people.size<best.people.size || (test.people.size===best.people.size && test.steps<best.steps))best=test;
        return;
      }
      for(let i=start;i<=sorted.length-n+partial.length;i++){
        partial.push(sorted[i]);walk(i+1);partial.pop();
      }
    }
    walk(0);
    return best;
  }
  const use=new Map<number,number>();
  for(const item of sorted)for(const d of item.left)use.set(d.person,(use.get(d.person)??0)+1);
  const pool=sorted.map(g=>({g,people:new Set(g.left.map(d=>d.person)),
    coverage:g.left.reduce((sum,d)=>sum+(use.get(d.person)??0),0)}));
  const team=new Set<number>(),chosen:Opening[]=[];
  const missing=(p:typeof pool[number])=>{
    let count=0;
    for(const id of p.people)if(!team.has(id))count++;
    return count;
  };
  // After 32 adaptive choices, rank the rest in one pass.
  while(chosen.length<n && chosen.length<32){
    let next=0,cost=Infinity;
    for(let i=0;i<pool.length;i++){
      const count=missing(pool[i]);
      if(count<cost||(count===cost&&pool[i].coverage>pool[next].coverage)){next=i;cost=count;}
    }
    const pick=pool.splice(next,1)[0];
    chosen.push(pick.g);pick.people.forEach(id=>team.add(id));
  }
  if(chosen.length<n){
    pool.sort((a,b)=>missing(a)-missing(b)||b.coverage-a.coverage);
    chosen.push(...pool.slice(0,n-chosen.length).map(row=>row.g));
  }
  const candidate=summarize(chosen);
  return candidate.people.size<short.people.size ? candidate : short;
}

export function handoffRoutes(open:Opening[],requested:number,away:ReadonlySet<number>){
  // A single unavailable assignment blocks the whole subtask. Completed or
  // already simulated assignments never count against a teammate twice.
  const eligible=open.filter(g=>g.left.length && g.left.every(d=>!away.has(d.person))).sort(byDeadline);
  const count=Math.min(eligible.length,Math.max(1,Math.trunc(requested)||1));
  const due=summarize(eligible.slice(0,count));
  const sorted=[...eligible].sort((a,b)=>a.left.length-b.left.length);
  const short=summarize(sorted.slice(0,count));
  const team=sharedTeam(sorted,count,short);
  return {count,eligible:eligible.length,routes:{team,short,due}};
}
