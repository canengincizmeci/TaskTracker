import CharacterCount from "./CharacterCount";
import { normalizeText, validText } from "../validation/text";
import { formatDate } from "../i18n/format";
import { uiText, useUiText } from "../i18n/uiText";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { useCallback, useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from "react";
import { Link, useLocation, useNavigate } from "react-router-dom";
import { isAxiosError } from "axios";
import { deleteTask, taskAction } from "../api/taskService";
import { errorMessage } from "../api/errorMessage";
import { useTaskSubmissionWorkflow } from "../hooks/useTaskSubmissionWorkflow";
import { useTaskConversation } from "../hooks/useTaskConversation";
import { useSubTaskList } from "../hooks/useSubTasks";
import { taskPriorityLabel, useTaskStatusLabel } from "../utils/taskDisplay";
import { isOpenSubTask } from "../utils/subTaskWorkflow";
import type { Task } from "../types/task";
import TaskResponsibility from "./TaskResponsibility";
import TaskSubmissionPanel, { TaskSubmissionHistory } from "./TaskSubmissionPanel";
import TaskDiscussion from "./TaskDiscussion";
import TaskFiles, { TaskReferenceFiles } from "./TaskFiles";
import { TaskWorkspaceActivity } from "./TaskCollaborationPanel";
import TaskEditDialog, { TaskDialog } from "./TaskEditDialog";
import TaskMlConsentDialog from "./TaskMlConsentDialog";
import SubTasksSection from "./SubTasksSection";
import NexusTaskStage from "../features/nexus-3d/NexusTaskStage";

import { tabs, type View } from "../utils/taskWorkspaceViews";

const icons = {
  work: "M4 4h16v16H4z M8 9h8 M8 13h5", discussion: "M4 4h16v12H9l-5 4z",
  files: "M3 7V5h7l2 3h9v11H3z", activity: "M3 12h4l3-7 4 14 3-7h4",
  back: "m13 5-7 7 7 7 M6 12h15", calendar: "M4 6h16v15H4z M8 3v5 M16 3v5 M4 11h16",
  priority: "M5 18v-4 M11 18V9 M17 18V4", edit: "m5 15-1 5 5-1L20 8l-4-4z M13 7l4 4",
  more: "M4 12h1 M11 12h1 M18 12h1",
};
function Icon({ name }: { name: keyof typeof icons }) {
  return <svg className="tw-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={name === "more" ? 3 : 1.7}
    strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={icons[name]} /></svg>;
}

type Command = "start" | "complete" | "cancel" | "reopen" | "delete";
const notices = { start: "taskAction.started", complete: "taskAction.completed", cancel: "taskAction.cancelled", reopen: "taskAction.reopened" } as const;
const confirmations = {
  delete: ["taskAction.confirmDelete", "taskAction.deleteHint", "tasks.delete"],
  cancel: ["taskAction.confirmCancel", "taskAction.cancelHint", "tasks.cancel"],
  reopen: ["taskAction.confirmReopen", "taskAction.reopenHint", "tasks.reopen"],
} as const;

export default function TaskWorkspace({ task, view, refreshTask, refreshFailed }: {
  task: Task; view: View; refreshTask: () => Promise<number | undefined>; refreshFailed: boolean;
}) {
  const ui = useUiText();
  const taskStatusLabel = useTaskStatusLabel();
  const { language } = useLocale();
  const workText = useTranslation("subtasks");
  const navigate = useNavigate();
  const location = useLocation();
  const [editing, setEditing] = useState(false);
  const consentText = useTranslation("privacy");
  const [consentOpen, setConsentOpen] = useState<"owner" | "collaborative" | null>(null);
  const [confirmation, setConfirmation] = useState<{ command: keyof typeof confirmations; version: number } | null>(null);
  const confirm = confirmation?.command;
  const [reopeningReason, setReopeningReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState<{ message: string; version: number } | null>(null);
  const [menuOpen, setMenuOpen] = useState(false);
  const lock = useRef(false);
  const alive = useRef(true);
  const menu = useRef<HTMLDivElement>(null);
  const moreButton = useRef<HTMLButtonElement>(null);
  const editButton = useRef<HTMLButtonElement>(null);
  const menuEnter = useRef(false);
  const jumpToSubmission = useRef<"submit" | "review" | null>(null);
  const tabList = useRef<HTMLDivElement>(null);
  const collaborative = Boolean(task.canViewParticipants);
  const { taskRevision, onAccessRevoked, rosterRevision } = useTaskConversation();
  const subTasks = useSubTaskList(task.id, collaborative, taskRevision, onAccessRevoked, refreshTask);
  const openSubTasks = subTasks.items?.filter(item => isOpenSubTask(item.status)).length ?? 0;
  const completionBlocked = collaborative && (openSubTasks > 0 || subTasks.loading || Boolean(subTasks.error));
  const reloadSubTasks = subTasks.reload;
  const refreshWork = useCallback(() => {
    reloadSubTasks();
    return refreshTask();
  }, [refreshTask, reloadSubTasks]);
  const clearFeedback = useCallback(() => { setNotice(null); setError(""); }, []);
  const workflow = useTaskSubmissionWorkflow(task, refreshWork, clearFeedback);
  const blocked = busy || workflow.busy || refreshFailed;
  const back = task.workspaceId != null ? `/workspaces/${task.workspaceId}` : "/dashboard";
  const availableTabs = collaborative ? tabs : (["work"] as const);

  useEffect(() => { alive.current = true; return () => { alive.current = false; }; }, []);
  useLayoutEffect(() => {
    if (menuOpen && menuEnter.current) {
      menu.current?.querySelector<HTMLButtonElement>(".tw-menu button:not(:disabled)")?.focus();
      menuEnter.current = false;
    }
  }, [menuOpen]);
  useLayoutEffect(() => {
    if (view !== "work" || !jumpToSubmission.current) return;
    const intent = jumpToSubmission.current;
    jumpToSubmission.current = null;
    const target = (intent === "review" ? document.getElementById("delivery-heading")
      : document.querySelector<HTMLElement>("#submission-content:not(:disabled), #view-work .wf-add-file summary"))
      ?? document.getElementById("wf-next-heading");
    target?.focus();
  }, [view]);
  useEffect(() => {
    if (!menuOpen) return;
    const outside = (event: PointerEvent) => {
      if (event.target instanceof Node && !menu.current?.contains(event.target)) setMenuOpen(false);
    };
    document.addEventListener("pointerdown", outside);
    return () => document.removeEventListener("pointerdown", outside);
  }, [menuOpen]);

  function selectView(next: View) {
    if (next === view) return;
    const params = new URLSearchParams(location.search);
    if (next === "work") params.delete("view"); else params.set("view", next);
    navigate({ pathname: location.pathname, search: params.toString(), hash: "" }, { preventScrollReset: true });
  }

  function tabKey(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    const count = availableTabs.length;
    const target = event.key === "ArrowRight" ? (index + 1) % count : event.key === "ArrowLeft" ?
      (index - 1 + count) % count : event.key === "Home" ? 0 : event.key === "End" ? count - 1 : -1;
    if (target < 0) return;
    event.preventDefault(); selectView(availableTabs[target]);
    tabList.current?.querySelectorAll<HTMLButtonElement>('[role="tab"]')[target]?.focus();
  }

  async function showSaved(message: string) {
    const version = await refreshTask().catch(() => undefined);
    if (alive.current) setNotice({ version: version ?? task.version, message });
  }
  async function execute(command: Command) {
    if (lock.current || blocked || editing || (command === "complete" && completionBlocked)) return;
    const needsReason = command === "reopen" && task.status === "Completed";
    if (needsReason && !validText(reopeningReason, "reopenReason", true)) return;
    if (confirmation && confirmation.version !== task.version) {
      setConfirmation(null);
      setError(uiText("feedback.taskStale"));
      return;
    }
    lock.current = true; setBusy(true); clearFeedback();
    try {
      if (command === "delete") await deleteTask(task.id);
      else await taskAction(task.id, command, task.version, needsReason ? normalizeText(reopeningReason) : undefined);
      if (!alive.current) return;
      if (command === "delete") { navigate(back, { replace: true }); return; }
      setConfirmation(null);
      await showSaved(ui(notices[command]));
    } catch (reason) {
      if (!alive.current) return;
      setConfirmation(null);
      const uncertain = isAxiosError(reason) && (!reason.response || reason.response.status >= 500);
      setError(uncertain ? uiText("feedback.taskUncertain")
        : errorMessage(reason, uiText("feedback.taskFailed")));
      await refreshWork().catch(() => undefined);
    } finally {
      lock.current = false;
      if (alive.current) setBusy(false);
    }
  }
  function ask(command: keyof typeof confirmations) {
    setReopeningReason("");
    setMenuOpen(false); moreButton.current?.focus(); setConfirmation({ command, version: task.version });
  }

  function menuKey(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === "Escape" && menuOpen) {
      event.preventDefault();
      setMenuOpen(false);
      moreButton.current?.focus();
    } else if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      if (!menuOpen) { menuEnter.current = true; setMenuOpen(true); return; }
      const actions = Array.from(menu.current?.querySelectorAll<HTMLButtonElement>(".tw-menu button:not(:disabled)") ?? []);
      if (!actions.length) return;
      const current = actions.findIndex(action => action === document.activeElement);
      const offset = event.key === "ArrowDown" ? 1 : -1;
      actions[(current < 0 && offset < 0 ? actions.length - 1 : (current + offset + actions.length) % actions.length)].focus();
    }
  }

  const terminal = task.status === "Completed" || task.status === "Cancelled";
  const date = task.dueDate?.slice(0, 10);
  const selectedSubTaskParam = new URLSearchParams(location.search).get("subtask");
  const selectedSubTaskId = selectedSubTaskParam && /^[1-9]\d*$/.test(selectedSubTaskParam)
    ? Number(selectedSubTaskParam)
    : null;
  const selectSubTaskFromStage = (subTaskId: number) => {
    const params = new URLSearchParams(location.search);
    params.delete("submission");
    params.set("subtask", String(subTaskId));
    params.delete("view");
    navigate({ pathname: location.pathname, search: params.toString(), hash: "" }, { replace: true, preventScrollReset: true });
  };
  const clearSubTaskFocusFromStage = () => {
    const params = new URLSearchParams(location.search);
    params.delete("subtask");
    navigate({ pathname: location.pathname, search: params.toString(), hash: "" }, { replace: true, preventScrollReset: true });
  };

  const participantLabels = new Set<string>();
  if (task.ownerUserName) participantLabels.add(task.ownerUserName);
  if (task.assigneeUserName) participantLabels.add(task.assigneeUserName);
  for (const st of subTasks.items ?? []) {
    if (st.assigneeUserName) participantLabels.add(st.assigneeUserName);
    for (const p of st.participants ?? []) {
      if (p.userName) participantLabels.add(p.userName);
    }
  }
  const stageParticipants = Array.from(participantLabels).map((label) => ({ label }));
  return <main className="task-detail-page tw-page"><div className="tw-canvas nb-folio nx-notebook" data-status={task.status.toLowerCase()}>
    <header className="tw-header nx-notebook__header">
      <div className="tw-utility"><Link to={back} className="tw-back"><Icon name="back" />
        {task.workspaceId != null ? task.workspaceName ?? ui("common.workspace") : ui("notebook.backToDesk")}</Link>
        <div className="tw-tools">{task.canEdit && <button ref={editButton} className="tw-control" type="button" disabled={blocked}
          onClick={() => { clearFeedback(); setEditing(true); }}><Icon name="edit" />{ui("tasks.edit")}</button>}
          {(task.isOwner || task.canDelete || task.collaborativeMlConsent) && <div ref={menu} className="tw-more" onBlur={event => {
            if (!event.currentTarget.contains(event.relatedTarget)) setMenuOpen(false);
          }} onKeyDown={menuKey}>
            <button ref={moreButton} className="tw-control tw-icon-button" type="button" aria-label={ui("tasks.actions")}
              aria-expanded={menuOpen} aria-controls="workspace-actions" onClick={() => setMenuOpen(!menuOpen)}><Icon name="more" /></button>
            {menuOpen && <div id="workspace-actions" className="tw-menu">
              {task.mlConsent && <button type="button" disabled={blocked} onClick={() => {
                setMenuOpen(false); clearFeedback(); setConsentOpen("owner");
              }}>{consentText("ownerName")}</button>}
              {task.collaborativeMlConsent && <button type="button" disabled={blocked} onClick={() => {
                setMenuOpen(false); clearFeedback(); setConsentOpen("collaborative");
              }}>{consentText("collaborativeName")}</button>}
              {task.isOwner && <button type="button" disabled={blocked} onClick={() => ask(terminal ? "reopen" : "cancel")}>
                {terminal ? ui("tasks.reopen") : ui("tasks.cancel")}</button>}
              {task.canDelete && <button type="button" className="tw-danger" disabled={blocked} onClick={() => ask("delete")}>{ui("tasks.delete")}</button>}
            </div>}</div>}</div>
      </div>
      <div className="nx-notebook__hero">
        <div className="nx-notebook__hero-copy">
          <div className="tw-context">
            <span className="nb-folio__id">{ui("notebook.folio")} #{task.id}</span>
            <span className={`tw-status tw-status--${task.status.toLowerCase()}`}>{taskStatusLabel(task.status)}</span>
            {task.category && <span className="nb-folio__category">{task.category}</span>}
          </div>
          <h1>{task.title}</h1>
          <div className="tw-properties">
            <TaskResponsibility task={task} onChanged={refreshTask} disabled={blocked || editing} />
            <span className="tw-meta" title={ui("common.date")}><Icon name="calendar" />
              {date ? <time dateTime={date}>{ui("common.due")} {formatDate(date, { dateStyle: "medium" }, language)}</time> : ui("tasks.noDeadline")}</span>
            <span className="tw-meta"><Icon name="priority" />{workText("priority", { priority: taskPriorityLabel(task.priority, ui) })}</span>
          </div>
        </div>
      </div>
      <NexusTaskStage
        status={task.status}
        subTasks={subTasks.items ?? []}
        participants={stageParticipants}
        selectedSubTaskId={selectedSubTaskId}
        onSelectSubTask={selectSubTaskFromStage}
        onClearSubTaskFocus={clearSubTaskFocusFromStage}
      />
    </header>

    <div className="tw-tabbar" role="tablist" aria-label={ui("tasks.views")} ref={tabList}>
      {availableTabs.map((tab, index) => <button type="button" role="tab" id={`tab-${tab}`} key={tab}
        aria-controls={`view-${tab}`} aria-selected={tab === view} tabIndex={tab === view ? 0 : -1}
        onKeyDown={event => tabKey(event, index)} onClick={() => selectView(tab)}><Icon name={tab} />{ui(`workspaceTab.${tab}`)}</button>)}
    </div>

    {notice?.version === task.version && <p className="tw-notice" role="status">{notice.message}</p>}
    {error && <p className="tw-notice tw-notice--error" role="alert">{error}</p>}
    {refreshFailed && <div className="tw-notice tw-notice--error" role="alert">{ui("tasks.stale")}      <button type="button" className="tw-inline-action" onClick={() => void refreshTask().catch(() => undefined)}>{ui("tasks.reload")}</button></div>}

    <section id="view-work" className="tw-panel" role="tabpanel" aria-labelledby="tab-work" tabIndex={0} hidden={view !== "work"}>
      <TaskSubmissionPanel task={task} workflow={workflow} statusBusy={busy || editing || refreshFailed} completionBlocked={completionBlocked}
        onOpenHistory={() => { selectView("activity"); document.getElementById("tab-activity")?.focus(); }}
        onStart={() => execute("start")} onComplete={() => execute("complete")}>
        <section className="tw-description" aria-labelledby="task-description-title"><h2 id="task-description-title">{ui("common.description")}</h2>
          <p>{task.description}</p></section>
        {collaborative && <SubTasksSection task={task} list={subTasks} active={view === "work"} disabled={blocked || editing}
          rosterRevision={rosterRevision} openCount={openSubTasks} refreshParent={refreshTask} />}
        {collaborative && <TaskReferenceFiles onOpenFiles={() => { selectView("files"); document.getElementById("tab-files")?.focus(); }} />}
      </TaskSubmissionPanel>
    </section>
    {collaborative && <>
      <section id="view-discussion" className="tw-panel" role="tabpanel" aria-labelledby="tab-discussion" tabIndex={0} hidden={view !== "discussion"}><TaskDiscussion active={view === "discussion"} /></section>
      <section id="view-files" className="tw-panel" role="tabpanel" aria-labelledby="tab-files" tabIndex={0} hidden={view !== "files"}>
        <TaskFiles revisions={workflow.submissions} canDeliver={task.canSubmit || workflow.canAttach}
          onOpenWork={() => { jumpToSubmission.current = "submit"; selectView("work"); }} />
      </section>
      <section id="view-activity" className="tw-panel" role="tabpanel" aria-labelledby="tab-activity" tabIndex={0} hidden={view !== "activity"}>
        <TaskWorkspaceActivity /><TaskSubmissionHistory task={task} workflow={workflow}
          onOpenCurrent={() => { jumpToSubmission.current = "review"; selectView("work"); }} />
      </section>
    </>}
    {editing && <TaskEditDialog task={task} opener={editButton} onClose={() => setEditing(false)} refreshTask={refreshTask}
      onSaved={async () => {
        await showSaved(uiText("feedback.taskSave"));
        if (alive.current) setEditing(false);
      }} />}
    {(consentOpen === "owner" ? task.mlConsent : consentOpen === "collaborative" && task.collaborativeMlConsent) &&
      <TaskMlConsentDialog task={task} opener={moreButton} collaborative={consentOpen === "collaborative"}
      onClose={() => setConsentOpen(null)} refreshTask={refreshTask} onSaved={async () => {
        await showSaved(consentText("saved"));
        if (alive.current) setConsentOpen(null);
      }} />}
    {confirm && <TaskDialog title={ui(confirmations[confirm][0])} onClose={() => setConfirmation(null)} busy={busy} opener={moreButton}>
      <p>{ui(confirmations[confirm][1])}</p>
      {confirm === "reopen" && task.status === "Completed" && <div className="tw-edit-form"><label>{ui("tasks.reopeningReason")}<CharacterCount field="reopenReason" value={reopeningReason}>
        <textarea value={reopeningReason} required disabled={busy} onChange={event => setReopeningReason(event.target.value)} />
      </CharacterCount>
      </label></div>}
      <div className="tw-dialog-actions">
        <button className="tw-control" type="button" disabled={busy} onClick={() => setConfirmation(null)}>{ui("common.back")}</button>
        <button type="button" className={`tw-control ${confirm === "reopen" ? "tw-control--primary" : "tw-control--danger"}`}
          disabled={blocked || (confirm === "reopen" && task.status === "Completed" && !validText(reopeningReason, "reopenReason", true))}
          onClick={() => execute(confirm)}>{busy ? ui("common.saving") : ui(confirmations[confirm][2])}</button></div>
    </TaskDialog>}
  </div></main>;
}
