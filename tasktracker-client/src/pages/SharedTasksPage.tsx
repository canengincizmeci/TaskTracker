import { useLocale } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { useUiText } from "../i18n/uiText";
import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import axiosClient from "../api/axiosClient";
import LoadingSpinner from "../components/LoadingSpinner";

import { permissionText, type TaskPermission } from "../types/taskPermission";
import { errorMessage as getErrorMessage } from "../api/errorMessage";
import { taskPriorityLabel, useTaskStatusLabel } from "../utils/taskDisplay";

type SharedTask = {
  taskId: number;
  title: string;
  category: string;
  priority?: string;
  status?: string;
  dueDate?: string | null;
  ownerUserName: string;
  assigneeUserName?: string | null;
  permission: TaskPermission | null;
  sharedAt?: string | null;
};

function SharedTasksPage() {
  const ui = useUiText();
  const taskStatusLabel = useTaskStatusLabel();
  const { language } = useLocale();
  const [sharedTasks, setSharedTasks] = useState<SharedTask[]>([]);
  const [loading, setLoading] = useState(true);
  const [errorMessage, setErrorMessage] = useState("");

  useEffect(() => {
    const loadSharedTasks = async () => {
      try {
        setLoading(true);
        setErrorMessage("");

        const response = await axiosClient.get<SharedTask[]>(
          "/TaskShare/user-shared-tasks"
        );

        setSharedTasks(response.data);
      } catch (error: unknown) {
        setErrorMessage(getErrorMessage(error, "Could not load shared tasks."));
      } finally {
        setLoading(false);
      }
    };

    loadSharedTasks();
  }, []);

  if (loading) {
    return (
      <main className="page public-page">
        <LoadingSpinner text={ui("tasks.loadingShared")} />
      </main>
    );
  }

  return (
    <main className="page public-page">
      <section className="task-detail-layout">
        <div className="task-detail-main">
          <div className="task-detail-header">
            <div>
              <p className="eyebrow">{ui("tasks.collaborationHeading")}</p>
              <h1>{ui("tasks.sharedWithMe")}</h1>
            </div>

            <div className="task-detail-actions">
              <Link to="/tasks/user-tasks" className="secondary-button">{ui("tasks.myTasks")}              </Link>

              <Link to="/tasks/invitations" className="primary-button">{ui("common.genericInvites")}              </Link>
            </div>
          </div>

          <p className="task-detail-description">{ui("tasks.sharedHint")}          </p>

          {errorMessage && <p className="error-message">{errorMessage}</p>}

          <section className="task-detail-section">
            <div className="task-section-header">
              <div>
                <p className="eyebrow">{ui("tasks.tasksHeading")}</p>
                <h2>{ui("tasks.sharedTasksHeading")}</h2>
              </div>
            </div>

            {!errorMessage && sharedTasks.length === 0 ? (
              <div className="activity-timeline">
                <div className="timeline-item">
                  <strong>{ui("tasks.noSharedYet")}</strong>
                  <span>{ui("tasks.sharedEmptyHint")}                  </span>
                </div>
              </div>
            ) : (
              <div className="task-list">
                {sharedTasks.map((task) => (
                  <article key={task.taskId} className="task-card">
                    <div className="task-card-header">
                      <div>
                        <p className="eyebrow">{ui("tasks.sharedHeading")}</p>
                        <h2>{task.title}</h2>
                      </div>

                      <span className="task-category">
                        {permissionText(task.permission)}
                      </span>
                    </div>

                    <div className="task-card-meta">
                      {task.category && <span>{task.category}</span>}
                      {task.priority && <span>{taskPriorityLabel(task.priority, ui)}</span>}
                      {task.status && <span>{taskStatusLabel(task.status)}</span>}
                      <span>{ui("tasks.ownerLabel")} {task.ownerUserName}</span>
                      <span>{ui("tasks.assigneeLabel")} {task.assigneeUserName ?? ui("tasks.optionUnassigned")}</span>
                      {task.dueDate && <span>{ui("common.due")} {formatDate(task.dueDate, { dateStyle: "medium" }, language)}</span>}
                    </div>

                    {task.sharedAt && (
                      <p className="task-card-description">{ui("tasks.sharedAt")}{" "}
                        {formatDate(task.sharedAt, { dateStyle: "medium" }, language)}
                      </p>
                    )}

                    <div className="task-card-actions">
                      <Link
                        to={`/tasks/task-detail/${task.taskId}`}
                        className="secondary-button"
                      >{ui("common.detailsTitle")}                      </Link>
                    </div>
                  </article>
                ))}
              </div>
            )}
          </section>
        </div>

        <aside className="task-detail-sidebar">
          <div className="task-sidebar-card">
            <div className="task-sidebar-header">
              <p className="eyebrow">{ui("tasks.quickAccess")}</p>
              <h2>{ui("tasks.workspaceLinks")}</h2>
            </div>

            <div className="task-sidebar-links">
              <Link to="/tasks/user-tasks">{ui("tasks.myTasks")}</Link>
              <Link to="/tasks/invitations">{ui("common.genericInvites")}</Link>
              <Link to="/notifications">{ui("inbox.notifications")}</Link>
              <Link to="/profile">{ui("account.profile")}</Link>
            </div>
          </div>
        </aside>
      </section>
    </main>
  );
}

export default SharedTasksPage;
