import { useState, type CSSProperties } from "react";
import { ArrowDownWideNarrow, ChevronDown, ListFilter, Search, Users, X, Zap } from "lucide-react";
import { useLocale } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import type { SubTaskStatus } from "../types/subTask";
import { defaultLens, stages, subtaskColors, unassigned, type Lens, type lensResults } from "../utils/subtaskLens";
import "../styles/subtask-lens.css";

const labels = {
  en: {
    find:"Find a subtask or person", open:"Open", due:"Due today or earlier", created:"Creation order",
    ready:"My actions", readyHint:"Subtasks you can start, complete, submit or review",
    group:"Filter by assignee", pending:"open", all:"Everyone", showing:"Showing individual progress",
    old:"Assignee no longer available", reset:"Reset", more:"Show all", less:"Show fewer",
  },
  tr: {
    find:"Alt görev veya kişi ara", open:"Açık", due:"Bugün veya geciken", created:"Oluşturma sırası",
    ready:"Yapabileceklerim", readyHint:"Başlatabileceğiniz, tamamlayabileceğiniz, gönderebileceğiniz veya inceleyebileceğiniz alt görevler",
    group:"Atanan kişiye göre filtrele", pending:"açık", all:"Herkes", showing:"Kişisel ilerleme gösteriliyor",
    old:"Atanan kişi artık mevcut değil", reset:"Sıfırla", more:"Tümünü göster", less:"Daha az göster",
  },
};

export default function SubtaskLensBar({lens, results, update, reset, total, locked, chooseStatus}: {
  lens: Lens; results: ReturnType<typeof lensResults>; update: (patch:Partial<Lens>) => void;
  chooseStatus:(stage:SubTaskStatus)=>void;
  reset: () => void; total: number; locked:boolean;
}) {
  const {language} = useLocale();
  const copy = labels[language], ui = useUiText();
  const status = useTaskStatusLabel();
  const [expanded, setExpanded] = useState(false);
  const [allPeople, setAllPeople] = useState(false);
  const {person, roster, actionableCount, matches} = results;
  const filtered = lens.query || lens.stage !== "all" || lens.actionable || lens.person !== null || lens.order !== defaultLens.order;
  const available = roster.length > 1 || roster[0]?.id !== unassigned || lens.person !== null;
  const visible = allPeople ? roster : roster.filter((p,i) => i<8 || p.id===lens.person);
  const personLabel = (id:number,name:string) => id===unassigned ? ui("common.unassigned") : name || "#"+id;
  const focus = person ? personLabel(person.id,person.name) : lens.person !== null ? copy.old : "";
  return <div className="st-lens">
    <div className="st-lens-tools">
      <div className="st-lens-search">
        <Search size={15}/>
        <input type="search" value={lens.query} maxLength={200} aria-label={copy.find} placeholder={copy.find}
          onChange={e=>update({query:e.target.value})} onKeyDown={e=>{if(e.key==="Escape") update({query:""});}}/>
      </div>
      <div className="st-lens-select">
        <ListFilter size={15}/>
        <select value={lens.stage} aria-label={ui("common.status")} onChange={e=>update({stage:e.target.value as Lens["stage"]})}>
          <option value="all">{ui("work.allStatuses")}</option>
          <option value="open">{copy.open}</option>
          <option value="due">{copy.due}</option>
          {stages.map(stage => <option key={stage} value={stage}>{stage === "InReview" ? ui("atlas.review") : status(stage)}</option>)}
        </select>
        <ChevronDown size={13}/>
      </div>
      <div className="st-lens-select">
        <ArrowDownWideNarrow size={15}/>
        <select value={lens.order} aria-label={ui("dashboard.sort")} onChange={e=>update({order:e.target.value as Lens["order"]})}>
          <option value="created">{copy.created}</option>
          <option value="deadline">{ui("work.sortDue")}</option>
          <option value="priority">{ui("work.sortPriority")}</option>
        </select>
        <ChevronDown size={13}/>
      </div>
      {(!locked || lens.actionable) && <button type="button" aria-pressed={lens.actionable}
        className="st-lens-action" title={copy.readyHint} onClick={()=>update({actionable:!lens.actionable})}>
        <Zap size={14}/>{copy.ready}<b>{actionableCount}</b>
      </button>}
      {available && <button type="button" className="st-lens-people" title={copy.group}
        aria-expanded={expanded} onClick={()=>setExpanded(!expanded)}>
        <Users size={15}/>{ui("common.people")}<b>{roster.length}</b><ChevronDown size={13}/>
      </button>}
    </div>
    {expanded && available && <div className="st-lens-roster" role="group" aria-label={copy.group}>
      <button type="button" aria-pressed={lens.person===null} onClick={()=>update({person:null})}>{copy.all}</button>
      {visible.map(member=>{
        let offset = 0;
        const summary:string[] = [];
        const bands = stages.filter(stage=>member.counts[stage]>0).map(stage=>{
          const start = offset;
          summary.push(status(stage)+" "+member.counts[stage]);
          offset += 100*member.counts[stage]/member.total;
          return subtaskColors[stage]+" "+start+"% "+offset+"%";
        });
        const name = personLabel(member.id,member.name);
        const title = name+" · "+summary.join(" · ");
        return <button type="button" key={member.id} aria-pressed={lens.person===member.id} title={title} aria-label={title}
          onClick={()=>update({person:lens.person===member.id?null:member.id})}>
          <i style={{"--bands":"conic-gradient("+bands.join(",")+")"} as CSSProperties}/>
          <span>{name}</span><small>{member.open} {copy.pending}</small>
        </button>;
      })}
      {roster.length > 8 && <button type="button" onClick={()=>setAllPeople(!allPeople)}>{allPeople ? copy.less : copy.more}</button>}
    </div>}
    {filtered && <div className="st-lens-summary">
      <span role="status">{ui("subtasks.items")} · {matches.length} / {total}</span>
      {focus && (!expanded || !person) && <button type="button" onClick={()=>update({person:null})} title={copy.all}>
        <strong>{focus}</strong><X size={14}/>
      </button>}
      {!!person?.id && <small>{copy.showing}</small>}
      {!!person?.id && stages.filter(stage=>person.counts[stage]).map(stage=>
        <button key={stage} type="button" aria-pressed={lens.stage===stage} className="st-band"
          onClick={()=>chooseStatus(stage)}><i style={{background:subtaskColors[stage]}}/>
          {stage==="InReview" ? ui("atlas.review") : status(stage)} {person.counts[stage]}
        </button>)}
      <button type="button" className="st-lens-clear" onClick={reset}>{copy.reset}</button>
    </div>}
  </div>;
}
