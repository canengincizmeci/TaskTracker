import { ArrowRight, GitCompare, Pause, Play, X, Paperclip, MoveHorizontal, Check, ArrowUp, ArrowDown, Orbit, ScanSearch, Circle, CheckCircle2, SkipForward } from "lucide-react";
import { lazy, Suspense, useCallback, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type Dispatch, type PointerEvent } from "react";
import { createPortal } from "react-dom";
import { useLocale } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import { formatDate } from "../i18n/format";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import { compareFiles, compareText, editStops, nextUnseen, requestPairs, revNo, revX, revY, revisionChains, revisionFiles, revisionWindow, type Revision } from "./revisionDelta";
import type { TaskAttachment } from "../types/taskAttachment";
import { AttachmentChips } from "./TaskFileControls";
import "../styles/revision-orbit.css";

const Stream=lazy(()=>import("../features/nexus-3d/RevisionStream"));
const en={
  compare:"Compare revisions",title:"Revision Orbit",start:"Earlier",end:"Later",person:"Submitted by",
  drag:"Drag between two crystals to compare",skip:"Intermediate revisions hidden",
  keys:"Arrows move between revisions. Shift + Enter sets the earlier one.",
  same:"No text changes",summary:"Summary",changes:"Changes only",all:"Inline",split:"Side by side",view:"Text view",empty:"No summary",
  files:"Attachments",change:"Metadata changed",remove:"Earlier only",add:"Later only",
  meta:"Same metadata",hint:"Files are compared by name, size and type. Open them to check their contents.",
  stale:"The file list is incomplete. Reload the submission before comparing files.",
  previous:"Previous change",next:"Next change",changed:"Text changes",none:"No files",
  inspect:"Inspect edits",follow:"From request to next delivery",custom:"Selected revisions",elapsed:"elapsed",
  band:"Explore edits",added:"added",removed:"removed",count:"characters",one:"character",seen:"Seen",mark:"Mark seen",skipSeen:"Next unseen",
  local:"Marks stay in this comparison until you close it. They never submit a review.",
  unreviewed:"No review recorded",period:"Assignment",toggle:"Move the comparison by one revision",
};
const tr:typeof en={
  compare:"Sürümleri karşılaştır",title:"Sürüm yörüngesi",start:"Önceki",end:"Sonraki",person:"Gönderen",
  drag:"İki kristal arasında sürükleyerek karşılaştırın",skip:"Ara sürümler gizlendi",
  keys:"Oklarla sürümleri gezin. Önceki sürümü seçmek için Shift + Enter tuşlarına basın.",
  same:"Metin değişmemiş",summary:"Özet",changes:"Sadece değişiklikler",all:"Satır içi",split:"Yan yana",view:"Metin görünümü",empty:"Özet yok",
  files:"Ekler",change:"Üst veri değişti",remove:"Sadece öncekinde",add:"Sadece sonrakinde",
  meta:"Aynı üst veri",hint:"Dosyalar ad, boyut ve türe göre karşılaştırılır. İçeriğini kontrol etmek için dosyaları açın.",
  stale:"Dosya listesi eksik. Dosyaları karşılaştırmadan önce teslimi yeniden yükleyin.",
  previous:"Önceki değişiklik",next:"Sonraki değişiklik",changed:"Metin değişiklikleri",none:"Dosya yok",
  inspect:"Değişiklikleri incele",follow:"Düzeltme isteğinden sonraki teslime",custom:"Seçili sürümler",elapsed:"geçti",
  band:"Değişikliklerde gezin",added:"eklendi",removed:"silindi",count:"karakter",one:"karakter",seen:"Görüldü",mark:"Görüldü işaretle",skipSeen:"Sıradaki görülmeyen",
  local:"İşaretler karşılaştırmayı kapatana kadar burada kalır. İnceleme gönderilmez.",
  unreviewed:"Kayıtlı inceleme yok",period:"Görevlendirme",toggle:"Karşılaştırmayı bir sürüm kaydır",
};

type Props={
  submissions:Revision[];files:TaskAttachment[];currentId?:number;filesReady:boolean;child?:boolean;
  download?:(file:TaskAttachment)=>Promise<void>;activeOnly?:boolean;
};
type Marks=Map<string,Set<number>>;
function useCopy(){return useLocale().language==="tr"?tr:en;}

export default function RevisionOrbit(props:Props){
  const t=useCopy();
  const ui=useUiText();
  const [open,setOpen]=useState(false);
  const close=useCallback(()=>setOpen(false),[]);
  const chains=useMemo(()=>revisionChains(props.submissions),[props.submissions]);
  const chain=chains.find(group=>group.some(s=>s.id===props.currentId)) ?? (props.activeOnly?undefined:chains[0]);
  if(!chain)return null;
  const position=chain.findIndex(s=>s.id===props.currentId);
  const target=position>=0 ? Math.max(1,position):chain.length-1;
  const last=chain[target];
  return <>
    <button className="ev-launch" aria-haspopup="dialog" type="button" onClick={()=>setOpen(true)}>
      <GitCompare size={17}/><strong>{t.compare}</strong>
      <span>{last.submittedByUserName||ui("subActivity.assignee")}</span>
      <b>v{revNo(chain[target-1])}<ArrowRight size={13}/>v{revNo(last)}</b>
    </button>
    {open&&createPortal(<Inspector {...props} chains={chains} initial={last.id} close={close}/>,document.body)}
  </>;
}

function Inspector(props:Props & {chains:Revision[][];initial:number;close:()=>void}){
  const {chains,initial,close}=props;
  const ref=useRef<HTMLDialogElement>(null);
  const t=useCopy();
  const ui=useUiText();
  const [choice,choose]=useState(initial);
  const [marks,setMarks]=useState<Marks>(()=>new Map());
  const chain=chains.find(group=>group.some(s=>s.id===choice));
  const present=!!chain;
  useLayoutEffect(()=>{
    if(!present){close();return;}
    const dialog=ref.current!;
    dialog.showModal();
    return ()=>dialog.close();
  },[present,close]);
  if(!chain)return null;
  return <dialog className="ev" ref={ref} aria-label={t.title} onCancel={e=>{e.preventDefault();close();}}
    onKeyDown={e=>{e.stopPropagation();if(e.key==="Escape"){e.preventDefault();close();}}}>
    <div className="ev-shell">
      <header className="ev-head">
        <h2><Orbit size={22}/>{t.title}</h2>
        {chains.length>1?<label>{t.person}
          <select value={chains.indexOf(chain)} onChange={e=>choose(chains[Number(e.target.value)].at(-1)!.id)}>
            {chains.map((group,i)=>{
              const item=group.at(-1)!;
              return <option key={item.id} value={i}>{item.submittedByUserName||ui("subActivity.assignee")}
                {item.assignmentId ? " · "+t.period+" "+item.assignmentId:""}</option>;
            })}
          </select>
        </label>:<strong>{chain[0].submittedByUserName||ui("subActivity.assignee")}</strong>}
        <button type="button" className="ev-button ev-close" aria-label={ui("common.closeDialog")} onClick={close}><X size={18}/></button>
      </header>
      <Compare {...props} key={choice} chain={chain} initial={choice} marks={marks} setMarks={setMarks}/>
    </div>
  </dialog>;
}

function Compare({chain,initial,files,filesReady,child=false,download,marks,setMarks}:Props & {
  chain:Revision[];initial:number;marks:Marks;setMarks:Dispatch<Marks>;
}){
  const ui=useUiText();
  const t=useCopy();
  const {language}=useLocale();
  const [rightId,right]=useState(initial);
  const [leftId,left]=useState(()=>chain[Math.max(0,chain.findIndex(s=>s.id===initial)-1)].id);
  const [view,display]=useState("inline");
  const [motion,animate]=useState(()=>!prefersReducedMotion());
  const [webgl,setGL]=useState(()=>detectWebGLSupport()&&typeof ResizeObserver!=="undefined");
  const [limit,resize]=useState(7);
  const stage=useRef<HTMLDivElement>(null);
  const drag=useRef<{id:number;start:number;end:number;layout:string}|undefined>(undefined);
  const [brush,setBrush]=useState<number[]>();
  const body=useRef<HTMLDivElement>(null);
  const [selected,highlight]=useState(-1);
  const [inspecting,inspect]=useState(false);
  const a=chain.findIndex(s=>s.id===leftId),b=chain.findIndex(s=>s.id===rightId);
  const valid=a>=0&&b>a;
  const before=chain[valid?a:0],after=chain[valid?b:1];
  const nodes=useMemo(()=>revisionWindow(chain.length,valid?a:0,valid?b:1,limit),[chain.length,a,b,limit,valid]);
  const layout=nodes.map(i=>i+"-"+chain[i].id).join("/");
  const delta=useMemo(()=>compareText(before.content||"",after.content||""),[before,after]);
  const edits=useMemo(()=>editStops(delta),[delta]);
  const requests=useMemo(()=>requestPairs(chain),[chain]);
  const changes=edits.length;
  const index=inspecting&&changes&&selected<0?0:selected;
  const pair=before.id+"/"+after.id;
  const seen=marks.get(pair)??new Set<number>();
  const next=nextUnseen(changes,index,seen);
  const toggleSeen=()=>{
    if(index<0)return;
    const updated=new Set(seen);
    if(updated.has(index))updated.delete(index);else updated.add(index);
    setMarks(new Map(marks).set(pair,updated));
  };
  const evidence=[before,after].map(s=>revisionFiles(files,s.id,child));
  const complete=filesReady&&[before,after].every((s,i)=>(s.deliveryFileCount??0)<=evidence[i].length);
  const attachments=complete?compareFiles(evidence[0],evidence[1]):[];
  const when=(value:string)=>formatDate(value,{dateStyle:"medium",timeStyle:"short"},language);
  useLayoutEffect(()=>{
    // Move the inner pane first, then reveal as little of the dialog as needed
    // to keep the current edit visible without losing the inspection controls.
    const box=body.current?.querySelector<HTMLElement>(".ev-split, :scope > p");
    if(!box)return;
    const target=box.querySelector<HTMLElement>(`[data-edit="${index}"]`);
    if(!target){box.scrollTop=0;return;}
    const bounds=target.getBoundingClientRect();
    const viewBox=box.getBoundingClientRect();
    if(bounds.top<viewBox.top+3||bounds.bottom>viewBox.bottom-3){
      box.scrollTop+=bounds.top-viewBox.top-Math.max(6,(viewBox.height-bounds.height)/2);
    }
    if(selected>=0){
      const visible=target.getBoundingClientRect();
      if(visible.height<viewBox.height && (visible.top<5||visible.bottom>window.innerHeight-5))
        target.scrollIntoView({block:"nearest",behavior:"instant"});
    }
  },[index,selected,pair,view,valid]);
  useLayoutEffect(()=>{
    if(!stage.current||typeof ResizeObserver==="undefined")return;
    const observer=new ResizeObserver(([entry])=>resize(Math.max(3,Math.min(9,Math.floor(entry.contentRect.width/126)))));
    observer.observe(stage.current);
    return ()=>observer.disconnect();
  },[]);
  function update(i:number,j:number,focus?:number){
    if(i<0||j>=chain.length||j<=i)return;
    left(chain[i].id);right(chain[j].id);highlight(-1);
    if(focus!=null)requestAnimationFrame(()=>stage.current?.querySelector<HTMLButtonElement>(`[data-index="${focus}"]`)?.focus({preventScroll:true}));
  }
  if(!valid)return <p role="status">{ui("submission.reviewLatest")}</p>;
  function moveTo(index:number,base:boolean){
    if(index<a || base&&index<b)update(index,b,index);
    else if(index===a)update(a,a+1,a);
    else if(index===b)update(b-1,b,b);
    else update(a,index,index);
  }
  function jump(step:number){
    highlight(index<0?(step>0?0:changes-1):(index+step+changes)%changes);
  }
  function nearest(e:PointerEvent){
    const rect=stage.current!.getBoundingClientRect();
    const slot=Math.round(((e.clientX-rect.x)/rect.width-.12)/.76*(nodes.length-1));
    return nodes[Math.min(nodes.length-1,Math.max(0,slot))];
  }
  const stopDrag=()=>{drag.current=undefined;setBrush(undefined);};
  const from=brush?.[0]??a,to=brush?.[1]??b;
  const series=nodes.map((index,i)=>({
    x:revX(i,nodes.length),role:index===from?-1:index===to?1:0,
    weight:Math.min(1,Math.log2(1+(chain[index].content?.length??0))/10),
    seed:chain[index].id%911,
  }));
  const fallback=<svg className="ev-still" aria-hidden="true" viewBox="0 0 1000 240" preserveAspectRatio="none">
    {Array.from({length:17},(_,i)=><path key={i} d={Array.from({length:120},(_,j)=>{
      const x=j/119;return (j?"L":"M")+x*1000+" "+(240*revY(x)+Math.sin(x*13+i*.26)*(10+i*1.4));
    }).join(" ")} fill="none" stroke={i<8?"#efa8ff":"#7bfff1"} strokeOpacity=".44"/>)}
  </svg>;
  const request=requests.find(({index})=>index===a&&index+1===b);
  const elapsed=(delay:number)=>{
    const unit=delay>=86400000?"day":delay>=3600000?"hour":delay>=60000?"minute":"second";
    const duration=delay/({day:86400000,hour:3600000,minute:60000,second:1000})[unit];
    return new Intl.NumberFormat(language,{style:"unit",unit,unitDisplay:"short",maximumFractionDigits:1}).format(duration);
  };
  return <>
    <div className="ev-controls">
      {([a,b] as const).map((index,i)=><label key={i} className={i?"ev-to":"ev-from"}>
        <b>{i?"B":"A"}</b><span>{i?t.end:t.start}</span>
        <select value={index} onChange={e=>i?update(a,Number(e.target.value)):update(Number(e.target.value),b)}>
          {chain.map((s,j)=><option key={s.id} value={j} disabled={i?j<=a:j>=b}>
            {ui("common.revision")} {revNo(s)}
          </option>)}
        </select>
      </label>)}
      {(changes>0||requests.length>0||inspecting)&&<button type="button" className="ev-button ev-inspect-open"
        aria-pressed={inspecting} onClick={()=>inspect(!inspecting)}><ScanSearch size={15}/>{t.inspect}</button>}
      <div className="ev-progress" title={t.toggle}>
        <button type="button" className="ev-button" aria-label={ui("dashboard.previous")} disabled={!a} onClick={()=>update(a-1,b-1)}>←</button>
        <button type="button" className="ev-button" aria-label={ui("dashboard.next")} disabled={b===chain.length-1} onClick={()=>update(a+1,b+1)}>→</button>
      </div>
      {webgl&&<button type="button" className="ev-button" aria-label={ui(motion?"atlas.pause":"atlas.play")} onClick={()=>animate(!motion)}>
        {motion?<Pause size={16}/>:<Play size={16}/>}</button>}
    </div>
    <div className="ev-stream" ref={stage} aria-label={t.keys} role="group"
      onPointerDown={e=>{
        if(!e.isPrimary||e.button!==0)return;
        const start=nearest(e);
        drag.current={start,end:start,id:e.pointerId,layout};
        e.currentTarget.setPointerCapture(e.pointerId);
      }}
      onPointerMove={e=>{
        const grip=drag.current;
        if(!grip||grip.id!==e.pointerId)return;
        if(grip.layout!==layout){stopDrag();return;}
        const end=nearest(e);
        if(end===grip.end)return;
        grip.end=end;
        setBrush(end===grip.start?undefined:[Math.min(grip.start,end),Math.max(grip.start,end)]);
      }}
      onPointerUp={e=>{
        const grip=drag.current;
        if(!grip||grip.id!==e.pointerId)return;
        if(grip.layout!==layout){stopDrag();return;}
        const end=nearest(e);
        if(end===grip.start)moveTo(end,e.shiftKey);
        else update(Math.min(end,grip.start),Math.max(end,grip.start),end);
        stopDrag();
      }} onLostPointerCapture={stopDrag} onPointerCancel={stopDrag}>
      {webgl?<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
        <Stream series={series} motion={motion} onFail={setGL}
          progress={inspecting&&changes&&!brush?seen.size/changes:-1}/>
      </Suspense></NexusErrorBoundary>:fallback}
      {nodes.map((j,i)=>{
        const x=series[i].x;
        const role=j===from?"A":j===to?"B":"";
        const item=chain[j];
        const state=item.review?.decision==="Approved"?ui("subtasks.approvedState"):item.review?ui("subActivity.changes"):ui("subActivity.submitted");
        return <button type="button" key={item.id} className="ev-node" data-role={role} data-index={j}
          aria-label={[ui("common.revision")+" "+revNo(item),state,role].filter(Boolean).join(" · ")}
          aria-pressed={!!role} title={state+" · "+when(item.createdAt)+" · "+t.keys}
          onClick={e=>{if(!e.detail)moveTo(j,e.shiftKey);}}
          onKeyDown={e=>{
            if(e.ctrlKey||e.metaKey||e.altKey)return;
            if(e.key==="Enter"&&e.shiftKey){e.preventDefault();moveTo(j,true);return;}
            const target=e.key==="ArrowLeft"?j-1:e.key==="ArrowRight"?j+1:e.key==="Home"?0:e.key==="End"?chain.length-1:null;
            if(target==null)return;
            e.preventDefault();
            if(target<0||target>=chain.length)return;
            if(e.shiftKey||j===a&&target<b)update(target,b,target);
            else if(target>a)update(a,target,target);
            else update(target,target+1,target);
          }}
          style={{left:x*100+"%",top:revY(x)*100+"%",width:(76/(nodes.length-1))+"%","--ink":role==="A"?"#ddabff":role==="B"?"#60f4d7":"#8abaff"} as CSSProperties}>
          <b>{role}</b>
          <span><strong>v{revNo(item)}</strong>
            {item.review?.decision==="Approved"&&<Check size={14}/>}
            <small>{formatDate(item.createdAt,{month:"short",day:"numeric"},language)}</small></span>
        </button>;
      })}
      {nodes.slice(1).map((i,k)=>i>nodes[k]+1&&<i className="ev-skip" key={i} title={t.skip} style={{left:(series[k].x+series[k+1].x)*50+"%"}}>…</i>)}
      <div className="ev-gesture"><MoveHorizontal size={15}/>{t.drag}</div>
    </div>
    {inspecting&&<section className="ev-inspect">
      {requests.length>0&&<div className="ev-request">
        <label>{t.follow}
          <select value={request?.index??""} onChange={e=>{const i=Number(e.target.value);update(i,i+1);}}>
            {!request&&<option disabled value="">{t.custom}</option>}
            {requests.map(({index:i,delay})=><option key={chain[i].id} value={i}>
              v{revNo(chain[i])} → v{revNo(chain[i+1])} · {elapsed(delay)} {t.elapsed}
            </option>)}
          </select>
        </label>
        {request&&before.review?.feedback&&<p><strong>{before.review.reviewerUserName||ui("subActivity.reviewer")}</strong> {before.review.feedback}</p>}
      </div>}
      {index>=0&&<>
        <div className="ev-pass">
          <EditBand edits={edits} index={index} move={highlight} seen={seen} toggle={toggleSeen}/>
          <div className="ev-marks">
            <span aria-live="polite">{seen.size}/{changes} · {t.seen}</span>
            <button type="button" className="ev-button" aria-pressed={seen.has(index)} onClick={toggleSeen}>
              {seen.has(index)?<CheckCircle2 size={15}/>:<Circle size={15}/>}{seen.has(index)?t.seen:t.mark}
            </button>
            <button type="button" className="ev-button" disabled={next<0||next===index} onClick={()=>highlight(next)}>
              <SkipForward size={15}/>{t.skipSeen}
            </button>
          </div>
        </div>
        <small>{t.local}</small>
      </>}
      {!requests.length&&!changes&&<span>{t.same}</span>}
    </section>}
    <section className="ev-summary" ref={body}>
      <header>
        <h3>{t.summary}</h3>
        {changes>0&&<>
          <span aria-live="polite">{index>=0?(index+1)+" / ":""}{changes} · {t.changed}</span>
          <button type="button" className="ev-button" onClick={()=>jump(-1)} aria-label={t.previous}><ArrowUp size={15}/></button>
          <button type="button" className="ev-button" onClick={()=>jump(1)} aria-label={t.next}><ArrowDown size={15}/></button>
          <select aria-label={t.view} value={view} onChange={e=>display(e.target.value)}>
            <option value="inline">{t.all}</option>
            <option value="short">{t.changes}</option>
            <option value="split">{t.split}</option>
          </select>
        </>}
        {!changes&&<span>{t.same}</span>}
      </header>
      {view==="split"&&changes?<div className="ev-split">
        {[before,after].map((item,i)=><div key={item.id} className={i?"ev-to":"ev-from"}>
          <b>{i?"B":"A"} · v{revNo(item)}</b>
          <DeltaText parts={delta} selected={index} hide={i?"remove":"add"}/>
        </div>)}
      </div>:<DeltaText parts={delta} selected={index} short={view==="short"} />}
    </section>
    <div className="ev-pair">
      {[before,after].map((item,i)=><section key={item.id} className={i?"ev-to":"ev-from"}>
        <header><b>{i?"B":"A"} · v{revNo(item)}</b><time>{when(item.createdAt)}</time></header>
        {item.review?<><strong>{item.review.decision==="Approved"?ui("subtasks.approvedState"):ui("subActivity.changes")}</strong>
          <small>{item.review.reviewerUserName||ui("subActivity.reviewer")} · {when(item.review.createdAt)}</small>
          {item.review.feedback&&<p>{item.review.feedback}</p>}</>:<span>{t.unreviewed}</span>}
      </section>)}
    </div>
    <section className="ev-files">
      <header><h3><Paperclip size={16}/>{t.files}</h3>{complete&&<span>{attachments.length?t.hint:t.none}</span>}</header>
      {!complete?<p role="status">{t.stale}</p>:attachments.map(({left:l,right:r,kind},idx)=><div className="ev-file" key={idx}>
        <span data-kind={kind}>{kind==="same"?t.meta:t[kind]}</span>
        {[l,r].map((file,i)=><div key={i}>{file&&<><b>{i?"B":"A"}</b>
          <div><AttachmentChips files={[file]} download={download}/>
            {kind==="change"&&<small>{file.sizeBytes.toLocaleString(language)} B · {file.contentType}</small>}
          </div></>}</div>)}
      </div>)}
    </section>
  </>;
}

function EditBand({edits,index,move,seen,toggle}:{
  edits:ReturnType<typeof editStops>; index:number; move:(value:number)=>void;
  seen:ReadonlySet<number>;toggle:()=>void;
}){
  const t=useCopy();
  const count=edits.length;
  const edit=edits[index];
  const amount=(n:number)=>n+" "+(n===1?t.one:t.count);
  const label=[(index+1)+"/"+count,amount(edit.added)+" "+t.added,amount(edit.removed)+" "+t.removed,
    seen.has(index)&&t.seen].filter(Boolean).join(" · ");
  const width=Math.min(19,495/count);
  const x=(i:number)=>count>1?12+i*976/(count-1):500;
  const height=(n:number)=>n?3+Math.log2(n+1)*1.72:0;
  const path=(kind:"added"|"removed")=>edits.map((edit,i)=>{
    const dy=height(edit[kind])*(kind==="added"?-1:1);
    return dy?"M"+x(i)+" 26v"+dy:"";
  }).join("");
  return <div className="ev-band">
    <div className="ev-scale" title={label}>
      <svg viewBox="0 0 1000 52" preserveAspectRatio="none" aria-hidden="true">
        <path d="M0 26H1000" stroke="#6d87b0" strokeWidth="1" strokeDasharray="2 5"/>
        <path d={path("added")} stroke="var(--b)" strokeWidth={width}/>
        <path d={path("removed")} stroke="#ff9cae" strokeWidth={width}/>
        <path d={Array.from(seen,i=>"M"+x(i)+" 2v48").join("")} stroke="#c9ff78" strokeWidth={width+3} opacity=".23"/>
        <path d={"M"+x(index)+" 0V52"} stroke="#ffda86" strokeWidth={width+4} opacity=".24"/>
        <path d={"M"+x(index)+" 0V52"} stroke="#ffebae" strokeWidth="2"/>
      </svg>
      <input type="range" min="0" max={count-1} step="1" value={index} aria-label={t.band} aria-valuetext={label} aria-keyshortcuts="Space"
        onChange={e=>move(Number(e.target.value))}
        onKeyDown={e=>{if(e.key===" "){e.preventDefault();if(!e.repeat)toggle();}}}/>
    </div>
    <div className="ev-scale-key"><b>{index+1}/{count}</b>
      {edit.added>0&&<span>+{amount(edit.added)} {t.added}</span>}
      {edit.removed>0&&<span className="ev-removed">−{amount(edit.removed)} {t.removed}</span>}
    </div>
  </div>;
}

function DeltaText({parts,selected,short,hide}:{
  parts:ReturnType<typeof compareText>;selected:number;short?:boolean;hide?:"remove"|"add";
}){
  const t=useCopy();
  let anchor=-1;
  return <p>{parts.every(part=>part.kind===hide)?t.empty:parts.map(({kind,text},i)=>{
    if(kind==="same"){
      if(!short||parts.length===1||text.length<=100)return text;
      return (i?Array.from(text).slice(0,42).join(""):"")+" … "+(i===parts.length-1?"":Array.from(text).slice(-42).join(""));
    }
    if(!i||parts[i-1].kind==="same")anchor++;
    if(kind===hide)return null;
    const Tag=kind==="add"?"ins":"del";
    return <Tag key={i} data-edit={anchor} data-active={selected===anchor} aria-label={(kind==="add"?t.end:t.start)+" · "+text}>{text}</Tag>;
  })}</p>;
}
