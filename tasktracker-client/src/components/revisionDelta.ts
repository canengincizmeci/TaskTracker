import type { SubTaskSubmission } from "../types/subTask";
import type { TaskAttachment } from "../types/taskAttachment";

export type Revision = SubTaskSubmission;
export type Delta = { kind:"same" | "add" | "remove"; text:string };
export const revNo=(item:Revision)=>item.participantRevision ?? item.revisionNumber;

// Group by stable identities, never presentation names. A second assignment
// period for the same person starts a different chain of evidence.
export function revisionChains(items:readonly Revision[]) {
  const groups=new Map<string,Revision[]>();
  for(const item of items){
    if(!Number.isSafeInteger(item.submittedByUserId)||item.submittedByUserId<=0)continue;
    const key=item.submittedByUserId+"/"+(item.assignmentId ?? "task");
    let chain=groups.get(key);
    if(!chain){chain=[];groups.set(key,chain);}
    chain.push(item);
  }
  return [...groups.values()].filter(chain=>chain.length>1)
    .map(chain=>chain.sort((a,b)=>a.revisionNumber-b.revisionNumber||a.id-b.id))
    .sort((a,b)=>b.at(-1)!.revisionNumber-a.at(-1)!.revisionNumber);
}

function tokens(text:string) {
  return text.match(/[\p{Letter}\p{Mark}\p{Number}_]+|[\t ]+|\r\n|./gsu) ?? [];
}

// Anchor long unchanged passages before spending the bounded alignment budget.
// Scan B once and take the next matching eight-token window in A. Windows are
// exact, ordered and non-overlapping even when paragraphs repeat.
function* matchingRuns(a:string[],b:string[],start:number,endA:number,endB:number){
  const size=8;
  const windows=new Map<string,number[]>();
  for(let i=endA-size;i>=start;i--){
    const key=JSON.stringify(a.slice(i,i+size));
    const list=windows.get(key);
    if(list)list.push(i);else windows.set(key,[i]);
  }
  let left=start,right=start;
  for(let j=start;j<=endB-size&&left<=endA-size;){
    const list=windows.get(JSON.stringify(b.slice(j,j+size)));
    while(list?.length&&list.at(-1)!<left)list.pop();
    if(!list?.length){j++;continue;}
    let i=list.pop()!;
    while(i>left&&j>right&&a[i-1]===b[j-1]){i--;j--;}
    let count=size;
    while(i+count<endA&&j+count<endB&&a[i+count]===b[j+count])count++;
    yield {i,j,count};
    left=i+count;right=j+count;j=right;
  }
}

// Preserve punctuation and whitespace, trim common edges before aligning words.
// Cap total matrix cells even when a long document produces many small gaps.
export function compareText(before:string,after:string):Delta[] {
  const a=tokens(before), b=tokens(after);
  const parts:Delta[]=[];
  const push=(kind:Delta["kind"],text:string)=>{
    if(!text)return;
    const prior=parts.at(-1);
    if(prior?.kind===kind)prior.text+=text;
    else parts.push({kind,text});
  };
  let start=0,endA=a.length,endB=b.length;
  while(start<endA && a[start]===b[start])start++;
  while(endA>start&&endB>start&&a[endA-1]===b[endB-1]){endA--;endB--;}
  push("same",a.slice(0,start).join(""));
  let budget=2_000_000;
  function align(fromA:number,toA:number,fromB:number,toB:number){
    const stride=toB-fromB+1,size=stride*(toA-fromA+1);
    if(size>budget||fromA===toA||fromB===toB){
      push("remove",a.slice(fromA,toA).join(""));
      push("add",b.slice(fromB,toB).join(""));
      return;
    }
    budget-=size;
    const length=new Uint16Array(size);
    const at=(i:number,j:number)=>(i-fromA)*stride+j-fromB;
    for(let i=toA-1;i>=fromA;i--)for(let j=toB-1;j>=fromB;j--){
      const p=at(i,j);
      length[p]=a[i]===b[j]?1+length[p+stride+1]:Math.max(length[p+1],length[p+stride]);
    }
    let i=fromA,j=fromB;
    while(i<toA||j<toB){
      const p=at(i,j);
      if(i<toA&&j<toB&&a[i]===b[j]){push("same",a[i++]);j++;}
      else if(j===toB||i<toA&&length[p+stride]>=length[p+1])push("remove",a[i++]);
      else push("add",b[j++]);
    }
  }
  let fromA=start,fromB=start;
  if((endA-start+1)*(endB-start+1)>budget){
    for(const {i,j,count} of matchingRuns(a,b,start,endA,endB)){
      align(fromA,i,fromB,j);
      push("same",a.slice(i,i+count).join(""));
      fromA=i+count;fromB=j+count;
    }
  }
  align(fromA,endA,fromB,endB);
  push("same",a.slice(endA).join(""));
  return parts;
}

export function revisionFiles(files:readonly TaskAttachment[],id:number,child:boolean){
  return files.filter(file=>child ? file.kind==="SubTaskSubmission"&&file.subTaskSubmissionId===id
    :file.kind==="Submission"&&file.taskSubmissionId===id);
}

// No blob comparisons. Pair exact metadata first, including duplicate names,
// then surface same-name replacements and the unpaired files on either side.
export function compareFiles(before:TaskAttachment[],after:TaskAttachment[]){
  const remaining=after.slice();
  const take=(index:number)=>index<0?undefined:remaining.splice(index,1)[0];
  const pairs=before.map(left=>({
    left,right:take(remaining.findIndex(f=>f.fileName===left.fileName &&
      f.sizeBytes===left.sizeBytes && f.contentType===left.contentType)),
  }));
  const result:Array<{left?:TaskAttachment;right?:TaskAttachment;kind:"same"|"remove"|"change"|"add"}>=[];
  for(const pair of pairs){
    if(pair.right){result.push({...pair,kind:"same"});continue;}
    const right=take(remaining.findIndex(f=>f.fileName===pair.left.fileName));
    result.push({left:pair.left,right,kind:right?"change":"remove"});
  }
  for(const right of remaining)result.push({right,kind:"add"});
  return result;
}

// Keep both selected endpoints, then fill slots with their neighbors.
export function revisionWindow(total:number,left:number,right:number,limit:number){
  const visible=new Set([left,right]);
  for(let d=1;visible.size<Math.min(total,limit);d++){
    for(const i of [right-d,left+d,right+d,left-d]){
      if(i>=0 && i<total && visible.size<limit)visible.add(i);
    }
  }
  return [...visible].sort((a,b)=>a-b);
}

export const revX=(slot:number,count:number)=>.12+.76*slot/(count-1);
export const revY=(x:number)=>.442+.105*Math.sin(x*Math.PI*2+.85);

// One inspection stop per contiguous replacement, including whitespace-only edits.
// The waveform uses code points so supplementary characters count once.
export function editStops(parts:Delta[]){
  const stops:Array<{added:number;removed:number}>=[];
  for(let i=0;i<parts.length;i++){
    const part=parts[i];
    if(part.kind==="same")continue;
    if(!i||parts[i-1].kind==="same")stops.push({added:0,removed:0});
    const stop=stops.at(-1)!;
    stop[part.kind==="add"?"added":"removed"]+=Array.from(part.text).length;
  }
  return stops;
}

// Compare the next visible delivery from the same assignment to a recorded
// request. Elapsed time includes weekends, idle time, and unrelated work.
export function requestPairs(chain:Revision[]){
  return chain.flatMap((item,index)=>{
    const next=chain[index+1];
    if(!next||item.review?.decision!=="ChangesRequested"||
      item.submittedByUserId!==next.submittedByUserId||item.assignmentId!==next.assignmentId)return [];
    const request=Date.parse(item.review.createdAt);
    const delay=Date.parse(next.createdAt)-request;
    if(!Number.isFinite(delay)||delay<0||!(request>=Date.parse(item.createdAt)))return [];
    return [{index,delay}];
  });
}

export function nextUnseen(total:number,from:number,seen:ReadonlySet<number>){
  for(let step=1;step<=total;step++){
    const index=(from+step)%total;
    if(!seen.has(index))return index;
  }
  return -1;
}
