import { Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState, type CSSProperties } from "react";
import { Link, useNavigate } from "react-router-dom";
import {
  ArrowUpRight, ChevronLeft, ChevronRight, Expand, GitFork, Info, Minimize2,
  Orbit, Pause, Play, Scan, Signal, Telescope, X, List, PanelBottomOpen, UserRound, Mountain, ListPlus, ListCheck, Route,
} from "lucide-react";
import { useUiText } from "../../i18n/uiText";
import { useLocale } from "../../i18n/localeContext";
import { formatDate } from "../../i18n/format";
import { useTaskStatusLabel } from "../../utils/taskDisplay";
import type { WorkTaskListItem, WorkTaskPriority, WorkTaskStatus } from "../../types/workDashboard";
import { useTaskFocus } from "../../components/focusSession";
import { toUniverseNodes } from "../task-universe/types";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import { familyPageSize, layoutWorkMap, zoomLayout, pigments, priorities, routeControls, type MapGroup, type MapMode, type WorkMap } from "./engine/workMap";
import "../../styles/work-map.css";
import Horizon from "./Horizon";
import { stepColor, traceMap } from "./engine/tracePlan";
import { usePlanTrail } from "./PlanTrail";

import type { AllWork } from "./engine/allWork";

const MapCanvas = lazy(() => import("./NexusTaskUniverseCanvas"));
const modes = [
  ["workflow", "atlas.workflow", Orbit],
  ["priority", "common.priority", Signal],
  ["horizon", "horizon.name", Mountain],
  ["links", "atlas.links", GitFork],
] as const;

function MapFallback({map, selectedId}: { map: WorkMap; selectedId?: string }) {
  return <svg className="map-fallback" width={map.width} height={map.height} fill="none" aria-hidden="true">
    {map.worlds.map(world => world.orbits.map(({rx,ry},i) =>
      <ellipse key={world.group+i} cx={world.x} cy={world.y} rx={rx} ry={ry}
        stroke={pigments[world.group]} strokeOpacity=".34" />))}
    {map.routes.map((route,index) => {
      const [a,b] = routeControls(route,map,0);
      const {from,to,related,color} = route;
      const active = route.step!=null || (selectedId && related?.includes(selectedId));
      return <path key={index} d={`M${from.x} ${from.y} C${a.x} ${a.y} ${b.x} ${b.y} ${to.x} ${to.y}`}
        stroke={color} opacity={active ? .94 : .4} strokeWidth={active ? 2 : 1}
        strokeDasharray={related && !active ? "5 4" : undefined} />;
    })}
  </svg>;
}

export default function NexusTaskUniverse({
  tasks, materializedTitle, activeStatus, onStatusFilter, activePriority, onPriorityFilter,
  selectedId, onSelect, onLocate, onHide, page, horizon, onHorizon, allWork, onHorizonLocate, horizonKey,
}: {
  tasks: WorkTaskListItem[];
  materializedTitle?: string;
  activeStatus?: WorkTaskStatus | "";
  onStatusFilter?: (status: WorkTaskStatus | "") => void;
  activePriority?: WorkTaskPriority | "";
  onPriorityFilter?: (priority: WorkTaskPriority | "") => void;
  selectedId?: string;
  onSelect?: (id: string) => void;
  onLocate?: (id: string) => void;
  onHide?: () => void;
  page?: number;
  horizon?: boolean;
  onHorizon?: (open:boolean)=>void;
  allWork?: AllWork;
  horizonKey?: string;
  onHorizonLocate?: (id:string,page:number)=>void;
}) {
  const ui = useUiText();
  const navigate = useNavigate();
  const [inspect, setInspect] = useState(false);
  const drag = useRef<{x: number; moved: boolean} | null>(null);
  const [hover, setHover] = useState("");
  const { language } = useLocale();
  const focus = useTaskFocus();
  const statusLabel = useTaskStatusLabel();
  const nodes = useMemo(() => toUniverseNodes(tasks), [tasks]);
  const [picked, setPicked] = useState("");
  const [mode, setMode] = useState<MapMode>("workflow");
  const [expanded, setExpanded] = useState(false);
  const [draw, setDraw] = useState(false);
  const [paused, setPaused] = useState(prefersReducedMotion);
  const still = paused || !!focus?.covered;
  useEffect(() => {
    const media = window.matchMedia?.("(prefers-reduced-motion: reduce)");
    const change = () => setPaused(!!media?.matches);
    media?.addEventListener?.("change", change);
    return () => media?.removeEventListener?.("change", change);
  }, []);
  const [help, setHelp] = useState(false);
  const [failed, setFailed] = useState(false);
  const [size, setSize] = useState({width:0,height:0});
  const canRender = useMemo(() => detectWebGLSupport() && typeof IntersectionObserver !== "undefined", []);
  const field = useRef<HTMLDivElement>(null);
  const fail = useCallback(() => setFailed(true), []);
  useEffect(() => {
    if (!field.current || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(([{contentRect}]) => {
      const width = Math.round(contentRect.width);
      const height = Math.round(contentRect.height);
      if (width && height) setSize(prev => width === prev.width && height === prev.height ? prev : {width,height});
    });
    observer.observe(field.current);
    return () => observer.disconnect();
  }, [horizon]);

  const selected = nodes.find(n => n.id === (selectedId ?? picked))
    ?? nodes.find(n => materializedTitle && n.subTaskId === null && n.title.trim().toLowerCase() === materializedTitle.trim().toLowerCase())
    ?? nodes[0];
  const branches = nodes.filter(n => n.taskId === selected?.taskId && n.subTaskId != null);
  const first = mode === "links" ? Math.floor(Math.max(0,branches.indexOf(selected))/familyPageSize)*familyPageSize : 0;
  const familyId = mode === "links" ? selected?.taskId : undefined;
  const showCancelled = activeStatus === "Cancelled" || nodes.some(n => n.status === "Cancelled");
  const zoomGroup = expanded && selected && mode !== "links"
    ? mode === "workflow" ? selected.status : selected.priority : undefined;
  const matching = nodes.filter(n => (mode === "workflow" ? n.status : n.priority) === zoomGroup);
  const limit = size.width < 720 ? 3 : 8;
  const offset = Math.floor(Math.max(0,matching.indexOf(selected))/limit)*limit;
  const map = useMemo(() => {
    const w = size.width || 920, h = size.height || 242;
    return zoomGroup && mode !== "links"
      ? zoomLayout(nodes, mode, zoomGroup, w, h, offset)
      : layoutWorkMap(nodes, mode, w, h, showCancelled, familyId, first);
  }, [familyId,first,mode,nodes,offset,showCancelled,size,zoomGroup]);
  const {family,zoom} = map;
  const canDraw=!horizon && !zoom && !family && mode!=="links" && !!focus?.plan && !!nodes.length;
  const tracing=canDraw && draw;
  const plan=focus?.plan;
  const rendered=useMemo(()=>tracing && plan ? traceMap(map,plan) : map,[map,plan,tracing]);
  const deck = zoom?.tasks ?? nodes;
  const deckIndex = deck.indexOf(selected);
  const select = (id: string) => {
    setHover("");
    if (selectedId === undefined) setPicked(id);
    onSelect?.(id);
  };
  const trail=usePlanTrail(map,select);
  const exitTrail=()=>{trail.cancel();setDraw(false);};
  const focusNode = (id: string) => window.requestAnimationFrame(() => {
    const target = field.current?.querySelector<HTMLElement>(`[data-node="${id}"]`);
    target?.focus({preventScroll:true});
    target?.scrollIntoView({block:"nearest",inline:"nearest",behavior:"instant"});
  });
  const cycle = (step: number, moveFocus = false) => {
    if (!deck.length) return;
    const next = deck[(deckIndex+step+deck.length)%deck.length];
    select(next.id);
    if (moveFocus) focusNode(next.id);
  };
  const filter = (group: MapGroup) => {
    if (mode === "priority") onPriorityFilter?.(activePriority === group ? "" : group as WorkTaskPriority);
    else onStatusFilter?.(activeStatus === group ? "" : group as WorkTaskStatus);
  };
  const label = (group: MapGroup) => priorities.includes(group as WorkTaskPriority)
    ? ui(`priority.${group as WorkTaskPriority}`) : group === "InReview" ? ui("atlas.review") : statusLabel(group);
  const fallback = !canRender || failed;
  const hint = horizon ? ui("horizon.hint")+" "+ui("horizon.keys") : [ui(mode === "links" ? "atlas.linksHint" : zoom ? "atlas.scrub" : "atlas.hint"), ui("atlas.keyHint"), ui("atlas.page")].join(" ");
  const inPlan = focus?.plan?.some(item => item.path===selected?.detailPath);
  const planHint = ui(inPlan ? "horizon.remove" : "horizon.add");
  const drawingFallback = <MapFallback map={rendered} selectedId={selected?.id} />;
  return (
    <section id="work-map" className="work-map" aria-label={ui("atlas.map")} data-expanded={expanded} data-mode={horizon?"horizon":mode} data-horizon={!!horizon} data-zoom={!!zoom && !horizon}
      onKeyDown={e => {
        if (e.altKey || e.metaKey || e.ctrlKey) return;
        if (horizon) {
          if(e.key==="Escape"){setHelp(false);setExpanded(false);}
          return;
        }
        if (e.key === "Escape") {
          exitTrail();
          setHover(""); setExpanded(false); setHelp(false); setInspect(false);
          if (expanded && selected) focusNode(selected.id);
        }
        if (["ArrowLeft","ArrowRight","ArrowUp","ArrowDown","Home","End"].includes(e.key) && deck.length) {
          e.preventDefault();
          const step = e.key === "Home" ? -deckIndex : e.key === "End" ? deck.length-1-deckIndex
            : e.key === "ArrowLeft" || e.key === "ArrowUp" ? -1 : 1;
          cycle(step,true);
        }
      }}>
      <header>
        <div className="map-modes" role="group" aria-label={ui("atlas.group")}>
          {modes.map(([id,key,Icon]) => (id!=="horizon" || onHorizon) && <button key={id} type="button" aria-pressed={(horizon?"horizon":mode)===id} aria-label={ui(key)} title={ui(key)}
            onClick={() => {exitTrail();onHorizon?.(id==="horizon"); if(id!=="horizon")setMode(id); setHover(""); setHelp(false); if (field.current) field.current.scrollTop=0;}}>
            <Icon size={15}/><span>{ui(key)}</span>
          </button>)}
        </div>
        <div className="map-tools">
          {page && !horizon && <small title={ui("atlas.page")}>{ui("dashboard.page")} {page}</small>}
          {canDraw && <button type="button" className="trail-toggle" aria-pressed={tracing}
            title={ui("trail.label")} aria-label={ui("trail.label")}
            onClick={()=>{trail.cancel();setHelp(false);setDraw(!draw);}}>
            <Route size={15}/><span>{ui("trail.label")}</span>{!!plan?.length && <b>{plan.length}</b>}
          </button>}
          <button type="button" onClick={() => setHelp(!help)} aria-expanded={help} aria-label={hint} title={hint}><Info size={16}/></button>
          {!fallback && <button type="button" onClick={() => setPaused(!paused)}
            aria-label={ui(paused ? "atlas.play" : "atlas.pause")} title={ui(paused ? "atlas.play" : "atlas.pause")}>
            {paused ? <Play size={15}/> : <Pause size={15}/>}
          </button>}
          <button type="button" aria-label={ui(expanded ? "atlas.shrink" : "atlas.expand")} title={ui(expanded ? "atlas.shrink" : "atlas.expand")}
            onClick={() => {exitTrail();setHover(""); setExpanded(!expanded);}}>{expanded ? <Minimize2 size={16}/> : <Expand size={16}/>}</button>
          {onHide && <button type="button" onClick={onHide} title={ui("nexus.hide3DSpace")} aria-label={ui("nexus.hide3DSpace")}><X size={17}/></button>}
        </div>
        {help && <p role="status">{hint} {canDraw && ui("trail.shortcut")}</p>}
      </header>
      {horizon ? <Horizon key={horizonKey} tasks={allWork?.items ?? tasks} select={select} selectedId={selectedId || selected?.id}
        allWork={allWork} onLocate={onHorizonLocate}
        paused={still} fallback={fallback} onFail={fail} multiplePages={!!page}/> : <>
      {zoom && <div className="map-pivots" role="group" aria-label={ui("atlas.group")}>
        {zoom.groups.map(({key,tasks:group}) => <button type="button" key={key}
          style={{"--tone":pigments[key]} as CSSProperties} aria-pressed={key===zoomGroup}
          onClick={() => select(group[0].id)}>{label(key)} <b>{group.length}</b></button>)}
      </div>}
      <div ref={field} className="map-window" style={{minHeight:map.minHeight}} data-extra={showCancelled && mode === "workflow"}>
        <div className="map-plane" data-trace={tracing} style={{height:map.height}}>
          {fallback || !size.width ? drawingFallback : (
            <NexusErrorBoundary fallback={drawingFallback}>
              <Suspense fallback={drawingFallback}>
                <MapCanvas map={rendered} paused={still} selectedId={hover || selected?.id || ""} onFail={fail}/>
              </Suspense>
            </NexusErrorBoundary>
          )}
          {map.worlds.map(({group,x,y,radius,total}) => {
            const style = {left:x,top:y,"--tone":pigments[group],"--diameter":radius*2+"px"} as CSSProperties;
            if (zoom) {
              return <button type="button" key={group} className="map-planet map-root map-scrub"
                aria-label={ui("atlas.scrub")} title={ui("atlas.scrub")} style={style}
                onPointerDown={e => {
                  if (!e.isPrimary || e.button !== 0) return;
                  e.currentTarget.setPointerCapture(e.pointerId);
                  drag.current = {x:e.clientX,moved:false};
                }}
                onPointerMove={e => {
                  const held = drag.current;
                  if (!held || !e.currentTarget.hasPointerCapture(e.pointerId)) return;
                  const distance = e.clientX-held.x;
                  if (Math.abs(distance)<32) return;
                  held.x = e.clientX;
                  held.moved = true;
                  cycle(distance>0 ? 1 : -1);
                }}
                onPointerCancel={() => {drag.current=null;}}
                onClick={e => {
                  if (e.detail===0 || !drag.current?.moved) cycle(1);
                  drag.current=null;
                }}>
                <span><strong>{label(group)} · {total}</strong><small>‹ {ui("atlas.rotate")} ›</small></span>
              </button>;
            }
            if (family) {
              const title = family.parent?.title || selected.parentTitle || ui("atlas.parent");
              const contents = <span title={title}>
                <small>{family.branches.length ? ui("atlas.parent") : label(group)} · #{selected.taskId}</small>
                <strong>{title}</strong>
              </span>;
              const root = family.parent;
              return root ?
                <button key={root.id} type="button" className="map-planet map-root tu-node-card__select"
                  style={style} data-node={root.id} aria-pressed={root.id===selected.id} aria-label={title}
                  onClick={() => select(root.id)} onKeyDown={e => {
                    if (e.key === "Enter" && root === selected) {e.preventDefault(); navigate(root.detailPath);}
                  }}>{contents}</button> :
                <div key={group} className="map-planet map-root" style={style}>{contents}</div>;
            }
            const active = group === activePriority || group === activeStatus;
            return <button key={group} type="button" className="map-planet" aria-pressed={active} title={label(group)}
              style={style} onClick={() => filter(group)}>
              <span>{label(group)} <b>{total}</b></span>
            </button>;
          })}
          {family?.contacts.map(({x,y,node,role}) => {
            const name = (role === "owner" ? node.ownerName : node.assignedTo) || ui("common.unassigned");
            return <div className="map-contact" key={role+node.id} style={{left:x,top:y}} title={name}>
              <UserRound size={16}/><div><small>{ui(role === "owner" ? "common.owner" : "common.assignee")}</small><strong>{name}</strong></div>
            </div>;
          })}
          {tracing && trail.drawing}
          {map.satellites.map(satellite => {
            const {node,x,y,color}=satellite;
            const step=plan?.findIndex(t=>t.path===node.detailPath)??-1;
            return <button type="button" key={node.id} data-node={node.id}
              {...(tracing ? trail.controls(satellite) : {})}
              className={"tu-node-card__select " + (map.cardWidth ? "map-card" : "map-moon")}
              aria-label={[node.title,node.assignedTo,label(node.status)].filter(Boolean).join(" · ")} aria-pressed={node === selected}
              tabIndex={node === selected || map.cardWidth ? 0 : -1}
              onPointerEnter={e => {if (e.pointerType === "mouse") setHover(node.id);}}
              onPointerLeave={() => setHover("")}
              data-left={!!zoom && x < map.width/2}
              data-kin={node.taskId === selected?.taskId}
              style={{left:x, top:y, "--tone":color, width:map.cardWidth || undefined} as CSSProperties}
              onClick={e => {
                if (tracing && e.detail!==0) return;
                if(tracing || e.shiftKey)focus?.togglePlan({title:node.focusTitle,path:node.detailPath});
                select(node.id);
              }} onDoubleClick={e => {if(!tracing && !e.shiftKey)navigate(node.detailPath);}}
              onKeyDown={e => {
                if (e.key === "Enter" && node === selected) { e.preventDefault(); navigate(node.detailPath); }
              }}>
              {tracing && step>=0 && <b className="trail-number" style={{background:stepColor(step)}}>{step+1}</b>}
              {map.cardWidth ? <>
                <small>#{node.taskId}{node.subTaskId != null && "."+node.subTaskId} · {label(mode === "workflow" ? node.priority : node.status)}
                  {map.width < 650 && " · " + (node.assignedTo || ui("common.unassigned"))}</small>
                <strong title={node.title}>{node.title}</strong>
              </> : <span aria-hidden="true" data-under={y < 54}
                style={{left:Math.min(0, map.width-126-x)+Math.max(0,126-x)}}>
                {node.title}
                {node.subTaskId != null && node.assignedTo && <small>{node.assignedTo}</small>}
              </span>}
            </button>;
          })}
          {!selected && mode === "links" && <p>{ui("dashboard.noItems")}</p>}
        </div>
      </div>
      {tracing && trail.legend(exitTrail)}
      {family && family.branches.length > familyPageSize &&
        <div className="map-branches">
          <button type="button" onClick={() => select(branches[first-1].id)} disabled={!first} aria-label={ui("dashboard.previous")}>
            <ChevronLeft size={15}/>
          </button>
          {ui("subtasks.items")} · {first+1}–{Math.min(first+familyPageSize,branches.length)} / {branches.length}
          <button type="button" onClick={() => select(branches[first+familyPageSize].id)}
            disabled={first+familyPageSize >= branches.length} aria-label={ui("dashboard.next")}>
            <ChevronRight size={15}/>
          </button>
        </div>}
      {inspect && selected && <div className="map-inspect">
        <strong>{selected.title}</strong>
        {selected.description && <p>{selected.description}</p>}
        <small>{[selected.parentTitle, selected.category, label(selected.status),
          label(selected.priority), selected.assignedTo || ui("common.unassigned")].filter(Boolean).join(" · ")}</small>
      </div>}
      <footer className={fallback ? "tu-fallback" : undefined}>
        {selected ? <>
          <div className="map-step">
            <button type="button" disabled={deck.length < 2} aria-label={ui("dashboard.previous")} onClick={() => cycle(-1)}><ChevronLeft size={17}/></button>
            <span>{deckIndex+1} / {deck.length}</span>
            <button type="button" disabled={deck.length < 2} aria-label={ui("dashboard.next")} onClick={() => cycle(1)}><ChevronRight size={17}/></button>
          </div>
          <div aria-live="polite" className="map-selection" style={{"--tone":pigments[selected.status]} as CSSProperties}>
            <i/><Link id="map-open" title={selected.title} to={selected.detailPath}>{selected.title}</Link>
            {selected.assignedTo && selected.subTaskId != null && <small>{selected.assignedTo}</small>}
            {selected.dueDate && <time dateTime={selected.dueDate}>{formatDate(selected.dueDate, {day:"numeric",month:"short"},language)}</time>}
          </div>
          <button type="button" className="map-focus" onClick={() => setInspect(!inspect)}
            aria-label={ui("atlas.preview")} title={ui("atlas.preview")} aria-expanded={inspect}><PanelBottomOpen size={17}/></button>
          {onLocate && <button type="button" className="map-focus" onClick={() => onLocate(selected.id)}
            aria-label={ui("atlas.locateRow")} title={ui("atlas.locateRow")}><List size={17}/></button>}
          {focus?.plan && <button type="button" className="map-focus map-plan" title={planHint} aria-label={planHint}
            aria-pressed={inPlan} onClick={()=>focus.togglePlan({path:selected.detailPath,title:selected.focusTitle})}>
            {inPlan ? <ListCheck size={17}/> : <ListPlus size={17}/>}
          </button>}
          {focus && <button type="button" className="map-focus" title={ui("atlas.focus")} aria-label={ui("atlas.focus")}
            aria-pressed={focus.target?.path===selected.detailPath}
            onClick={() => focus.choose({path:selected.detailPath,title:selected.focusTitle})}><Scan size={17}/></button>}
          <Link className="map-action" to={selected.detailPath} aria-label={ui("atlas.open")+" "+selected.title}>
            <span>{ui(selected.subTaskId == null ? "dashboard.openTask" : "dashboard.openSubtask")}</span><ArrowUpRight size={15}/>
          </Link>
        </> : <><Telescope size={17}/>{ui("dashboard.noItems")}</>}
      </footer>
      </>}
    </section>
  );
}
