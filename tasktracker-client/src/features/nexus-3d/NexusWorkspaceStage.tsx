import { lazy, Suspense, useMemo, useState, type CSSProperties, type ReactNode } from "react";
import { ChevronLeft, ChevronRight, List, Orbit, Search, X } from "lucide-react";
import { useLocale } from "../../i18n/localeContext";
import { useUiText } from "../../i18n/uiText";
import type { Task } from "../../types/task";
import { taskPriorityLabel, useTaskStatusLabel } from "../../utils/taskDisplay";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "./webglSupport";
import { pigments, priorities, stages } from "./engine/workMap";

const FlowCanvas = lazy(() => import("./NexusWorkspaceStageCanvas"));

const colors: Record<string, string> = pigments;
const priorityOrder: string[] = [...priorities].reverse();
const pageSize = 5;

type Selection = { status?: string; target?: string };
export type WorkspaceFlow = {
  key: string;
  status: string;
  target: string;
  start: number;
  end: number;
  color: string;
  count: number;
  highlighted: boolean;
};

const matches = (status: string, target: string, selection: Selection) =>
  (!selection.status || selection.status === status) && (!selection.target || selection.target === target);

export default function NexusWorkspaceStage({ tasks, visible, actions, children }: {
  tasks: Task[];
  actions: ReactNode;
  visible: boolean;
  children: (items: Task[]) => ReactNode;
}) {
  const ui = useUiText();
  const statusLabel = useTaskStatusLabel();
  const { language } = useLocale();
  const [selection, setSelection] = useState<Selection>({});
  const [preview, setPreview] = useState<Selection>();
  const [byPriority, setByPriority] = useState(false);
  const [compact, setCompact] = useState(false);
  const [page, setPage] = useState(0);
  const [query, setQuery] = useState("");
  const webGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);
  const target = (task: Task) => byPriority ? task.priority : String(task.assigneeUserId ?? "none");

  const { statuses, targets, pairs, totals } = useMemo(() => {
    const statuses = new Map<string, number>();
    const targets = new Map<string, string>();
    const totals = new Map<string, number>();
    const pairs = new Map<string, number>();
    for (const task of tasks) {
      const value = byPriority ? task.priority : String(task.assigneeUserId ?? "none");
      const key = `${task.status}/${value}`;
      statuses.set(task.status, (statuses.get(task.status) ?? 0) + 1);
      targets.set(value, byPriority ? taskPriorityLabel(value, ui) : task.assigneeUserName ?? ui("common.unassigned"));
      totals.set(value, (totals.get(value) ?? 0) + 1);
      pairs.set(key, (pairs.get(key) ?? 0) + 1);
    }
    const order: string[] = stages;
    return {
      statuses: [...statuses].sort(([a], [b]) => order.indexOf(a) - order.indexOf(b)),
      targets: [...targets].sort(([a], [b]) => byPriority ? priorityOrder.indexOf(a) - priorityOrder.indexOf(b)
        : (totals.get(b) ?? 0) - (totals.get(a) ?? 0)),
      pairs, totals,
    };
  }, [tasks, byPriority, ui]);

  const lastPage = Math.max(0, Math.ceil(targets.length / pageSize) - 1);
  const current = Math.min(page, lastPage);
  const group = targets.slice(current * pageSize, (current + 1) * pageSize);
  const combined = { ...selection, ...preview };
  const focus = combined.status && combined.target && !pairs.has(`${combined.status}/${combined.target}`)
    ? preview ?? selection : combined;
  const flows: WorkspaceFlow[] = [];
  statuses.forEach(([status], i) => group.forEach(([target], j) => {
    const key = `${status}/${target}`;
    const count = pairs.get(key);
    if (count) flows.push({
      key, status, target, count,
      color: colors[status] ?? "#7efcef",
      start: (i + .5) / statuses.length,
      end: (j + .5) / group.length,
      highlighted: matches(status, target, focus),
    });
  }));

  const text = query.trim().toLocaleLowerCase(language);
  const results = tasks.filter(task => matches(task.status, target(task), selection) && (!text ||
    [task.title, task.category, task.description, task.assigneeUserName, task.ownerUserName]
      .some(value => value?.toLocaleLowerCase(language).includes(text))));
  const clear = () => { setSelection({}); setQuery(""); setPreview(undefined); };
  const switchAxis = (priority: boolean, nextPage: number) => {
    setPage(nextPage);
    setByPriority(priority);
    setSelection({ status: selection.status });
    setPreview(undefined);
  };
  const selectPair = ({ status, target }: WorkspaceFlow) => {
    setSelection(selection.status === status && selection.target === target ? {} : { status, target });
  };
  const fallback = <svg aria-hidden="true" viewBox="0 0 100 100" preserveAspectRatio="none">
    {flows.map(flow => (
      <path key={flow.key} stroke={flow.color} strokeWidth={Math.min(8, 2 + Math.sqrt(flow.count))}
        vectorEffect="non-scaling-stroke" opacity={flow.highlighted ? .8 : .16} fill="none"
        onClick={() => selectPair(flow)}
        d={`M0,${100 * flow.start} C46,${100 * flow.start} 54,${100 * flow.end} 100,${100 * flow.end}`} />
    ))}
  </svg>;

  return (
    <>
      <div className="workspace-flow-tools">
        <div className="ws-segment">
          <button type="button" aria-pressed={!compact} onClick={() => setCompact(false)}>
            <Orbit size={16} />{ui("workspaces.overview")}
          </button>
          <button type="button" aria-pressed={compact} onClick={() => { setCompact(true); setSelection({}); }}>
            <List size={16} />{ui("subtasks.viewList")}
          </button>
        </div>
        <label className="ws-search">
          <Search size={16} />
          <input type="search" placeholder={ui("dashboard.search")} aria-label={ui("dashboard.search")}
            value={query} onChange={event => setQuery(event.target.value)} />
        </label>
        {actions}
      </div>
      {visible && !compact && (
        <section className="workspace-flow" aria-label={ui("workspaces.tasksHint")}>
          <header>
            <span>{ui("common.status")}</span>
            {focus.status && focus.target && (
              <strong>{statusLabel(focus.status)} → {group.find(([id]) => id === focus.target)?.[1]} · {pairs.get(`${focus.status}/${focus.target}`)}</strong>
            )}
            <div>
              {lastPage > 0 && <>
                <button type="button" aria-label={ui("dashboard.previous")} disabled={!current}
                  onClick={() => switchAxis(false, current - 1)}><ChevronLeft size={16} /></button>
                {current + 1} / {lastPage + 1}
                <button type="button" aria-label={ui("dashboard.next")} disabled={current === lastPage}
                  onClick={() => switchAxis(false, current + 1)}><ChevronRight size={16} /></button>
              </>}
              <button type="button" aria-pressed={!byPriority} onClick={() => switchAxis(false, 0)}>{ui("common.assignee")}</button>
              <button type="button" aria-pressed={byPriority} onClick={() => switchAxis(true, 0)}>{ui("common.priority")}</button>
            </div>
          </header>

          <div className="workspace-flow__map" style={{ minHeight: Math.max(2, statuses.length, group.length) * 46 }}>
            <div className="workspace-flow__axis">
              {statuses.map(([status, count]) => (
                <button key={status} type="button" aria-pressed={selection.status === status}
                  style={{ "--flow": colors[status] ?? "#7efcef" } as CSSProperties}
                  onMouseEnter={() => setPreview({ status })} onMouseLeave={() => setPreview(undefined)}
                  onFocus={() => setPreview({ status })} onBlur={() => setPreview(undefined)}
                  onClick={() => {
                    const keepTarget = !selection.target || pairs.has(`${status}/${selection.target}`);
                    setSelection({ status: selection.status === status ? undefined : status, target: keepTarget ? selection.target : undefined });
                  }}>
                  <i /><span>{statusLabel(status)}</span><b>{count}</b>
                </button>
              ))}
            </div>
            <div className="workspace-flow__paths" aria-hidden="true">
              {webGL ? (
                <NexusErrorBoundary fallback={fallback}>
                  <Suspense fallback={fallback}>
                    <FlowCanvas flows={flows} reduced={reduced} onSelect={selectPair} onPreview={setPreview} />
                  </Suspense>
                </NexusErrorBoundary>
              ) : fallback}
            </div>
            <div className="workspace-flow__axis">
              {group.map(([target, name]) => (
                <button key={target} type="button" title={name} aria-pressed={selection.target === target}
                  onMouseEnter={() => setPreview({ target })} onMouseLeave={() => setPreview(undefined)}
                  onFocus={() => setPreview({ target })} onBlur={() => setPreview(undefined)}
                  onClick={() => {
                    const keepStatus = !selection.status || pairs.has(`${selection.status}/${target}`);
                    setSelection({ target: selection.target === target ? undefined : target, status: keepStatus ? selection.status : undefined });
                  }}>
                  {!byPriority && <em>{name.charAt(0).toLocaleUpperCase(language)}</em>}<span>{name}</span><b>{totals.get(target)}</b>
                </button>
              ))}
            </div>
          </div>
        </section>
      )}

      <div className="workspace-flow-results">
        <strong aria-live="polite">{ui("common.tasks")} · {results.length} / {tasks.length}</strong>
        {(selection.status || selection.target || query) &&
          <button className="workspace-text-button" type="button" onClick={clear}><X size={14} />{ui("dashboard.clearFilters")}</button>}
      </div>
      {results.length ? children(results) : <div className="workspace-empty-row"><strong>{ui("dashboard.noViewMatch")}</strong></div>}
    </>
  );
}
