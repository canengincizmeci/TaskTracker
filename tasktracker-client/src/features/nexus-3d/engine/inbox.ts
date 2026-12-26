import type { Notification } from "../../../types/notification";
import { notificationText } from "../../../i18n/notificationText";
import type { Language } from "../../../i18n/language";

export const colors = {
  review:"#ac92ff", revision:"#ff9673", assigned:"#64eafa", invitation:"#ffd574", access:"#ff99cd", progress:"#b5ff79", other:"#a5c2ea",
};
export type Band = keyof typeof colors;
export type Kind = Band|"all";
export type Sort = "recent"|"oldest"|"most";
export type SweepFilter = { query:string; kind:Kind; unread:boolean; family:boolean; sort:Sort };
export const allSignals:SweepFilter={query:"",kind:"all",unread:false,family:false,sort:"recent"};
export function band(item:Notification):Band{
  const key=item.templateKey??"";
  if(/^(sub)?task_review_pending_v1$/.test(key))return "review";
  if(/^(sub)?task_revision_requested_v1$/.test(key))return "revision";
  if(/^task_invitation(_accepted|_rejected)?_v1$/.test(key)||item.type===0)return "invitation";
  if(/^(sub)?task_(assigned|unassigned|reassigned)_v1$/.test(key))return "assigned";
  if(/^task_access_/.test(key))return "access";
  if(/^(sub)?task_(started|approved|cancelled|reopened)_v1$/.test(key))return "progress";
  return "other";
}

// A destination is an identity hint only. Shared list URLs, unknown routes
// and reused names never merge unrelated updates or grant navigation.
export function destination(item:Notification,family:boolean){
  const single="notice/"+item.id;
  const match=/^\/tasks\/(task-detail|invitations)\/([1-9]\d*)(?:\?([^#]*))?$/.exec(item.redirectUrl??"");
  if(!match)return single;
  if(match[1]==="invitations")return "invite/"+match[2];
  const ids=new URLSearchParams(match[3]).getAll("subtask");
  if(ids.length>1 || (ids.length===1&&!/^[1-9]\d*$/.test(ids[0])))return single;
  return "task/"+match[2]+(family||!ids.length?"":"/"+ids[0]);
}

export type Cluster={key:string; items:Notification[]; unread:number};
export function clusters(items:Notification[],filter:SweepFilter,language:Language){
  const groups=new Map<string,Cluster>();
  const q=filter.query.trim().toLocaleLowerCase(language);
  for(const item of items){
    if(filter.unread&&item.isRead)continue;
    if(filter.kind!=="all"&&band(item)!==filter.kind)continue;
    if(q){
      const {title,message}=notificationText(item,language);
      if(![title,message,item.templateTaskTitle,item.templateActorName].some(s=>s?.toLocaleLowerCase(language).includes(q)))continue;
    }
    const key=destination(item,filter.family);
    const group=groups.get(key)??{key,items:[],unread:0};
    group.items.push(item);
    if(!item.isRead)group.unread++;
    groups.set(key,group);
  }
  const result=[...groups.values()];
  if(filter.sort==="most")result.sort((a,b)=>b.unread-a.unread);
  if(filter.sort==="oldest"){
    const first=new Map(result.map(g=>[g.key,g.items.findLast(n=>!n.isRead)]));
    const age=(g:Cluster)=>{
      const time=Date.parse(first.get(g.key)?.createdAt??"");
      return Number.isFinite(time)?time:Number.MAX_SAFE_INTEGER;
    };
    result.sort((a,b)=>age(a)-age(b));
  }
  return result;
}

// A pass stores only IDs in memory. Live arrivals stay outside its boundary,
// and a reconnect or refresh can never resurrect displaced notification text.
export type Pass={seed:number[][]; checked:string[]; later:string[]};
export function beginPass(groups:Cluster[]):Pass{
  const seed=groups.map(g=>g.items.filter(i=>!i.isRead).map(i=>i.id)).filter(ids=>ids.length);
  return {seed,checked:[],later:[]};
}
export function projectPass(pass:Pass,items:Notification[]){
  const live=new Map(items.map(i=>[i.id,i]));
  const groups=pass.seed.flatMap(ids=>{
    const visible=ids.flatMap(id=>live.get(id)??[]);
    if(!visible.length)return [];
    return [{key:"pass/"+ids[0],items:visible,unread:visible.filter(i=>!i.isRead).length}];
  });
  const later=new Set(pass.later),checked=new Set(pass.checked);
  const open=groups.filter(g=>!checked.has(g.key)&&!later.has(g.key));
  const deferred=groups.filter(g=>later.has(g.key));
  return {groups,open,deferred,checked:groups.length-open.length-deferred.length};
}

export function decide(pass:Pass,key:string,defer:boolean){
  const checked=pass.checked.filter(k=>k!==key),later=pass.later.filter(k=>k!==key);
  (defer?later:checked).push(key);
  return {...pass,checked,later};
}

export type Beacon={x:number;y:number;size:number;tint:string;layers:number;unread:boolean};
export function positionBeacons(groups:Cluster[],width:number):Beacon[]{
  const spacing=Math.min(width/Math.max(groups.length,1),122);
  return groups.map((group,i)=>{
    const heat=1-1/(group.unread+1);
    return {
      x:.5+(i-(groups.length-1)/2)*spacing/width,
      y:.575-.16*heat,
      size:Math.min(spacing*.3,21+8*heat),
      tint:colors[band(group.items[0])],layers:Math.min(6,group.items.length),unread:!!group.unread,
    };
  });
}
