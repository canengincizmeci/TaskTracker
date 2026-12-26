import type { TaskMessage } from "../types/taskCollaboration";
import type { TaskAttachment } from "../types/taskAttachment";
import { formatDate } from "../i18n/format";
import type { Language } from "../i18n/language";

export const signalColors=["#68e9fc","#cb9aff","#ffba7c","#afff7a","#ff89bc","#73aaff","#f2db70"];
export type Signal = {
  message:TaskMessage; question:boolean; files:string[]; hue:string; fileCount:number; terms:string;
};
export type WindowSignal=Signal & {x:number;y:number;row:number};
export type SignalMode="all"|"questions"|"assets"|"collection";

function fold(s:string,language:Language) {
  return s.toLocaleLowerCase(language).normalize("NFD").replace(/\p{M}/gu,"");
}

export function signals(messages: readonly TaskMessage[], files:readonly TaskAttachment[],language:Language){
  const names=new Map<number,string[]>();
  for(const file of files){
    if(file.kind!=="Message"||file.taskMessageId==null)continue;
    const list=names.get(file.taskMessageId)??[];
    list.push(file.fileName);
    names.set(file.taskMessageId,list);
  }
  const people=new Map<number,{name:string;hue:string;count:number}>();
  const steps=messages.map(message=>{
    const {senderUserId:id,senderUserName:name,content,deliveryFileCount}=message;
    const old=people.get(id);
    const hue=old?.hue??signalColors[people.size%signalColors.length];
    people.set(id,{name,hue,count:(old?.count??0)+1});
    const files=names.get(message.id)??[];
    const question=/[?？؟]/u.test((content??"").replace(/https?:\/\/\S+/giu,""));
    return {message,hue,question,files,fileCount:Math.max(files.length,deliveryFileCount??0),
      terms:fold([name,content,...files].join(" "),language)};
  });
  return {steps,people};
}

export function filtered(steps: readonly Signal[],language:Language,query:string,sender:number | null,mode:SignalMode,picked:Set<number>){
  const keywords=fold(query,language).trim().split(/\s+/);
  return steps.filter(s=>(sender==null || s.message.senderUserId===sender)
    && (mode==="all" || (mode==="questions"? s.question:mode==="assets"? s.fileCount>0:picked.has(s.message.id)))
    && keywords.every(k=>s.terms.includes(k)));
}

export function sameMessages(frame:readonly number[], current:readonly Signal[]) {
  return frame.length===current.length && current.every((s,i)=>s.message.id===frame[i]);
}

// Work from the complete loaded history. Search results skip messages, so a
// gap between matches can't determine whether the conversation went quiet.
export function longestGap(messages:readonly TaskMessage[]){
  let minutes=0,index=-1;
  for(let i=1;i<messages.length;i++){
    const elapsed=(Date.parse(messages[i].createdAt)-Date.parse(messages[i-1].createdAt))/60000;
    if(elapsed>=60 && elapsed>minutes){minutes=elapsed;index=i;}
  }
  return index<0?null:{index,minutes:Math.floor(minutes)};
}

export type SignalRange={
  frame:number[];anchor:number;end:number;base:ReadonlySet<number>;picked:Set<number>;
};

// Reverse a Shift selection without dropping messages collected before it.
// After a live change or a filter switch old column indices are no longer safe.
export function extendRange(matches:readonly Signal[],picked:ReadonlySet<number>,from:number,to:number,range?:SignalRange):SignalRange{
  const prior=range?.end===from && range.picked===picked && sameMessages(range.frame,matches)?range:undefined;
  const anchor=prior?.anchor??from;
  const base=prior?.base??picked;
  const end=Math.max(0,Math.min(matches.length-1,to));
  const result=new Set(base);
  const frame=prior?.frame??matches.map(s=>s.message.id);
  for(const id of frame.slice(Math.min(anchor,end),Math.max(anchor,end)+1))result.add(id);
  return {frame,anchor,end,base,picked:result};
}

// The source has no reply-to field. Columns denote message order and the
// connecting line is chronological. A lane belongs to a participant.
export function arrangeSignals(steps:Signal[],index:number,span:number,origin?:number) {
  const within=origin!=null && index>=origin && index<origin+span;
  const start=Math.max(0,Math.min(steps.length-span,within?origin:index-Math.floor(span/2)));
  const frame=steps.slice(start,start+span);
  const authors=Array.from(new Set(frame.map(step=>step.message.senderUserId)));
  const n=authors.length;
  const points:WindowSignal[]=frame.map((s,i)=>{
    const row=authors.indexOf(s.message.senderUserId);
    const x=(i+.5)/frame.length;
    const y=.47+(row-(n-1)*.5)*Math.min(.22,.515/Math.max(1,n-1))+.032*Math.sin(5*x+row*1.27);
    return {...s,row,x,y};
  });
  return {points,start};
}

export function excerpt(s:Signal,language:Language) {
  const {message,files}=s;
  const stamp=formatDate(message.createdAt,{month:"short",day:"numeric",hour:"2-digit",minute:"2-digit",hourCycle:"h23"},language);
  const text=message.content?.trim()||files.join(", ")||(language==="tr"?"Ek":"Attachment");
  const chars=Array.from(text.replace(/\s+/gu," "));
  const quote=chars.length>220 ? chars.slice(0,220).join("").trimEnd()+"…" : chars.join("");
  return "> "+message.senderUserName+" · "+stamp+"\n> "+quote;
}

export function appendQuotes(draft:string,source:readonly Signal[],language:Language) {
  const text=source.map(s=>excerpt(s,language)).join("\n\n");
  return text ? draft+(draft.trim()?"\n\n":"")+text+"\n\n" : draft;
}
