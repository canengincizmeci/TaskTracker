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
import { subTaskLink } from "../utils/subTaskWorkflow";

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

export default function DashboardWorkItem({ task }: { task: WorkTaskListItem }) {
  const ui = useUiText();
  const { language } = useLocale();
  const taskStatusLabel = useTaskStatusLabel();
  const due = duePresentation(task.dueDate, task.status, language);
  const subtask = task.subTaskId != null;
  const detailPath =
    task.subTaskId == null
      ? `/tasks/task-detail/${task.taskId}`
      : subTaskLink(task.taskId, task.subTaskId, task.nextAction === "Review" ? task.latestSubmissionId : null);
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

  return (
    <article
      className={`dashboard-work-item dashboard-work-item--${due.state}${subtask ? " dashboard-work-item--subtask" : ""}`}
    >
      <span
        className={`dashboard-work-item__signal dashboard-work-item__signal--${task.status.toLowerCase()}`}
        aria-hidden="true"
      />
      <div className="dashboard-work-item__body">
        <div className="dashboard-work-item__title-row">
          <span className="dashboard-work-item__folio">
            #{task.taskId}{subtask ? `.${task.subTaskId}` : ""}
          </span>
          <h3>
            <Link to={detailPath}>{task.title}</Link>
          </h3>
          <span className={`dashboard-work-item__priority dashboard-work-item__priority--${task.priority.toLowerCase()}`}>
            <span aria-hidden="true" />
            {ui(`priority.${task.priority}`)}
          </span>
        </div>
        {task.description && <p>{task.description}</p>}
        <div className="dashboard-work-item__context">
          <span className="dashboard-work-item__category">
            {subtask ? translate(language, "dashboard", "subtaskOf", { title: task.parentTitle ?? "" }) : task.category}
          </span>
          <span>{relationships.join(" · ") || ui("dashboard.available")}</span>
          <span>{task.assigneeUserName ?? task.ownerUserName}</span>
        </div>
      </div>
      <div className="dashboard-work-item__state">
        <span className={`dashboard-work-badge dashboard-work-badge--${task.status.toLowerCase()}`}>
          {taskStatusLabel(task.status)}
        </span>
        <span className={`dashboard-work-item__due dashboard-work-item__due--${due.state}`}>
          {due.label}
        </span>
      </div>
      <Link
        className="dashboard-work-item__action"
        to={detailPath}
        aria-label={`${action}: ${task.title}`}
      >
        <span>{action}</span>
        <span aria-hidden="true">→</span>
      </Link>
    </article>
  );
}
