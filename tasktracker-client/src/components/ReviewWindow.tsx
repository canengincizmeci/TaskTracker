import { useState } from "react";
import { ArrowRight, ArrowUpRight } from "lucide-react";
import { useLocale } from "../i18n/localeContext";
import { flightTime, reviewWindow, type ReviewSpan } from "../features/nexus-3d/engine/flight";
import { useFlightText } from "./flightText";

export default function ReviewWindow({spans,inspect,selected}:{
  spans:ReviewSpan[];inspect:(r:ReviewSpan)=>void;selected?:ReviewSpan
}){
  const t=useFlightText(),{language}=useLocale();
  const [hours,setHours]=useState(8);
  const {ordered,over,median,excess}=reviewWindow(spans,hours);
  const time=(ms:number)=>flightTime(ms,language);
  const cap=hours*3600000,scale=Math.max(ordered[0].duration,cap);
  return <section className="fr-lab" aria-label={t.pair}>
    <header><strong>{t.simulation}</strong><small>{t.scope}</small></header>
    <label>{t.target}<input aria-label={t.target} type="range" value={hours} min="1" max="48"
      onChange={e=>setHours(e.target.valueAsNumber)}/><output>{time(cap)}</output></label>
    <div className="fr-bars" aria-label={t.fastest}>
      {ordered.map(pair=><button key={pair.end.id} type="button" onClick={()=>inspect(pair)} aria-pressed={selected===pair} title={t.trace}>
        <strong>{pair.start.revisionNumber?"v"+pair.start.revisionNumber:"#"+pair.start.submissionId}</strong>
        <span>{pair.start.actorUserName} <ArrowRight size={12}/> {pair.end.actorUserName}</span>
        <i><em style={{width:100*Math.min(pair.duration,cap)/scale+"%"}}/>
          <em style={{width:100*Math.max(0,pair.duration-cap)/scale+"%"}}/>
          <b style={{left:100*cap/scale+"%"}}/></i>
        <small>{time(pair.duration)}</small><ArrowUpRight size={13}/>
      </button>)}
    </div>
    <div className="fr-stats" aria-live="polite">
      <span>{t.pairs}<b>{spans.length}</b></span><span>{t.median}<b>{time(median)}</b></span>
      <span>{t.over}<b>{over.length}</b></span><span>{t.extra}<b>{time(excess)}</b></span>
    </div>
    <p>{t.windowHint}</p>
  </section>;
}
