import { formatDate } from "../i18n/format";
import { useLocale } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { getAssignedTasks } from "../api/taskService";
import { errorMessage } from "../api/errorMessage";
import type { Task } from "../types/task";
import LoadingSpinner from "../components/LoadingSpinner";
import { taskPriorityLabel, useTaskStatusLabel } from "../utils/taskDisplay";

export default function AssignedTasksPage() {
  const ui = useUiText();
  const { language } = useLocale();
  const taskStatusLabel = useTaskStatusLabel();
  const [tasks, setTasks] = useState<Task[]>([]);
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState("");
  useEffect(() => {
    let active = true;
    getAssignedTasks().then((items) => { if (active) setTasks(items); })
      .catch((reason: unknown) => { if (active) setFailure(errorMessage(reason, uiText("tasks.assignedLoadFailed"))); })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, []);
  if (loading) return <main className="page public-page"><LoadingSpinner text={ui("tasks.loadingAssigned")} /></main>;
  return <main className="page public-page"><section className="utasks-content-card">
    <div className="utasks-section-header"><div><p className="eyebrow">{ui("tasks.responsibilityHeading")}</p><h1>{ui("dashboard.assigned")}</h1></div>
      <Link className="secondary-button" to="/tasks/user-tasks">{ui("dashboard.ownedTasks")}</Link></div>
    <p>{ui("tasks.assignedHint")}</p>
    {failure && <p role="alert" className="error-message">{failure}</p>}
    {!failure && tasks.length === 0 && <div className="utasks-empty"><h2>{ui("dashboard.noAssigned")}</h2>
      <p>{ui("tasks.assignedEmpty")}</p></div>}
    <section className="utasks-grid">{tasks.map((task) => <article className="utasks-card" key={task.id}>
      <div className="utasks-card__top"><span className="utasks-pill">{taskPriorityLabel(task.priority, ui)}</span><span>{taskStatusLabel(task.status)}</span></div>
      <h2>{task.title}</h2><p>{ui("tasks.ownerLabel")} {task.ownerUserName}</p>
      <div className="utasks-card__meta"><span>{task.category}</span>
        <span>{task.dueDate ? ui("common.due") + " " + formatDate(task.dueDate, { dateStyle: "medium" }, language) : ui("tasks.noDeadline")}</span></div>
      <Link className="primary-button" to={`/tasks/task-detail/${task.id}`}>{ui("common.openTask")}</Link>
    </article>)}</section>
  </section></main>;
}
