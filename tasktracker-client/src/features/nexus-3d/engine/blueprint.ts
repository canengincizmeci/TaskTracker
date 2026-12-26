import { normalizeText, validText } from "../../../validation/text";
import { dayIndex, dayString } from "./horizon";
import type { SubTask } from "../../../types/subTask";

export const stepLimit=18;
export const dayLimit=90;
export type Step={id:number; title:string; days:number; after:number[]};
export type Milestone=Step & {
  start:number; end:number; slack:number; rank:number; finish:string; actual?:SubTask; ambiguous:boolean;
};
export type Sketch={steps:Step[]; prefix:string; malformed:boolean};
const marker=/^◇ (?:Blueprint|İş planı)$/mu;
const line=/^(\d+)\. (.+) · ([1-9]\d?)[dg](?: ← (\d+(?:, \d+)*))?$/u;
const key=(title:string)=>normalizeText(title).normalize("NFC");

export function validSteps(steps:Step[]){
  const ids=new Set(steps.map(s=>s.id));
  const titles=new Set(steps.map(s=>key(s.title)));
  return steps.length>0 && steps.length<=stepLimit && ids.size===steps.length && titles.size===steps.length &&
    steps.every(s=>validText(s.title,"subTaskTitle") && !/[\r\n\u2028\u2029]/.test(s.title) &&
    Number.isInteger(s.days) && s.days>=1 && s.days<=dayLimit &&
    new Set(s.after).size===s.after.length && s.after.every(id=>ids.has(id))) &&
    sequence(steps).length===steps.length;
}

// Only edit a complete, well-formed block at the very end of a description.
// Unknown prose and malformed outlines must survive untouched.
export function readSketch(description:string):Sketch {
  const found=marker.exec(description);
  if(!found)return {steps:[],prefix:description,malformed:false};
  const bad={steps:[],prefix:description,malformed:true};
  const rows=description.slice(found.index).trimEnd().split(/\r?\n/).slice(1);
  if(rows.length>stepLimit)return bad;
  const steps:Step[]=[];
  for(const row of rows){
    const m=line.exec(row);
    if(!m||Number(m[1])!==steps.length+1)return bad;
    steps.push({id:Number(m[1]),title:m[2],days:Number(m[3]),after:m[4]?.split(", ").map(Number)??[]});
  }
  return validSteps(steps)?{steps,prefix:description.slice(0,found.index).trimEnd(),malformed:false}:bad;
}

export function writeSketch(prefix:string,steps:Step[],language:string){
  const tr=language==="tr";
  const positions=new Map(steps.map((s,i)=>[s.id,i+1]));
  const lines=steps.map((s,i)=>
    (i+1)+". "+normalizeText(s.title)+" · "+s.days+(tr?"g":"d")+
    (s.after.length?" ← "+s.after.map(id=>positions.get(id)).join(", "):""));
  return [prefix.trimEnd(),[tr?"◇ İş planı":"◇ Blueprint",...lines].join("\n")].filter(Boolean).join("\n\n");
}

export function stepsFromLines(text:string,chain:boolean,firstId=1){
  return text.split(/\r?\n/).map(title=>normalizeText(title.replace(/^\s*(?:[-*•]|\d+[.)])\s+(?:\[[ xX]\]\s*)?/,"")))
    .filter(Boolean).map((title,i)=>({id:firstId+i,title,days:1,after:chain&&i?[firstId+i-1]:[]}));
}

function sequence(steps:Step[]){
  const sorted:Step[]=[];
  const seen=new Set<number>();
  for(;;){
    const step=steps.find(s=>!seen.has(s.id) && s.after.every(id=>seen.has(id)));
    if(!step)break;
    sorted.push(step);seen.add(step.id);
  }
  return sorted;
}

export function toggleLink(steps:Step[],from:number,to:number){
  if(from===to||!steps.some(s=>s.id===from)||!steps.some(s=>s.id===to))return null;
  const updated=steps.map(s=>s.id===to?{...s,after:s.after.includes(from)?s.after.filter(i=>i!==from):[...s.after,from]}:s);
  return sequence(updated).length===steps.length?updated:null;
}

export function withoutStep(steps:Step[],id:number){
  return steps.filter(step=>step.id!==id).map(step=>({...step,after:step.after.filter(n=>n!==id)}));
}

// Calendar-day critical path. End offsets are exclusive so a one-day task
// starting today finishes today. Completed title matches use no future days.
export function schedule(steps:Step[],start:string,items:readonly SubTask[]=[],delay?:{id:number;days:number}){
  const sorted=sequence(steps);
  const slots=new Map<number,Milestone>();
  const actuals=new Map<string,SubTask[]>();
  for(const item of items){
    const k=key(item.title);
    const pool=actuals.get(k)??[];
    pool.push(item);actuals.set(k,pool);
  }
  let total=0;
  for(const s of sorted){
    const match=actuals.get(key(s.title));
    const ambiguous=(match?.length??0)>1 || steps.some(n=>n!==s && key(n.title)===key(s.title));
    const actual=ambiguous?undefined:match?.[0];
    const parents=s.after.map(id=>slots.get(id)!);
    const rank=parents.reduce((max,p)=>Math.max(max,p.rank+1),0);
    const begin=actual?.status==="Completed"?0:parents.reduce((max,p)=>Math.max(max,p.end),0);
    const end=actual?.status==="Completed"?0:begin+s.days+(delay?.id===s.id?delay.days:0);
    total=Math.max(total,end);
    slots.set(s.id,{...s,actual,ambiguous,rank,start:begin,end,slack:0,finish:dayString(dayIndex(start)+Math.max(0,end-1))});
  }
  const latest=new Map<number,number>();
  for(const step of sorted.reverse()){
    const slot=slots.get(step.id)!;
    const end=latest.get(step.id)??total;
    slot.slack=end-slot.end;
    if(slot.actual?.status==="Completed")continue;
    for(const id of step.after)latest.set(id,Math.min(latest.get(id)??total,slot.slack+slot.start));
  }
  const slotsInOrder=steps.flatMap(s=>slots.has(s.id)?[slots.get(s.id)!]:[]);
  return {slots:slotsInOrder,total,finish:dayString(dayIndex(start)+Math.max(total-1,0))};
}

export type Placed=Milestone & {x:number;y:number;no:number};
export function blueprintLayout(slots:Milestone[],width:number,height:number){
  const counts=new Map<number,number>(),used=new Map<number,number>();
  for(const s of slots)counts.set(s.rank,1+(counts.get(s.rank)??0));
  const cols=Math.max(1,counts.size);
  const rows=Math.max(1,...counts.values());
  if(cols===1 && slots.length>=3){
    const across=Math.ceil(Math.sqrt(slots.length*1.5));
    const down=Math.ceil(slots.length/across);
    const w=Math.max(width,across*182+22),h=Math.max(height,down*156+35);
    const points=slots.map((s,i)=>({...s,no:i+1,x:(i%across+.5)*w/across,
      y:(Math.floor(i/across)+.5)*h/down-12+Math.sin(i*1.4)*8}));
    return {points,w,h};
  }
  const w=Math.max(width,cols*168+46),h=Math.max(height,rows*142+56);
  const points=slots.map((s,i)=>{
    const lane=used.get(s.rank)??0;
    used.set(s.rank,lane+1);
    const x=cols===1?w/2:106+s.rank*(w-212)/(cols-1);
    const count=counts.get(s.rank)!;
    const y=h/2-14+(lane-(count-1)/2)*Math.min(190,(h-50)/count)+
      (count===1 && cols>2 ? Math.sin(s.rank*2.48-.42)*Math.min(62,h*.15):0);
    return {...s,x,y,no:i+1};
  });
  return {w,h,points};
}
