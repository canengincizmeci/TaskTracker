import { formatDate } from "../i18n/format";
import { useLocale } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { lazy, Suspense, useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { ArrowUpRight, CalendarDays, Plus, Tag, UserRound } from "lucide-react";
import { createWorkspaceTask, getWorkspaceTasks } from "../api/workspaceService";
import { errorMessage } from "../api/errorMessage";
import LoadingSpinner from "./LoadingSpinner";
import TaskCreationForm from "./TaskCreationForm";
import NexusWorkspaceStage from "../features/nexus-3d/NexusWorkspaceStage";
import type { Task } from "../types/task";
import {
  createEmptyTaskCreationValue,
  type TaskCreationFormValue,
} from "../types/taskCreationForm";
import type { WorkspaceDetail, WorkspaceTaskCreateRequest } from "../types/workspace";
import { taskPriorityLabel, useTaskStatusLabel } from "../utils/taskDisplay";
import "../styles/workspace-relay.css";

const WorkspaceRelay = lazy(()=>import("./WorkspaceRelay"));

export default function WorkspaceTasksSection({ workspace, visible, relay, person }: {
  workspace: WorkspaceDetail; visible: boolean; relay?: boolean; person?: number;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const taskStatusLabel = useTaskStatusLabel();
  const canCreate = workspace.currentUserRole === "Owner" || workspace.currentUserRole === "Admin";
  const [tasks, setTasks] = useState<Task[]>([]);
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState("");
  const requestId = useRef(0);
  const routeVersion = useRef(0);
  const currentWorkspaceId = useRef(workspace.id);

  const [formOpen, setFormOpen] = useState(false);
  const [draft, setDraft] = useState<TaskCreationFormValue>(createEmptyTaskCreationValue);
  const [creating, setCreating] = useState(false);
  const [createFailure, setCreateFailure] = useState("");
  const [createNotice, setCreateNotice] = useState("");
  const createInProgress = useRef(false);

  useLayoutEffect(() => {
    if (currentWorkspaceId.current === workspace.id) return;
    currentWorkspaceId.current = workspace.id;
    routeVersion.current++;
    requestId.current++;
  }, [workspace.id]);

  const invalidateRequests = useCallback(() => {
    requestId.current++;
    routeVersion.current++;
  }, []);

  const loadTasks = useCallback(async (initial = true) => {
    const requestedWorkspaceId = workspace.id;
    const route = routeVersion.current;
    const isCurrentWorkspace = () => currentWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;
    if (!isCurrentWorkspace()) return false;
    const currentRequest = ++requestId.current;
    const isCurrent = () => isCurrentWorkspace() && currentRequest === requestId.current;
    if (initial && isCurrent()) setLoading(true);
    setFailure("");

    try {
      const data = await getWorkspaceTasks(requestedWorkspaceId);
      if (isCurrent()) setTasks(data);
      return isCurrent();
    } catch (reason: unknown) {
      if (isCurrent()) {
        setFailure(errorMessage(reason, uiText("feedback.workspaceTaskLoad")));
      }
      return false;
    } finally {
      if (initial && isCurrent()) setLoading(false);
    }
  }, [workspace.id]);

  useEffect(() => {
    const request = window.setTimeout(() => {
      void loadTasks();
    }, 0);

    return () => {
      window.clearTimeout(request);
      invalidateRequests();
    };
  }, [invalidateRequests, loadTasks]);

  const handleSubmit = async (value: TaskCreationFormValue) => {
    if (createInProgress.current) return;
    const requestedWorkspaceId = workspace.id;
    const route = routeVersion.current;
    const isCurrent = () => currentWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;

    const request: WorkspaceTaskCreateRequest = {
      title: value.title,
      description: value.description,
      category: value.category,
      priority: value.priority,
      dueDate: value.dueDate,
      mlConsentGranted: value.mlConsentGranted,
      assigneeUserId: value.assigneeUserId,
    };

    createInProgress.current = true;
    setCreating(true);
    setCreateFailure("");
    setCreateNotice("");

    try {
      await createWorkspaceTask(requestedWorkspaceId, request);
      if (!isCurrent()) return;
      setDraft(createEmptyTaskCreationValue());
      setFormOpen(false);
      const refreshed = await loadTasks(false);
      if (!isCurrent()) return;
      setCreateNotice(refreshed ? ui("feedback.taskCreate") : `${ui("feedback.taskCreate")} ${ui("feedback.workspaceTaskLoad")}`);
    } catch (reason: unknown) {
      if (isCurrent()) setCreateFailure(errorMessage(reason, uiText("feedback.workspaceTaskCreate")));
    } finally {
      if (isCurrent()) {
        createInProgress.current = false;
        setCreating(false);
      }
    }
  };

  const createButton = canCreate && !formOpen && (
    <button className="primary-button" onClick={() => {
      setFormOpen(true);
      setCreateFailure("");
      setCreateNotice("");
    }} type="button"><Plus size={16} />{ui("common.createTask")}</button>
  );

  return (
    <>
    {relay && <section id="workspace-relay" aria-label={language==="tr"?"İş akışı":"Team relay"}>
      {loading ? <LoadingSpinner text={ui("workspace.loadingTasks")} /> : failure ?
        <div className="workspace-compact-state workspace-state--error" role="alert">
          <p>{failure}</p>
          <button className="secondary-button" onClick={()=>void loadTasks()} type="button">{ui("common.tryAgain")}</button>
        </div> : <Suspense fallback={<LoadingSpinner text={ui("workspace.loadingTasks")} />}>
          <WorkspaceRelay key={person} tasks={tasks} members={workspace.members} person={person} />
        </Suspense>}
    </section>}
    <section id="workspace-tasks" className="workspace-product-section workspace-tasks" hidden={!visible}
      aria-label={ui("common.tasks")}>
      {(loading || failure || !tasks.length) && createButton}

      {canCreate && formOpen && (
        <TaskCreationForm
          idPrefix={`workspace-${workspace.id}-task`}
          value={draft}
          onChange={(value) => {
            setDraft(value);
            if (createFailure) setCreateFailure("");
            if (createNotice) setCreateNotice("");
          }}
          onSubmit={handleSubmit}
          onCancel={() => {
            if (!creating) {
              setFormOpen(false);
              setCreateFailure("");
            }
          }}
          submitting={creating}
          error={createFailure}
          onClearError={() => setCreateFailure("")}
          assignees={workspace.members.map((member) => ({
            id: member.userId,
            label: `${member.userName} · ${ui(`workspaceFeedback.role${member.role}`)}`,
          }))}
          heading={ui("tasks.createTitle")}
          description={ui("workspaces.createOwnerHint")}
          embedded
        />
      )}

      {createNotice && <p className="workspace-section-notice" role="status">{createNotice}</p>}
      {!formOpen && createFailure && <p className="workspace-section-alert" role="alert">{createFailure}</p>}

      {formOpen && canCreate ? null : loading ? (
        <div className="workspace-compact-state"><LoadingSpinner text={ui("workspace.loadingTasks")} /></div>
      ) : failure ? (
        <div className="workspace-compact-state workspace-state--error" role="alert">
          <p>{failure}</p>
          <button className="secondary-button" onClick={() => void loadTasks()} type="button">{ui("common.tryAgain")}</button>
        </div>
      ) : tasks.length === 0 ? (
        <div className="workspace-empty-row">
          <strong>{ui("workspaces.emptyTasks")}</strong>
          <span>{canCreate ? ui("tasks.first") : ui("workspaces.tasksHint")}</span>
        </div>
      ) : (
        <NexusWorkspaceStage tasks={tasks} visible={visible} actions={createButton}>
          {(results) => (
          <div className="workspace-task-list">
          {results.map((task) => (
            <Link className="workspace-task-row" key={task.id} to={`/tasks/task-detail/${task.id}`}>
              <span className={`workspace-task-signal workspace-task-signal--${task.status.toLowerCase()}`}
                aria-hidden="true" />
              <div className="workspace-task-row__main">
                <div className="workspace-task-row__title">
                  <h3>{task.title}</h3>
                  <span className={`workspace-task-priority workspace-task-priority--${task.priority.toLowerCase()}`}>
                    {taskPriorityLabel(task.priority, ui)}
                  </span>
                </div>
                <p>{task.description}</p>
                <div className="workspace-task-row__meta">
                  <span><Tag size={13} />{task.category}</span>
                  <span>{ui("tasks.ownerLabel")} {task.ownerUserName}</span>
                  <span><UserRound size={13} />{ui("tasks.assigneeLabel")} {task.assigneeUserName ?? ui("tasks.optionUnassigned")}</span>
                  {task.dueDate && <span><CalendarDays size={13} />{formatDate(task.dueDate, { dateStyle: "medium" }, language)}</span>}
                </div>
              </div>
              <div className="workspace-task-row__state">
                <span className={`workspace-task-status workspace-task-status--${task.status.toLowerCase()}`}>
                  {taskStatusLabel(task.status)}</span>
                <ArrowUpRight size={16} />
              </div>
            </Link>
          ))}
          </div>
          )}
        </NexusWorkspaceStage>
      )}
    </section>
    </>
  );
}
