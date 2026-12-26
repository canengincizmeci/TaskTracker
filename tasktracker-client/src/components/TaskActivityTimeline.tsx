import { useEffect, useMemo, useRef, useState } from "react";
import { ArrowUpRight, AudioLines, ChevronLeft, ChevronRight, ChevronsRight, Clock3, Crosshair, Gauge, MessageSquare, Pause, Pin, PinOff, Play, RadioTower, RotateCcw, StepForward, Timer } from "lucide-react";
import type { TaskSubmission } from "../types/taskSubmission";
import { useTaskConversation } from "../hooks/useTaskConversation";
import { useTaskAttachments } from "../hooks/useTaskAttachments";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import { flightTime, flightTrack, flightFilter, betweenEvents, reviewSpans, type FlightFilter, type ReviewSpan } from "../features/nexus-3d/engine/flight";
import { useTaskFocus } from "./focusSession";
import ReviewWindow from "./ReviewWindow";
import FlightPlot from "./FlightPlot";
import RevisionOrbit from "./RevisionOrbit";
import { useFlightText } from "./flightText";
import "../styles/flight-recorder.css";
import { messages } from "../i18n/catalog";
import type { Language } from "../i18n/language";
import { translate, useLocale } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { useUiText } from "../i18n/uiText";
import type { TaskActivity } from "../types/taskCollaboration";

function activityText(activity: TaskActivity, language: Language): string {
  const actor = activity.actorUserName;
  const target = activity.targetUserName ?? translate(language, "activity", "Target");
  const revision = activity.revisionNumber;
  const type = activity.activityType;
  if (revision && (type === "SubmissionCreated" || type === "ChangesRequested" || type === "SubmissionApproved"))
    return translate(language, "activity", `${type}Revision`, { actor, revision });

  const key = type !== "Target" && Object.hasOwn(messages.activity, type) ? type as keyof typeof messages.activity : "Unknown";
  return translate(language, "activity", key, { actor, target });
}

export default function TaskActivityTimeline({ active, activities, loading, error, submissions, openMessage }: {
  active: boolean; activities: TaskActivity[]; loading: boolean; error: string;
  submissions: TaskSubmission[]; openMessage: (id: number) => void;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const t=useFlightText(),status=useTaskStatusLabel();
  const {currentUserId,messages}=useTaskConversation();
  const attachments=useTaskAttachments();
  const covered=useTaskFocus()?.covered;
  const [filter,setFilter]=useState<FlightFilter>("all");
  const [person,setPerson]=useState<number|null>(null);
  const [id,choose]=useState<number|null>(null);
  const [pin,setPin]=useState<number|null>(null);
  const [play,setPlay]=useState(false);
  const [clock,setClock]=useState(false);
  const [lab,toggleLab]=useState(false);
  const [expanded,show]=useState(true);
  const [away,setAway]=useState(false);
  const recorder=useRef<HTMLDivElement>(null);
  const actors=new Map<number,string>();
  for(const a of activities){
    actors.set(a.actorUserId,a.actorUserName);
    if(a.targetUserId && a.targetUserName)actors.set(a.targetUserId,a.targetUserName);
  }
  const who=person!==null && actors.has(person)?person:null;
  const events=useMemo(()=>flightFilter(activities,filter,who),[activities,filter,who]);
  const track=useMemo(()=>flightTrack(events),[events]);
  const spans=useMemo(()=>reviewSpans(activities),[activities]);
  const found=events.findIndex(a=>a.id===id);
  const index=found<0?events.length-1:found;
  const event=events[index];
  const next=events[index+1];
  const paired=event && spans.find(pair=>pair.start.id===event.id || pair.end.id===event.id);
  const anchor=events.findIndex(a=>a.id===pin);
  const interval=event && betweenEvents(events,pin,event.id);
  const first=interval?.events[0],last=interval?.events.at(-1);
  const context=first && last?messages.filter(m=>Date.parse(m.createdAt)>=Date.parse(first.createdAt)
    && Date.parse(m.createdAt)<=Date.parse(last.createdAt)):[];
  const own=activities.findLast(a=>a.actorUserId===currentUserId);
  const submission=event && submissions.find(item=>item.id===event.submissionId);
  const when=(a:TaskActivity)=>formatDate(a.createdAt,{dateStyle:"medium",timeStyle:"short"},language);
  const description=event?activityText(event,language):"";
  const playing=play && !!next && expanded && active && !covered && !away;
  const selected=event?.id;
  const nextId=next?.id;
  const end=events.at(-1)?.id;
  useEffect(()=>{
    if(!playing || nextId===undefined)return;
    const timer=window.setTimeout(()=>{
      choose(nextId);
      if(nextId===end)setPlay(false);
    },1750);
    return ()=>window.clearTimeout(timer);
  },[playing,selected,nextId,end]);
  useEffect(()=>{
    if(!active)return;
    const sync=()=>setAway(document.hidden || !!document.querySelector("dialog[open]"));
    document.addEventListener("visibilitychange",sync);
    document.addEventListener("toggle",sync,true);
    const overlays=typeof window.MutationObserver==="undefined"?null:new window.MutationObserver(sync);
    overlays?.observe(document.body,{childList:true});
    sync();
    return ()=>{
      overlays?.disconnect();
      document.removeEventListener("visibilitychange",sync);
      document.removeEventListener("toggle",sync,true);
    };
  },[active]);

  function seek(i:number){
    if(!events[i])return;
    setPlay(false);choose(events[i].id);
  }
  function reset(type:FlightFilter="all",actor:number|null=null){
    setFilter(type);setPerson(actor);setPlay(false);choose(null);setPin(null);
  }
  function locate(){
    requestAnimationFrame(()=>{
      const range=recorder.current?.querySelector<HTMLInputElement>(".fr-seek");
      (range&&!range.disabled?range:recorder.current)?.focus({preventScroll:true});
      recorder.current?.scrollIntoView?.({block:"nearest"});
    });
  }
  function inspect(pair:ReviewSpan){
    reset();setPin(pair.start.id);choose(pair.end.id);locate();
  }
  function endpoint(a:TaskActivity){
    if(a.id===pin)setPin(selected);
    seek(events.indexOf(a));
  }
  function openRevision(submissionId:number){
    setPlay(false);
    const details=document.getElementById("wf-revision-"+submissionId) as HTMLDetailsElement|null;
    if(!details)return;
    details.open=true;
    details.querySelector("summary")?.focus({preventScroll:true});
    details.scrollIntoView?.({block:"start"});
  }
  const canReplay=activities.length>1;
  return <section className="tw-activity" aria-labelledby="task-activity-title">
    <div className="fr-heading"><h2 id="task-activity-title">{ui("common.activity")}</h2>
      {canReplay && <button type="button" className="tw-inline-action" aria-expanded={expanded}
        onClick={()=>{show(!expanded);setPlay(false);}}>{expanded?t.collapsed:t.expand}</button>}
    </div>
    {activities.length >= 100 && <p>{ui("tasks.latestActivity")}</p>}
    {error && <p role="alert" className="error-message">{error}</p>}
    {loading && <p>{ui("tasks.loadingActivity")}</p>}
    {!loading && !error && activities.length === 0 && <p>{ui("tasks.emptyActivity")}</p>}
    {active && canReplay && expanded && <div ref={recorder} className="fr" tabIndex={-1}>
      <header className="fr-top">
        <h3><AudioLines size={18}/>{t.title}</h3>
        <select aria-label={t.filter} value={filter} onChange={e=>reset(e.target.value as FlightFilter,who)}>
          {(["all","people","reviews","status"] as const).map(k=><option key={k} value={k}>{t[k]}</option>)}
        </select>
        <select aria-label={t.team} value={who??""} onChange={e=>reset(filter,Number(e.target.value)||null)}>
          <option value="">{t.team}</option>
          {[...actors].map(([key,name])=><option key={key} value={key}>{name}</option>)}
        </select>
        {spans.length>0 && <button type="button" className="fr-bench" aria-expanded={lab}
          onClick={()=>{toggleLab(!lab);setPlay(false);}}><Gauge size={15}/>{t.pair}<b>{spans.length}</b></button>}
      </header>
      {lab && spans.length>0 && <ReviewWindow spans={spans} inspect={inspect} selected={paired}/>}
      {!event?<div className="fr-controls">{t.empty}<button type="button" onClick={()=>reset()}>{t.reset}</button></div>:<>
        <FlightPlot {...track} clock={clock&&track.scalable} selected={index} anchor={anchor} covered={!!covered||away}
          labels={[events[0],events.at(-1)!].map(a=>formatDate(a.createdAt,{month:"short",day:"numeric",hour:"2-digit",minute:"2-digit"},language))}
          description={description+" · "+when(event)} onSeek={seek}/>
        <div className="fr-controls">
          <button type="button" className="fr-play" disabled={events.length<2} onClick={()=>{
            if(!next)choose(events[0].id);
            setPlay(!playing);
          }}>{playing?<Pause size={14}/>:<Play size={14}/>}{playing?t.pause:t.start}</button>
          <button type="button" disabled={!index} title={t.back} aria-label={t.back} onClick={()=>seek(index-1)}><ChevronLeft size={16}/></button>
          <span className="fr-count">{index+1} / {events.length}</span>
          <button type="button" disabled={!next} title={t.forward} aria-label={t.forward} onClick={()=>seek(index+1)}><ChevronRight size={16}/></button>
          <button type="button" title={t.live} aria-label={t.live} disabled={id===null}
            onClick={()=>{choose(null);setPlay(false);}}><StepForward size={14}/></button>
          {track.scalable&&<button type="button" className="fr-scale" title={t.switchScale} aria-pressed={clock} onClick={()=>setClock(!clock)}>
            <Timer size={14}/>{t.real}</button>}
          {clock&&track.longest>0&&<button type="button" className="fr-gap" title={t.gapHint}
            onClick={()=>{setPin(events[track.longest-1].id);seek(track.longest);}}>{t.longest} · {flightTime(track.gap,language)}</button>}
          <div className="fr-space"/>
          {own && own!==activities.at(-1) && <button type="button" className="fr-catch" onClick={()=>{reset();setPin(own.id);}}>
            <RadioTower size={14}/>{t.catchUp}</button>}
          <button type="button" className="fr-anchor" aria-pressed={anchor!==-1} onClick={()=>{setPlay(false);setPin(anchor!==-1?null:selected);}}>
            {anchor!==-1?<><PinOff size={14}/>{t.unpin}</>:<><Pin size={14}/>{t.pin}</>}
          </button>
        </div>
        <div className="fr-detail" onClickCapture={()=>setPlay(false)}>
          <div className="fr-event">
            <div className="fr-text" aria-live={playing?"off":"polite"}>
              <small><i style={{background:track.points[index].color}}/>{when(event)}
                {(event.fromStatus||event.toStatus)&&<b>{[event.fromStatus,event.toStatus].filter(Boolean).map(v=>status(v!)).join(" → ")}</b>}</small>
              <strong>{description}</strong>
              {event.reopeningReason&&<p>{event.reopeningReason}</p>}
            </div>
            <div className="fr-links">
              {submission&&<button type="button" onClick={()=>openRevision(submission.id)}>{t.rev} {submission.revisionNumber}<ArrowUpRight size={15}/></button>}
              {paired&&<button type="button" className="fr-match" onClick={()=>inspect(paired)} title={t.match}>
                <Clock3 size={14}/>{t.review} · {flightTime(paired.duration,language)}<ChevronsRight size={13}/></button>}
            </div>
          </div>
          {submission&&<RevisionOrbit activeOnly currentId={submission.id} submissions={submissions} files={attachments.files}
            filesReady={!attachments.loading&&!attachments.error}/>}
          {interval&&first&&last?<div className="fr-range">
            <div className="fr-between">
              <button type="button" title={t.go} onClick={()=>endpoint(first)}>{activityText(first,language)}</button>
              {last!==first?<><ChevronsRight size={15}/><button type="button" title={t.go} onClick={()=>endpoint(last)}>{activityText(last,language)}</button></>:t.move}
            </div>
            {first!==last&&<>
              <div className="fr-stats">
                <span>{t.duration}<b>{flightTime(interval.duration,language)}</b></span>
                <span>{t.actions}<b>{interval.events.length}</b></span>
                <span>{t.actors}<b>{interval.actors}</b></span>
                <span>{t.decisions}<b>{interval.decisions}</b></span>
                <span>{t.changes}<b>{interval.changes}</b></span>
              </div>
              {context.length>0&&<details className="fr-context"><summary><MessageSquare size={14}/>{t.joint} · {context.length}</summary>
                <div>{context.map(m=><button type="button" key={m.id} title={t.show} onClick={()=>openMessage(m.id)}>
                  <strong>{m.senderUserName}</strong><span>{m.content||t.attachment}</span><ArrowUpRight size={14}/>
                </button>)}</div>
              </details>}
            </>}
          </div>:<p className="fr-hint">{t.hint}</p>}
        </div>
      </>}
    </div>}
    {expanded && canReplay && (filter!=="all" || who!==null) && <button className="tw-inline-action fr-reset" type="button" onClick={()=>reset()}>
      <RotateCcw size={13}/>{t.reset} · {events.length}/{activities.length}</button>}
    <ol>
      {(expanded && canReplay ? events : activities).slice().reverse().map((activity) => <li key={activity.id}
          data-marked={expanded && interval?.ids.has(activity.id)} data-chosen={canReplay && expanded && activity.id===selected}>
        <div className="fr-log">
          {canReplay && <button type="button" aria-label={t.open+" · "+activityText(activity,language)} title={t.open}
            onClick={()=>{if(!expanded)reset();show(true);choose(activity.id);setPlay(false);locate();}}><Crosshair size={14}/></button>}
          <div><span>{activityText(activity, language)}</span>
            {activity.reopeningReason && <p>{activity.reopeningReason}</p>}</div>
        </div>
        <time dateTime={activity.createdAt}>{when(activity)}</time>
      </li>)}
    </ol>
  </section>;
}
