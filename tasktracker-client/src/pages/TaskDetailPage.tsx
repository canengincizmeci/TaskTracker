import { useUiText, type UiKey } from "../i18n/uiText";
import { useCallback, useEffect, useRef, useState } from "react";
import { isAxiosError } from "axios";
import { Link, useLocation, useParams } from "react-router-dom";
import { getTaskById } from "../api/taskService";
import { errorMessage } from "../api/errorMessage";
import LoadingSpinner from "../components/LoadingSpinner";
import TaskWorkspace from "../components/TaskWorkspace";
import { useTaskFocus } from "../components/focusSession";
import { getWorkspaceView } from "../utils/taskWorkspaceViews";
import TaskCollaborationPanel from "../components/TaskCollaborationPanel";
import { useAuth } from "../context/AuthContext";
import type { Task } from "../types/task";

type Failure = { title: UiKey; message: UiKey; retry?: boolean };

function loadFailure(error: unknown): Failure {
  const status = isAxiosError(error) ? error.response?.status : undefined;
  const message = errorMessage(error, "");
  if (status === 401 || status === 403 || (status === 400 && ["Yetkiniz Yok", "You do not have permission to perform this action.", "Bu işlemi yapma yetkiniz yok."].includes(message))) {
    return { title: "tasks.unavailable", message: "tasks.noAccess" };
  }
  if (status === 404 || (status === 400 && ["Veri bulunamadı", "The requested record was not found.", "İstenen kayıt bulunamadı."].includes(message))) {
    return { title: "tasks.notFound", message: "tasks.mayBeRemoved" };
  }
  return { title: "tasks.loadFailed", message: "tasks.checkConnection", retry: true };
}

function TaskRoute({ id }: { id: number }) {
  const ui = useUiText();
  const clearUnavailable = useTaskFocus()?.clearUnavailable;
  const location = useLocation();
  const [task, setTask] = useState<Task | null>(null);
  const [failure, setFailure] = useState<Failure | null>(null);
  const latest = useRef<Task | null>(null);
  const generation = useRef(0);
  const request = useRef(0);
  const refreshTask = useCallback(async () => {
    const scope = generation.current;
    const seq = ++request.current;
    try {
      const data = await getTaskById(id);
      if (scope !== generation.current) return undefined;
      if (latest.current && (latest.current.version > data.version ||
          (latest.current.version === data.version && seq < request.current))) return latest.current.version;
      latest.current = data;
      setTask(data);
      setFailure(null);
      return data.version;
    } catch (reason) {
      if (scope !== generation.current || seq !== request.current) return undefined;
      const problem = loadFailure(reason);
      if (!problem.retry) {
        generation.current++;
        latest.current = null;
        clearUnavailable?.(id);
        setTask(null);
      }
      setFailure(problem);
      throw reason;
    }
  }, [id, clearUnavailable]);

  useEffect(() => {
    if (typeof window !== "undefined" && typeof window.scrollTo === "function") {
      try {
        window.scrollTo({ top: 0, behavior: "instant" as ScrollBehavior });
      } catch {
        window.scrollTo(0, 0);
      }
    }
    const scope = ++generation.current;
    const start = window.setTimeout(() => { void refreshTask().catch(() => undefined); }, 0);
    return () => { window.clearTimeout(start); generation.current = scope + 1; };
  }, [refreshTask]);

  const revoked = useCallback(() => {
    generation.current++;
    latest.current = null;
    clearUnavailable?.(id);
    setTask(null);
    setFailure({ title: "tasks.accessRemoved", message: "tasks.accessRemovedDetail" });
  }, [id, clearUnavailable]);

  if (!task) return <main className="task-detail-page tw-state">
    {failure ? <section role="alert"><h1>{ui(failure.title)}</h1><p>{ui(failure.message)}</p>
      <div className="tw-state-actions">{failure.retry && <button type="button" className="tw-control"
        onClick={() => { setFailure(null); void refreshTask().catch(() => undefined); }}>{ui("common.tryAgain")}</button>}
        <Link to="/dashboard">{ui("tasks.back")}</Link></div></section> : <LoadingSpinner text={ui("tasks.loadingOne")} />}
  </main>;

  const view = getWorkspaceView(location, Boolean(task.canViewParticipants));
  return <TaskCollaborationPanel task={task} view={view} onTaskChanged={refreshTask} onAccessRevoked={revoked}>
    <TaskWorkspace task={task} view={view} refreshTask={refreshTask} refreshFailed={Boolean(failure)} />
  </TaskCollaborationPanel>;
}

export default function TaskDetailPage() {
  const ui = useUiText();
  const { taskId } = useParams();
  const { token } = useAuth();
  const id = Number(taskId);
  if (!Number.isSafeInteger(id) || id <= 0) return <main className="task-detail-page tw-state">
    <section><h1>{ui("tasks.notFound")}</h1><p>{ui("tasks.badAddress")}</p><Link to="/dashboard">{ui("tasks.back")}</Link></section>
  </main>;
  return <TaskRoute key={`${taskId}:${token}`} id={id} />;
}
