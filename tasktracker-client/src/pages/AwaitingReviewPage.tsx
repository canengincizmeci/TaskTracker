import { formatDate } from "../i18n/format";
import { useLocale } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useCallback, useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { getAwaitingReview } from "../api/taskService";
import { errorMessage } from "../api/errorMessage";
import type { AwaitingReviewTask } from "../types/taskSubmission";
import LoadingSpinner from "../components/LoadingSpinner";

export default function AwaitingReviewPage() {
  const ui = useUiText();
  const { language } = useLocale();
  const [tasks, setTasks] = useState<AwaitingReviewTask[]>([]);
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState("");

  const load = useCallback(async () => {
    try { setTasks(await getAwaitingReview()); setFailure(""); }
    catch (reason) { setFailure(errorMessage(reason, uiText("tasks.reviewQueueLoadFailed"))); }
    finally { setLoading(false); }
  }, []);

  useEffect(() => {
    const initial = window.setTimeout(() => { void load(); }, 0);
    const refresh = () => { void load(); };
    window.addEventListener("focus", refresh);
    return () => { window.clearTimeout(initial); window.removeEventListener("focus", refresh); };
  }, [load]);

  if (loading) return <main className="page public-page"><LoadingSpinner text={ui("tasks.loadingReviewQueue")} /></main>;
  return <main className="page public-page"><section className="utasks-content-card">
    <div className="utasks-section-header"><div><p className="eyebrow">{ui("tasks.ownerReview")}</p><h1>{ui("dashboard.awaiting")}</h1></div>
      <button type="button" className="secondary-button" onClick={() => void load()}>{ui("common.refresh")}</button></div>
    <p>{ui("tasks.reviewHint")}</p>
    {failure && <p role="alert" className="error-message">{failure}</p>}
    {!failure && tasks.length === 0 && <div className="utasks-empty"><h2>{ui("dashboard.noneWaiting")}</h2>
      <p>{ui("tasks.reviewEmpty")}</p></div>}
    <section className="utasks-grid">{tasks.map((task) => <article className="utasks-card" key={task.taskId}>
      <div className="utasks-card__top"><span className="utasks-pill">{task.latestRevisionNumber ? `Revision ${task.latestRevisionNumber}` : "Legacy state"}</span>
        <span>{task.submittedAt ? formatDate(task.submittedAt, { dateStyle: "medium", timeStyle: "short" }, language) : "No valid submission"}</span></div>
      <h2>{task.title}</h2><p>{ui("tasks.assigneeLabel")} {task.assigneeUserName ?? ui("tasks.optionUnassigned")}</p>
      <div className="utasks-card__meta"><span>{task.dueDate ? ui("common.due") + " " + formatDate(task.dueDate, { dateStyle: "medium" }, language) : ui("tasks.noDeadline")}</span></div>
      <div className="utasks-card__footer"><Link className="primary-button" to={`/tasks/task-detail/${task.taskId}`}>{ui("common.openTask")}</Link></div>
    </article>)}</section>
  </section></main>;
}
