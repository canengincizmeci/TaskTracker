import {lazy,Suspense,useLayoutEffect,useMemo,useRef,useState,type KeyboardEvent} from "react";
import {createPortal} from "react-dom";
import {ArrowLeft,ArrowUpRight,ChevronLeft,ChevronRight,Copy,FileStack,Filter,FolderSearch,Gem,Layers3,Orbit,Pause,Pin,PinOff,Play,Search,X} from "lucide-react";
import {useLocale} from "../i18n/localeContext";
import {formatDate,formatNumber} from "../i18n/format";
import {useUiText} from "../i18n/uiText";
import {useTaskConversation} from "../hooks/useTaskConversation";
import type {TaskAttachment} from "../types/taskAttachment";
import {detectWebGLSupport,NexusErrorBoundary,prefersReducedMotion} from "../features/nexus-3d/webglSupport";
import {catalog,companions,fileLinks,fileSky,ink,lanes,radii,searchAtlas,type AtlasFile,type DeliveryIndex,type FileOrder,type Origin} from "./fileAtlasModel";
import {useFileAtlasText} from "./fileAtlasText";
import {AttachmentChips} from "./TaskFileControls";
import "../styles/file-atlas.css";

const Sky=lazy(()=>import("../features/nexus-3d/FileSky"));
export type SourceLinks={openMessage?:(id:number)=>void;openRevision?:(id:number)=>void};
type Props=SourceLinks&{files:TaskAttachment[];revisions:DeliveryIndex[]};
type RecordProps=SourceLinks&{entry:AtlasFile;back:()=>void;pinned?:boolean};

export default function FileAtlas({files,revisions,...links}:Props){
  const t=useFileAtlasText();
  const [open,setOpen]=useState(false);
  const {taskId,messages}=useTaskConversation();
  const {entries,groups}=useMemo(()=>catalog(files,taskId,revisions,messages),[files,taskId,revisions,messages]);
  if(!entries.length)return null;
  return <>
    <button className="fa-open" type="button" aria-haspopup="dialog" onClick={()=>setOpen(true)}>
      <span className="fa-icon"><Orbit size={23}/></span><span><strong>{t.title}</strong><small>{t.open}</small></span>
      <b>{t.files} · {entries.length}</b>
      {groups>0&&<b>{t.repeated} · {groups}</b>}<ArrowUpRight size={16}/>
    </button>
    {open&&createPortal(<Explorer entries={entries} groups={groups} {...links} close={()=>setOpen(false)}/>,document.body)}
  </>;
}

function FileDetails({entry,openMessage,openRevision,back,pinned}:RecordProps){
  const t=useFileAtlasText(),{language}=useLocale();
  const {file,origin,revision,message}=entry;
  return <section className="fa-record" data-pinned={!!pinned}>
    <header><strong>{pinned?t.pinned:t.selected}</strong><span style={{color:ink[origin]}}>{t[origin]}{revision?" · v"+revision.revisionNumber:""}</span></header>
    <h3><bdi>{file.fileName}</bdi></h3>
    <div className="fa-by">{file.uploaderUserName} · <time dateTime={file.createdAt}>{formatDate(file.createdAt,{dateStyle:"medium",timeStyle:"short"},language)}</time></div>
    <div className="fa-by">{formatNumber(file.sizeBytes,undefined,language)} B · {file.contentType}</div>
    {message?.content&&<blockquote>{message.content}</blockquote>}
    {!message&&!revision&&origin!=="Task"&&<small>{t.unknown}</small>}
    <div className="fa-actions">
      <AttachmentChips files={[file]}/>
      {message&&openMessage&&<button type="button" onClick={()=>{back();openMessage(message.id);}}>{t.message}<ArrowUpRight size={13}/></button>}
      {revision&&openRevision&&<button type="button" onClick={()=>{back();openRevision(revision.id);}}>{t.revision} {revision.revisionNumber}<ArrowUpRight size={13}/></button>}
    </div>
  </section>;
}

function Compare({a,b}:{a:AtlasFile;b:AtlasFile}){
  const t=useFileAtlasText(),{language}=useLocale();
  const bytes=b.file.sizeBytes-a.file.sizeBytes;
  const time=Date.parse(b.file.createdAt)-Date.parse(a.file.createdAt);
  const mins=Math.floor(Math.abs(time)/60000);
  const d=Math.floor(mins/1440),h=Math.floor(mins%1440/60),m=mins%60;
  const interval=[d,h,m].map((n,i)=>n?n+(language==="tr"?["g","sa","dk"]:["d","h","m"])[i]:"").filter(Boolean).join(" ");
  return <div className="fa-delta">
    <div>{a.handle===b.handle?t.identical:t.different} · {a.file.contentType===b.file.contentType?t.sameType:t.differentType}</div>
    <strong>{bytes?t.change+" "+(bytes>0?"+":"")+formatNumber(bytes,undefined,language)+" B":t.sameBytes}</strong>
    <span>{time?(interval||(language==="tr"?"<1 dk":"<1m"))+" "+(time>0?t.later:t.earlier):t.sameDate}</span>
  </div>;
}

function Explorer({entries,groups,close,...links}:SourceLinks&{entries:AtlasFile[];groups:number;close:()=>void}){
  const {language}=useLocale(),t=useFileAtlasText(),ui=useUiText();
  const dialog=useRef<HTMLDialogElement>(null);
  const list=useRef<HTMLDivElement>(null);
  const [query,setQuery]=useState("");
  const [order,sort]=useState<FileOrder>("recent");
  const [origin,filter]=useState<Origin|null>(null);
  const [repeated,repeat]=useState(false);
  const [trace,setTrace]=useState<{handle:string;fromId:number}>();
  const [id,choose]=useState<number>();
  const [hover,highlight]=useState<number|null>(null);
  const [pin,hold]=useState<number|null>(null);
  const [available,canDraw]=useState(()=>detectWebGLSupport()&&typeof ResizeObserver!=="undefined"&&typeof IntersectionObserver!=="undefined");
  const [paused,pause]=useState(prefersReducedMotion);
  const trail=trace?.handle??null;
  const files=useMemo(()=>searchAtlas(entries,query,language,origin,order,repeated,trail),[entries,query,language,origin,order,repeated,trail]);
  const index=Math.max(0,files.findIndex(f=>f.file.id===id));
  const selected=files[index];
  const active=selected?.file.id;
  const pinned=entries.find(f=>f.file.id===pin);
  const stale=(id!=null&&!entries.some(f=>f.file.id===id))||(pin!=null&&!pinned);
  const {nodes,page,pages,previous,next}=useMemo(()=>fileSky(files,index),[files,index]);
  const hovered=files.find(f=>f.file.id===hover);
  const comparisons=useMemo(()=>selected?.occurrences>1?searchAtlas(entries,"",language,null,"oldest",false,selected.handle):[],[entries,language,selected]);
  const largest=comparisons.reduce((max,e)=>Math.max(max,e.file.sizeBytes),1);
  const siblings=useMemo(()=>companions(entries,selected),[entries,selected]);
  useLayoutEffect(()=>{
    const el=dialog.current!;
    el.showModal();
    return ()=>el.close();
  },[]);
  useLayoutEffect(()=>{
    const pane=list.current,entry=pane?.querySelector<HTMLElement>("[aria-pressed=true]");
    if(!pane||!entry)return;
    const rect=entry.getBoundingClientRect(),bounds=pane.getBoundingClientRect();
    if(rect.top<bounds.top)pane.scrollTop+=rect.top-bounds.top;
    else if(rect.bottom>bounds.bottom)pane.scrollTop+=rect.bottom-bounds.bottom;
  },[active,files]);

  function go(i:number,shift=false,focus?:"dot"|"row"){
    const file=files[i];if(!file)return;
    if(shift&&!pinned&&selected)hold(active);
    choose(file.file.id);highlight(null);
    if(focus)requestAnimationFrame(()=>dialog.current?.querySelector<HTMLElement>(`[data-${focus}="${file.file.id}"]`)?.focus({preventScroll:true}));
  }
  function key(event:KeyboardEvent,focus:"dot"|"row"){
    if(event.altKey||event.ctrlKey||event.metaKey)return;
    const moves:Record<string,number|undefined>={ArrowLeft:index-1,ArrowUp:index-1,ArrowRight:index+1,ArrowDown:index+1,
      Home:0,End:files.length-1,PageUp:previous,PageDown:next};
    if(Object.hasOwn(moves,event.key)){
      event.preventDefault();
      const pos=moves[event.key];
      if(pos!==undefined)go(pos,event.shiftKey,focus);
    }
  }
  function reset(){
    setQuery("");filter(null);repeat(false);setTrace(undefined);choose(undefined);highlight(null);
    if(!pinned)hold(null);
  }
  function track(target:number){
    if(!selected)return;
    if(!trace)setTrace({handle:selected.handle,fromId:active});
    choose(target);highlight(null);
  }
  function back(){
    if(trace){choose(trace.fromId);setTrace(undefined);}
    else close();
  }
  const fallback=<div className="fa-fallback" aria-hidden="true">
    {lanes.map((kind,i)=><i key={kind} style={{borderColor:ink[kind],width:radii[i]*200+"%"}}/>)}
    <svg viewBox="0 0 1 1" className="fa-paths">
      {fileLinks(nodes,active,pin).map(({a,b,x,y})=><path key={a.id+"/"+b.id}
        d={`M${a.x} ${a.y} Q${x} ${y} ${b.x} ${b.y}`} stroke="#ffcf78" strokeWidth=".003" fill="none"/>)}
    </svg>
    <Gem size={36}/>
  </div>;
  return <dialog ref={dialog} className="fa" aria-label={t.title} onKeyDown={event=>{
    event.stopPropagation();if(event.key==="Escape"){event.preventDefault();if(!event.repeat)back();}
  }} onCancel={event=>{event.preventDefault();back();}}>
    <div className="fa-shell">
      <header className="fa-title"><h2><Orbit size={22}/>{t.title}</h2>
        <small>{t.files} · {entries.length}</small>
        <button type="button" title={t.close} aria-label={t.close} onClick={close}><X size={17}/></button>
      </header>
      <div className="fa-filters">
        {trace?<><button type="button" onClick={back}><ArrowLeft size={15}/>{t.back}</button>
          <strong><bdi>{trace.handle}</bdi></strong><small>{t.scope}</small></>:<>
          <label className="fa-search"><Search size={16}/><input type="search" aria-label={t.search} placeholder={t.search}
            value={query} onChange={e=>{setQuery(e.target.value);choose(undefined);}}/></label>
          <select aria-label={t.all} value={origin??""} onChange={e=>{filter(e.target.value as Origin||null);choose(undefined);}}>
            <option value="">{t.all}</option>{lanes.map(k=><option key={k} value={k}>{t[k]}</option>)}
          </select>
          <button className="fa-repeated" type="button" aria-pressed={repeated} disabled={!groups&&!repeated}
            onClick={()=>{repeat(!repeated);choose(undefined);}}><Copy size={14}/>{t.repeated} · {groups}</button>
          <select value={order} aria-label={t.order} onChange={e=>{sort(e.target.value as FileOrder);choose(undefined);}}>
            {(["recent","oldest","size","name"] as const).map(s=><option value={s} key={s}>{t[s]}</option>)}
          </select>
          {(query||origin||repeated)&&<button type="button" onClick={reset}><Filter size={14}/>{t.reset}</button>}
        </>}
      </div>
      {stale||!selected?<div className="fa-empty"><FolderSearch size={30}/><p role="status">{stale?t.stale:t.empty}</p><button type="button" onClick={reset}>{t.reset}</button></div>:
      <div className="fa-grid">
        <section className="fa-galaxy">
          <div className="fa-legend">{lanes.map(k=><span key={k} style={{color:ink[k]}}><i/>{t[k]} · {files.filter(f=>f.origin===k).length}</span>)}</div>
          <div className="fa-field">
            {available?<NexusErrorBoundary fallback={fallback}><Suspense fallback={fallback}>
              <Sky nodes={nodes} selected={active} pin={pinned?.file.id??null} hover={hover} paused={paused} onFail={()=>canDraw(false)}/>
            </Suspense></NexusErrorBoundary>:fallback}
            <div className="fa-plane">
              {nodes.map(n=>{
                const item=files[n.position];
                return <button key={n.id} type="button" data-dot={n.id} className="fa-node" aria-label={(n.position+1)+" · "+item.file.fileName+" · "+t[item.origin]}
                  style={{left:n.x*100+"%",top:n.y*100+"%",color:ink[n.origin]}}
                  aria-pressed={n.id===active} tabIndex={n.id===active?0:-1} data-pin={pinned?.file.id===n.id}
                  data-connected={n.match&&selected.occurrences>1} data-hover={n.id===hover}
                  onPointerEnter={()=>highlight(n.id)} onPointerLeave={()=>highlight(null)}
                  onKeyDown={e=>key(e,"dot")} onClick={e=>go(n.position,e.shiftKey)}>{n.position+1}</button>;
              })}
            </div>
            {available&&<button type="button" className="fa-motion" title={ui(paused?"atlas.play":"atlas.pause")} aria-label={ui(paused?"atlas.play":"atlas.pause")}
              onClick={()=>pause(!paused)}>{paused?<Play size={14}/>:<Pause size={14}/>}</button>}
            {pages>1&&<div className="fa-pages"><button type="button" disabled={previous===undefined} aria-label={t.earlierPage} onClick={()=>go(previous!)}><ChevronLeft size={13}/></button>
              {t.map} {page+1}/{pages}<button type="button" disabled={next===undefined} aria-label={t.laterPage} onClick={()=>go(next!)}><ChevronRight size={13}/></button></div>}
          </div>
          <div className="fa-under">
            <button type="button" aria-label={t.previous} disabled={!index} onClick={e=>go(index-1,e.shiftKey)}><ChevronLeft size={15}/></button>
            <strong><bdi>{(hovered??selected).file.fileName}</bdi></strong>
            <small>{index+1} / {files.length}</small>
            <button type="button" aria-label={t.next} disabled={index===files.length-1} onClick={e=>go(index+1,e.shiftKey)}><ChevronRight size={15}/></button>
          </div>
        </section>
        <aside className="fa-inspector">
          <FileDetails entry={selected} {...links} back={close}/>
          <div className="fa-tools">
            <button type="button" aria-pressed={!!pinned} className="fa-hold" onClick={()=>hold(pinned?null:active)}>
              {pinned?<><PinOff size={14}/>{t.unpin}</>:<><Pin size={14}/>{t.pin}</>}</button>
            {comparisons.length>1&&!trace&&<button type="button" className="fa-trace" title={t.matchHint} onClick={()=>track(active)}>
              <Layers3 size={15}/>{t.trail} · {comparisons.length}</button>}
          </div>
          {pinned?.file.id===active?<small>{t.suggest}</small>:pinned?<><Compare a={pinned} b={selected}/>
            <FileDetails entry={pinned} pinned {...links} back={close}/></>:null}
          {comparisons.length>1&&<div className="fa-trail">
            <strong>{t.compare} · {comparisons.length}</strong>
            <div>{comparisons.map((entry,i)=><button type="button" key={entry.file.id} aria-pressed={active===entry.file.id}
              onClick={()=>{if(active!==entry.file.id&&!pinned)hold(active);track(entry.file.id);}}>
              <span style={{color:ink[entry.origin]}}>{t[entry.origin]}{entry.revision?" v"+entry.revision.revisionNumber:""}</span>
              <small>{formatDate(entry.file.createdAt,{month:"short",day:"numeric"},language)}</small>
              <i style={{width:Math.max(2,100*entry.file.sizeBytes/largest)+"%",background:ink[entry.origin]}}/>
              <b>{i+1}</b>
            </button>)}</div>
          </div>}
          {siblings.length>0&&<div className="fa-siblings">
            <strong>{selected.message?t.sameMessage:t.sameDelivery}</strong>
            {siblings.map(e=><button type="button" key={e.file.id} onClick={()=>{
              if(!files.includes(e)||trace)reset();
              choose(e.file.id);
            }}><FileStack size={14}/><bdi>{e.file.fileName}</bdi><ArrowUpRight size={13}/></button>)}
          </div>}
        </aside>
        <section className="fa-browser">
          <h3><FileStack size={16}/>{t.index}<small>{files.length}</small></h3>
          <div className="fa-list" ref={list}>
            {files.map((entry,i)=><button key={entry.file.id} type="button" data-row={entry.file.id} aria-pressed={active===entry.file.id}
              data-pin={pinned?.file.id===entry.file.id} tabIndex={active===entry.file.id?0:-1} onClick={e=>go(i,e.shiftKey)}
              onKeyDown={e=>key(e,"row")} onPointerEnter={()=>highlight(entry.file.id)} onPointerLeave={()=>highlight(null)}>
              <b style={{color:ink[entry.origin]}}>{i+1}</b>
              <span><bdi>{entry.file.fileName}</bdi><small>{entry.file.uploaderUserName} · {t[entry.origin]}{entry.revision?" v"+entry.revision.revisionNumber:""}</small></span>
              {pinned?.file.id===entry.file.id?<Pin size={13}/>:entry.occurrences>1&&<small><Copy size={12}/>{entry.occurrences}</small>}
            </button>)}
          </div>
        </section>
      </div>}
      <footer><span>{t.guide}</span><span>{t.note}</span></footer>
    </div>
  </dialog>;
}
