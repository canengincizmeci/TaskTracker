import { ArrowLeft, Check, Focus, GitBranch, UserRound, UsersRound } from "lucide-react";
import { useLocale } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import { formatDate } from "../i18n/format";
import type { handoffRoutes, Opening, RouteKind } from "../features/nexus-3d/engine/handoffs";
import { useLaunchText } from "./launchText";

type Props={
  analysis:ReturnType<typeof handoffRoutes>; open:Opening[]; kind:RouteKind; selected:number;
  setKind:(kind:RouteKind)=>void; setGoal:(n:number)=>void; select:(id:number)=>void;
  close:()=>void; apply:()=>void; busy:boolean;
};

export default function HandoffPlanner({analysis,open,kind,selected,setKind,setGoal,select,close,apply,busy}:Props){
  const t=useLaunchText(),ui=useUiText(),{language}=useLocale();
  const {count,eligible,routes}=analysis;
  const route=routes[kind];
  const numbers=new Map(open.map((g,i)=>[g.item.id,i+1]));
  const current=open.find(g=>g.item.id===selected);
  return <section className="lc-inspector lc-planner">
    <div className="lc-list-title"><h3>{t.route}</h3>
      <button type="button" className="lc-prev" onClick={close}><ArrowLeft size={13}/>{t.briefBack}</button>
    </div>
    <label>{t.goal}
      <input aria-label={t.goal} type="range" disabled={eligible<2} min={1} max={Math.max(1,eligible)}
        value={count||1} onChange={e=>setGoal(e.target.valueAsNumber)}/>
      <output>{count} / {eligible}</output>
    </label>
    {count>0?<><div className="lc-options">
      {(["team","short","due"] as const).map(k=>
        <button key={k} type="button" aria-pressed={kind===k} onClick={()=>setKind(k)}>
          {k==="team"?<UsersRound size={16}/>:k==="short"?<GitBranch size={16}/>:<Focus size={16}/>}
          <strong>{t[k]}</strong>
          <span>{routes[k].people.size} {t.owners}</span><span>{routes[k].steps} {t.steps}</span>
        </button>)}
    </div>
    {current&&<div className="lc-selected"><b>{t.sector} {numbers.get(current.item.id)}</b>{current.item.title}</div>}
    <div className="lc-proposals">
      {route.items.map(({item,left})=><button key={item.id} type="button" aria-pressed={item.id===selected} onClick={()=>select(item.id)}>
        <b>{numbers.get(item.id)}</b>
        <span><strong>{item.title}</strong>
          <small><UserRound size={12}/>{left.map(d=>d.name||ui("common.unassigned")).join(", ")}</small>
        </span>
        {item.dueDate&&<small>{formatDate(item.dueDate,{month:"short",day:"numeric"},language)}</small>}
      </button>)}
    </div></>:<p>{t.none}</p>}
    <div className="lc-plan-action">
      <p>{t.proposed}</p><button type="button" className="lc-apply" disabled={busy||!count} onClick={apply}>
        <Check size={16}/>{t.use} · {count}
      </button>
    </div>
  </section>;
}
