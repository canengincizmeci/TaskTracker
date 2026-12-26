import type {TaskAttachment} from "../types/taskAttachment";
import type {TaskSubmission} from "../types/taskSubmission";
import type {TaskMessage} from "../types/taskCollaboration";

export type DeliveryIndex=Pick<TaskSubmission,"id"|"revisionNumber">;
export const lanes=["Task","Message","Submission"] as const;
export type Origin=typeof lanes[number];
export type FileOrder="recent"|"oldest"|"size"|"name";
export const ink={Task:"#61ebff",Message:"#c19bff",Submission:"#befe70"};
const capacity={Task:7,Message:12,Submission:16};
export const radii=[.17,.302,.435];
export type AtlasFile={
  file:TaskAttachment; origin:Origin; message?:TaskMessage; revision?:DeliveryIndex;
  handle:string; occurrences:number;
};

function visible(kind:TaskAttachment["kind"]):kind is Origin {
  return kind==="Task" || kind==="Message" || kind==="Submission";
}

export function catalog(files:TaskAttachment[],taskId:number,revisions:DeliveryIndex[],messages:TaskMessage[]){
  const index=new Map(messages.map(m=>[m.id,m])),deliveries=new Map(revisions.map(r=>[r.id,r]));
  const names=new Map<string,number>(),entries:AtlasFile[]=[];
  for(const file of files){
    if(file.taskRequestId!==taskId || !visible(file.kind))continue;
    const origin=file.kind;
    // Keep suffixes, punctuation, extension and case. Repeated names are
    // useful clues about handoffs, never proof of identical file contents.
    const handle=file.fileName.normalize("NFC");
    names.set(handle,(names.get(handle)??0)+1);
    entries.push({file,origin,handle,occurrences:0,
      message:origin==="Message"&&file.taskMessageId!=null?index.get(file.taskMessageId):undefined,
      revision:origin==="Submission"&&file.taskSubmissionId!=null?deliveries.get(file.taskSubmissionId):undefined,
    });
  }
  for(const e of entries)e.occurrences=names.get(e.handle)!;
  return {entries,groups:[...names.values()].filter(n=>n>1).length};
}

export function searchAtlas(entries:AtlasFile[],query:string,language:string,origin:Origin|null,order:FileOrder,repeated:boolean,trail:string|null){
  const tokens=query.trim().normalize().toLocaleLowerCase(language).split(/\s+/);
  const set=entries.filter(e=>{
    if(trail!==null)return e.handle===trail;
    if((origin&&origin!==e.origin)||(repeated&&e.occurrences<2))return false;
    const text=[e.handle,e.file.uploaderUserName,e.message?.content,e.revision&&"v"+e.revision.revisionNumber]
      .join(" ").normalize().toLocaleLowerCase(language);
    return tokens.every(token=>text.includes(token));
  });
  const newest=(a:AtlasFile,b:AtlasFile)=>Date.parse(b.file.createdAt)-Date.parse(a.file.createdAt)||b.file.id-a.file.id;
  return set.sort((a,b)=>{
    if(trail!==null||order==="oldest")return newest(b,a);
    if(order==="name")return a.handle.localeCompare(b.handle,language)||newest(a,b);
    if(order==="size")return b.file.sizeBytes-a.file.sizeBytes||newest(a,b);
    return newest(a,b);
  });
}

export function companions(entries:AtlasFile[],selected:AtlasFile|undefined){
  if(!selected || (!selected.message&&!selected.revision))return [];
  return entries.filter(other=>other.origin===selected.origin && other.file.id!==selected.file.id &&
    (selected.message?other.message?.id===selected.message.id:other.revision?.id===selected.revision?.id));
}

export type FileNode={id:number;position:number;x:number;y:number;scale:number;origin:Origin;match:boolean;time:number};

export function fileLinks(nodes:FileNode[],selected:number,pin:number|null){
  const matches=nodes.filter(n=>n.match).sort((a,b)=>a.time-b.time||a.id-b.id);
  const segments=matches.slice(1).map((n,i)=>[matches[i],n]);
  const anchor=nodes.find(n=>n.id===pin),active=nodes.find(n=>n.id===selected);
  if(anchor&&active&&!anchor.match)segments.push([active,anchor]);
  return segments.map(([a,b])=>({
    a,b,
    x:.5+((a.x+b.x)/2-.5)*.54-.075*(b.y-a.y),
    y:.5+((a.y+b.y)/2-.5)*.54+.075*(b.x-a.x),
  }));
}
export function fileSky(files:AtlasFile[],index:number){
  const totals={Task:0,Message:0,Submission:0};
  const nodes:FileNode[]=[];
  let page=0;
  const mapped=files.map(({origin},position)=>{
    const row=totals[origin]++;
    const p=Math.floor(row/capacity[origin]);
    if(index===position)page=p;
    return {page:p,position,origin,row:row%capacity[origin]};
  });
  for(const m of mapped){
    if(m.page!==page)continue;
    const e=files[m.position],origin=e.origin;
    const count=Math.min(capacity[origin],totals[origin]-page*capacity[origin]);
    const rank=lanes.indexOf(origin);
    const angle=(m.row/count+.08+.265*rank)*Math.PI*2;
    const radius=radii[rank];
    nodes.push({id:e.file.id,time:Date.parse(e.file.createdAt),origin,position:m.position,x:.5+radius*Math.sin(angle),y:.5-radius*Math.cos(angle),
      scale:Math.max(0,Math.min(1,Math.log2(1+e.file.sizeBytes/1024)/15)),match:e.handle===files[index]?.handle});
  }
  const pages=Math.max(1,...lanes.map(origin=>Math.ceil(totals[origin]/capacity[origin])));
  return {nodes,page,pages,totals,previous:mapped.find(m=>m.page===page-1)?.position,next:mapped.find(m=>m.page===page+1)?.position};
}
