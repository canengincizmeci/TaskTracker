import { ArrowUpRight, CalendarDays, Circle, CircleCheck, CircleDashed, CircleSlash, CircleDot, CornerDownRight, Flag, Orbit, Scan, ListPlus } from "lucide-react";
import { stepColor } from "../features/nexus-3d/engine/tracePlan";
import { useTaskFocus } from "./focusSession";
import { translate, useLocale } from "../i18n/localeContext";
import { useUiText, uiText, type UiKey } from "../i18n/uiText";
import { formatDate } from "../i18n/format";
import type { Language } from "../i18n/language";
import { Link } from "react-router-dom";
import type {
  WorkTaskListItem,
  WorkTaskNextAction,
  WorkTaskStatus,
} from "../types/workDashboard";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import { focusTitle, workItemId, workItemPath } from "../features/task-universe/types";

const actionLabels: Record<WorkTaskNextAction, UiKey> = {
  Start: "dashboard.startTask",
  Submit: "dashboard.submitWork",
  Revise: "dashboard.reviseWork",
  Review: "dashboard.reviewWork",
  View: "dashboard.openTask",
};

function parseDateOnly(value: string) {
  const [year, month, day] = value.split("-").map(Number);
  return new Date(year, month - 1, day);
}

function startOfToday() {
  const today = new Date();
  return new Date(today.getFullYear(), today.getMonth(), today.getDate());
}

function duePresentation(value: string | null, status: WorkTaskStatus, language: Language) {
  if (!value) return { label: uiText("work.dateNone", language), state: "none" };

  const due = parseDateOnly(value);
  const today = startOfToday();
  const daysAway = Math.round((due.getTime() - today.getTime()) / 86_400_000);
  const terminal = status === "Completed" || status === "Cancelled";
  const date = formatDate(value, { dateStyle: "medium" }, language);

  if (!terminal && daysAway < 0) return { label: translate(language, "dashboard", "overdueDate", { date }), state: "overdue" };
  if (!terminal && daysAway === 0) return { label: uiText("dashboard.dueToday", language), state: "today" };
  if (!terminal && daysAway > 0 && daysAway <= 7) return { label: translate(language, "dashboard", "soonDate", { date }), state: "soon" };
  return { label: translate(language, "dashboard", "dueDate", { date }), state: "future" };
}

const symbols = { Pending:CircleDashed, InProgress:CircleDot, InReview:Circle, Completed:CircleCheck, Cancelled:CircleSlash };
export default function DashboardWorkItem({task,selected,related,locate}: {
  task: WorkTaskListItem; selected?: boolean; related?: boolean; locate?: (id: string) => void;
}) {
  const focus = useTaskFocus();
  const Symbol = symbols[task.status] ?? Circle;
  const person = task.assigneeUserName || task.ownerUserName;
  const initials = person?.trim().split(/\s+/).slice(0,2).map(s => Array.from(s)[0]).join("").toUpperCase();
  const ui = useUiText();
  const { language } = useLocale();
  const taskStatusLabel = useTaskStatusLabel();
  const due = duePresentation(task.dueDate, task.status, language);
  const subtask = task.subTaskId != null;
  const detailPath = workItemPath(task);
  const slot = focus?.plan?.findIndex(b=>b.path===detailPath) ?? -1;
  const planLabel = ui(slot<0 ? "horizon.add" : "horizon.remove");
  const id = workItemId(task);
  const action =
    subtask && task.nextAction === "Start"
      ? ui("dashboard.startSubtask")
      : subtask && task.nextAction === "View"
        ? ui("dashboard.openSubtask")
        : ui(actionLabels[task.nextAction]);
  const relationships = [
    task.isOwned ? ui("work.scopeOwned") : null,
    task.isAssigned ? ui("dashboard.assignedToYou") : null,
    task.isShared ? ui("work.scopeShared") : null,
  ].filter((relationship): relationship is string => relationship !== null);

  const shortDate = task.dueDate ? formatDate(task.dueDate, {month:"short",day:"numeric"},language) : null;
  return (
    <article className="dashboard-work-item" data-status={task.status} data-selected={selected}
      data-work-item={id} data-related={related} onClick={e => {
        if (!(e.target as HTMLElement).closest("button,a") && !window.getSelection()?.toString()) locate?.(id);
      }}>
      <button type="button" className="work-locate" aria-label={ui("atlas.select")+" · "+task.title}
        title={ui("atlas.select")} aria-pressed={selected} onClick={() => locate?.(id)}>
        <Symbol size={18}/><Orbit size={18}/>
      </button>
      <div className="work-title">
        <h3>
          {subtask && <CornerDownRight size={14}/>}
          <Link to={detailPath} title={task.title}>{task.title}</Link>
        </h3>
        <small title={task.description}>
          <span>#{task.taskId}{subtask ? `.${task.subTaskId}` : ""}</span>
          {subtask
            ? translate(language, "dashboard", "subtaskOf", {title: task.parentTitle ?? ""})
            : [task.category, ...relationships].filter(Boolean).join(" · ")}
        </small>
      </div>
      <span className="work-state" title={taskStatusLabel(task.status)}>
        <i/>{task.status === "InReview" ? ui("atlas.review") : taskStatusLabel(task.status)}
      </span>
      <span className="work-priority" data-priority={task.priority}><Flag size={14}/>{ui(`priority.${task.priority}`)}</span>
      <span className="work-date" data-due={due.state} title={due.label} aria-label={due.label}>
        <CalendarDays size={14}/>{due.state === "today" ? ui("work.dateToday") : shortDate || "—"}
      </span>
      <span className="work-person" title={[person, ...relationships].join(" · ")} aria-label={person}>{initials}</span>
      {focus && <div className="work-timing">
        <button type="button" className="work-focus" aria-pressed={focus.target?.path===detailPath}
          aria-label={ui("atlas.focus")+" · "+task.title} title={ui("atlas.focus")}
          onClick={() => focus.choose({path:detailPath,title:focusTitle(task)})}><Scan size={16}/></button>
        <button type="button" className="work-queue" aria-pressed={slot>=0}
          aria-label={planLabel+" · "+task.title} title={planLabel}
          onClick={()=>focus.togglePlan({path:detailPath,title:focusTitle(task)})}>
          {slot<0 ? <ListPlus size={16}/> : <b style={{background:stepColor(slot)}}>{slot+1}</b>}
        </button>
      </div>}
      <Link className="work-action" to={detailPath} title={action} aria-label={action+": "+task.title}>
        <span>{action}</span><ArrowUpRight size={16}/>
      </Link>
    </article>
  );
}
