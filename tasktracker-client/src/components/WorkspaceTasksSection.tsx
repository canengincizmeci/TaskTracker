import { formatDate } from "../i18n/format";
import { useLocale } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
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


export default function WorkspaceTasksSection({ workspace }: { workspace: WorkspaceDetail }) {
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
      setCreateNotice(refreshed
        ? "Workspace task created successfully."
        : "The task was created, but the task list could not be refreshed.");
    } catch (reason: unknown) {
      if (isCurrent()) setCreateFailure(errorMessage(reason, uiText("feedback.workspaceTaskCreate")));
    } finally {
      if (isCurrent()) {
        createInProgress.current = false;
        setCreating(false);
      }
    }
  };

  return (
    <section id="workspace-tasks" className="workspace-product-section workspace-tasks"
      aria-labelledby="workspace-tasks-title">
      <div className="workspace-section-heading">
        <div>
          <p className="eyebrow">{ui("common.work")}</p>
          <h2 id="workspace-tasks-title">{ui("common.tasks")}</h2>
          <p>{ui("workspaces.tasksHint")}</p>
        </div>
        <div className="workspace-tasks__heading-actions">
          {!loading && !failure && <span>{tasks.length} {ui("common.total")}</span>}
          {canCreate && !formOpen && (
            <button className="primary-button" onClick={() => {
              setFormOpen(true);
              setCreateFailure("");
              setCreateNotice("");
            }} type="button">{ui("common.createTask")}            </button>
          )}
        </div>
      </div>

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
            label: `${member.userName} · ${member.role}`,
          }))}
          heading="Create a workspace task"
          description={ui("workspaces.createOwnerHint")}
          embedded
        />
      )}

      {createNotice && <p className="workspace-section-notice" role="status">{createNotice}</p>}
      {!formOpen && createFailure && <p className="workspace-section-alert" role="alert">{createFailure}</p>}

      {loading ? (
        <div className="workspace-compact-state"><LoadingSpinner text={ui("workspace.loadingTasks")} /></div>
      ) : failure ? (
        <div className="workspace-compact-state workspace-state--error" role="alert">
          <p>{failure}</p>
          <button className="secondary-button" onClick={() => void loadTasks()} type="button">{ui("common.tryAgain")}</button>
        </div>
      ) : tasks.length === 0 ? (
        <div className="workspace-empty-row">
          <strong>{ui("workspaces.emptyTasks")}</strong>
          <span>{canCreate ? "Create the first task for this workspace." : "An Owner or Admin can create tasks here."}</span>
        </div>
      ) : (
        <>
          <NexusWorkspaceStage
            workspaceId={workspace.id}
            tasks={tasks}
            workspaceName={workspace.name}
            memberCount={workspace.members.length}
          />
          <div className="workspace-task-list">
          {tasks.map((task) => (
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
                  <span>{task.category}</span>
                  <span>{ui("tasks.ownerLabel")} {task.ownerUserName}</span>
                  <span>{ui("tasks.assigneeLabel")} {task.assigneeUserName ?? ui("tasks.optionUnassigned")}</span>
                  {task.dueDate && <span>{ui("common.due")} {formatDate(task.dueDate, { dateStyle: "medium" }, language)}</span>}
                </div>
              </div>
              <div className="workspace-task-row__state">
                <span className={`workspace-task-status workspace-task-status--${task.status.toLowerCase()}`}>
                  {taskStatusLabel(task.status)}</span>
                <span className="workspace-task-row__open" aria-hidden="true">→</span>
              </div>
            </Link>
          ))}
          </div>
        </>
      )}
    </section>
  );
}
