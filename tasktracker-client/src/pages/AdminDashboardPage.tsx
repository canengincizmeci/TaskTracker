import { formatDate } from "../i18n/format";
import { useLocale } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { getAllTasks } from "../api/taskService";
import { errorMessage as getErrorMessage } from "../api/errorMessage";
import type { Task } from "../types/task";
import LoadingSpinner from "../components/LoadingSpinner";
import AdminAnalyticsPanel from "../components/analytics/AdminAnalyticsPanel";
import { taskPriorityLabel, useTaskStatusLabel } from "../utils/taskDisplay";
import { useAuth } from "../context/AuthContext";
import "../styles/admin-analytics.css";


function AdminDashboardPage() {
  const ui = useUiText();
  const { language } = useLocale();
  const { logout } = useAuth();
  const taskStatusLabel = useTaskStatusLabel();
  const navigate = useNavigate();
  const [tasks, setTasks] = useState<Task[]>([]);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [hasData, setHasData] = useState(false);
  const [error, setError] = useState("");

  const loadTasks = async (refresh = false) => {
    try {
      if (refresh) setRefreshing(true);
      setError("");
      const taskList = await getAllTasks();
      setTasks(taskList);
      setHasData(true);
    } catch (reason: unknown) {
      setError(getErrorMessage(reason, uiText("feedback.tasksLoad")));
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  };

  useEffect(() => {
    const request = window.setTimeout(() => { void loadTasks(); }, 0);
    return () => window.clearTimeout(request);
  }, []);

  const openCount = tasks.filter((task) => task.status !== "Completed" && task.status !== "Cancelled").length;
  const completedCount = tasks.filter((task) => task.status === "Completed").length;
  const highPriorityCount = tasks.filter((task) => task.priority === "High" || task.priority === "Critical").length;
  const pendingCount = tasks.filter((task) => task.status === "Pending").length;

  const handleLogout = async () => {
    await logout();
    navigate("/login", { replace: true });
  };

  if (loading) {
    return <main className="page public-page admin-dashboard-page"><LoadingSpinner text={ui("admin.loadingDashboard")} /></main>;
  }

  return (
    <main className="page public-page admin-dashboard-page">
      <div className="admin-dashboard-shell">
        <header className="admin-topbar">
          <div>
            <p className="eyebrow">{ui("admin.heading")}</p>
            <h1>{ui("admin.inventory")}</h1>
            <p>{ui("admin.intro")}</p>
          </div>
          <div className="admin-topbar-actions">
            <button className="secondary-button" onClick={() => void loadTasks(true)} disabled={refreshing} type="button">
              {refreshing ? ui("workspaceFeedback.refreshingAdmin") : ui("workspaceFeedback.refreshAdmin")}
            </button>
            <button className="secondary-button" onClick={handleLogout} type="button">{ui("account.logout")}</button>
          </div>
        </header>

        {hasData && <section className="admin-metrics-grid" aria-label={ui("admin.summary")}>
          <div className="admin-metric-card"><span>{ui("admin.total")}</span><strong>{tasks.length}</strong></div>
          <div className="admin-metric-card"><span>{ui("common.open")}</span><strong>{openCount}</strong></div>
          <div className="admin-metric-card"><span>{ui("common.notStarted")}</span><strong>{pendingCount}</strong></div>
          <div className="admin-metric-card"><span>{ui("admin.priority")}</span><strong>{highPriorityCount}</strong></div>
          <div className="admin-metric-card"><span>{ui("common.completed")}</span><strong>{completedCount}</strong></div>
        </section>}

        {hasData && <p className="admin-scope-note">{ui("admin.inventoryHint")}        </p>}

        {error && <div className="admin-error-box" role="alert">
          <span>{error}</span>
          <button className="secondary-button" type="button" onClick={() => void loadTasks(true)} disabled={refreshing}>{ui("common.tryAgain")}</button>
        </div>}

        {hasData && <section className="admin-full-list-card" aria-labelledby="admin-task-list-title">
          <div className="admin-list-header">
            <div><p className="eyebrow">{ui("admin.activeRecords")}</p><h2 id="admin-task-list-title">{ui("admin.all")}</h2></div>
            <span>{tasks.length} {tasks.length === 1 ? "record" : "records"}</span>
          </div>

          {tasks.length === 0 ? <div className="admin-empty-state">
            <strong>{ui("admin.noActive")}</strong><span>{ui("admin.emptyHint")}</span>
          </div> : <div className="admin-task-table" role="table" aria-label={ui("admin.active")}>
            <div className="admin-task-table__header" role="row">
              <span role="columnheader">{ui("tasks.task")}</span><span role="columnheader">{ui("common.state")}</span>
              <span role="columnheader">{ui("common.priority")}</span><span role="columnheader">{ui("common.due")}</span>
            </div>
            {tasks.map((task) => <article className="admin-task-row" role="row" key={task.id}>
              <div className="admin-task-row__identity" role="cell">
                <span>#{task.id} · {task.category}</span><strong>{task.title}</strong>
              </div>
              <div className="admin-task-row__metric" role="cell"><span className="admin-mobile-label">{ui("common.state")}</span>
                <span className={`admin-status admin-status--${task.status.toLowerCase().replaceAll(" ", "-")}`}>
                {taskStatusLabel(task.status)}</span></div>
              <div className="admin-task-row__metric" role="cell"><span className="admin-mobile-label">{ui("common.priority")}</span>
                <span className={`priority-pill priority-${task.priority.toLowerCase()}`}>{taskPriorityLabel(task.priority, ui)}</span></div>
              <div className="admin-task-row__metric" role="cell"><span className="admin-mobile-label">{ui("common.due")}</span>
                <time dateTime={task.dueDate ?? undefined}>{task.dueDate ? formatDate(task.dueDate, { dateStyle: "medium" }, language) : ui("tasks.noDeadline")}</time></div>
            </article>)}
          </div>}
        </section>}

        <AdminAnalyticsPanel />
      </div>
    </main>
  );
}

export default AdminDashboardPage;
