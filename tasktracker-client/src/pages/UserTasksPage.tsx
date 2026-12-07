import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useRef, useState } from "react";
import { Link, useLocation, useNavigate } from "react-router-dom";
import toast from "react-hot-toast";

import type { Task } from "../types/task";
import { getUserTasks } from "../api/taskService";
import { taskPriorityLabel, useTaskStatusLabel } from "../utils/taskDisplay";

type LocationState = {
  successMessage?: string;
};

function UserTasksPage() {
  const ui = useUiText();
  const taskStatusLabel = useTaskStatusLabel();
  const navigate = useNavigate();
  const location = useLocation();

  const hasShownSuccessToast = useRef(false);

  const [tasks, setTasks] = useState<Task[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    const state = location.state as LocationState | null;

    if (state?.successMessage && !hasShownSuccessToast.current) {
      hasShownSuccessToast.current = true;
      toast.success(state.successMessage);

      navigate(location.pathname, {
        replace: true,
        state: null,
      });
    }
  }, [location, navigate]);

  useEffect(() => {
    const loadTasks = async () => {
      try {
        setLoading(true);
        setError("");

        const data = await getUserTasks();
        setTasks(data);
      } catch {
        setError(uiText("feedback.tasksLoad"));
        toast.error(uiText("feedback.tasksLoad"));
      } finally {
        setLoading(false);
      }
    };

    loadTasks();
  }, []);

  return (
    <main className="utasks-page">
      <section className="utasks-hero">
        <div className="utasks-hero__content">
          <p className="utasks-hero__eyebrow">{ui("common.workspace")}</p>

            <h1>{ui("tasks.ownedTasks")}</h1>

          <p>{ui("tasks.ownedHint")}          </p>
        </div>

        <div className="utasks-hero__panel">
          <span>{ui("tasks.total")}</span>
          <strong>{tasks.length}</strong>

          <button
            className="utasks-create-button"
            onClick={() => navigate("/tasks/create-task")}
            type="button"
          >{ui("common.createTask")}          </button>
        </div>
      </section>

      <section className="utasks-content-card">
        <div className="utasks-section-header">
          <div>
            <p className="utasks-section-header__label">{ui("tasks.taskList")}</p>
            <h2>{ui("tasks.activeWorkspace")}</h2>
          </div>

          <span>{tasks.length} task</span>
        </div>

        {loading && (
          <div className="utasks-state" role="status">
            <div className="utasks-spinner" aria-hidden="true" />
            <span>{ui("tasks.loading")}</span>
          </div>
        )}

        {error && (
          <div className="utasks-state utasks-state--error" role="alert">{error}</div>
        )}

        {!loading && !error && tasks.length === 0 && (
          <div className="utasks-empty">
            <div className="utasks-empty__icon">✓</div>

            <h2>{ui("tasks.noTasks")}</h2>

            <p>{ui("tasks.noOwnedYet")}            </p>

            <button
              className="utasks-create-button"
              onClick={() => navigate("/tasks/create-task")}
              type="button"
            >{ui("tasks.first")}            </button>
          </div>
        )}

        {!loading && !error && tasks.length > 0 && (
          <section className="utasks-grid">
            {tasks.map((task) => (
              <Link
                key={task.id}
                className="utasks-card utasks-card--link"
                to={`/tasks/task-detail/${task.id}`}
              >
                <div className="utasks-card__top">
                  <span className="utasks-pill utasks-pill--priority">
                    {taskPriorityLabel(task.priority, ui)}
                  </span>

                  <span className="utasks-pill utasks-pill--status">
                    {taskStatusLabel(task.status)}
                  </span>
                </div>

                <h2>{task.title}</h2>

                <p>{task.description}</p>

                <div className="utasks-card__meta">
                  <span>{task.category}</span>

                  {task.dueDate && <span>{task.dueDate}</span>}
                </div>

                <div className="utasks-card__footer">
                  <span className="utasks-detail-button">{ui("common.moreDetails")}                  </span>
                </div>
              </Link>
            ))}
          </section>
        )}
      </section>
    </main>
  );
}

export default UserTasksPage;
