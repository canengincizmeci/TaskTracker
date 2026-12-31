import CharacterCount from "./CharacterCount";
import { normalizeText, validText } from "../validation/text";
import { formatDate } from "../i18n/format";
import { uiText, useUiText } from "../i18n/uiText";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { lazy, Suspense, useCallback, useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from "react";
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
import TaskMlPredictionPanel from "./TaskMlPredictionPanel";
import SubTasksSection from "./SubTasksSection";
import NexusTaskStage from "../features/nexus-3d/NexusTaskStage";

import type { View } from "../utils/taskWorkspaceViews";
import { useTaskFocus } from "./focusSession";
import { ArrowLeft, CalendarDays, ChartNoAxesColumnIncreasing, Ellipsis, Orbit, PencilLine, Scan, Tag } from "lucide-react";
import { useLaunchText } from "./launchText";

const LaunchCheck = lazy(() => import("./LaunchCheck"));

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
  const focus = useTaskFocus();
  const taskStatusLabel = useTaskStatusLabel();
  const { language } = useLocale();
  const workText = useTranslation("subtasks");
  const navigate = useNavigate();
  const location = useLocation();
  const [editing, setEditing] = useState(false);
  const [outlineDraft, setOutlineDraft] = useState<string>();
  const [launch, setLaunch] = useState(false);
  const launchCopy = useLaunchText();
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
  const jumpToMessage = useRef<number | null>(null);
  const jumpToRevision = useRef<number | null>(null);
  const collaborative = Boolean(task.canViewParticipants);
  const { taskRevision, onAccessRevoked, rosterRevision } = useTaskConversation();
  const subTasks = useSubTaskList(task.id, collaborative, taskRevision, onAccessRevoked, refreshTask);
  const clearUnavailable = focus?.clearUnavailable;
  useLayoutEffect(() => {
    // Only reconcile against a complete, successful list, never a pending or failed reload.
    if (!collaborative) clearUnavailable?.(task.id, []);
    else if (!subTasks.loading && !subTasks.error && subTasks.items) clearUnavailable?.(task.id, subTasks.items);
  }, [clearUnavailable, collaborative, subTasks.error, subTasks.items, subTasks.loading, task.id]);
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

  useEffect(() => { alive.current = true; return () => { alive.current = false; }; }, []);
  useLayoutEffect(() => {
    if (menuOpen && menuEnter.current) {
      menu.current?.querySelector<HTMLButtonElement>(".tw-menu button:not(:disabled)")?.focus();
      menuEnter.current = false;
    }
  }, [menuOpen]);
  useLayoutEffect(() => {
    if (view !== "activity" || jumpToRevision.current === null) return;
    const item = document.getElementById("wf-revision-" + jumpToRevision.current);
    jumpToRevision.current = null;
    if (item instanceof HTMLDetailsElement) {
      item.open = true;
      item.querySelector("summary")?.focus({preventScroll:true});
      item.scrollIntoView?.({block:"start"});
    } else document.getElementById("tab-activity")?.focus();
  }, [view]);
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
      if (command === "delete") {
        await deleteTask(task.id);
        clearUnavailable?.(task.id);
      } else await taskAction(task.id, command, task.version, needsReason ? normalizeText(reopeningReason) : undefined);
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
  return <main className="task-detail-page tw-page"><div className="tw-canvas" data-status={task.status.toLowerCase()}>
    <header className="tw-header">
      <div className="tw-utility">
        <div className="tw-context">
          <Link to={back} className="tw-back"><ArrowLeft size={16} aria-hidden="true" />
            {task.workspaceId != null ? task.workspaceName ?? ui("common.workspace") : ui("tasks.back")}
          </Link>
          <span className="tw-task-id">{ui("tasks.task")} #{task.id}</span>
        </div>
        <div className="tw-tools">
          {collaborative && openSubTasks > 0 && !subTasks.error &&
            <button type="button" className="tw-control tw-launch" title={launchCopy.button} aria-haspopup="dialog"
              onClick={() => setLaunch(true)}><Orbit size={16} aria-hidden="true" /><span>{launchCopy.launch}</span><b>{openSubTasks}</b></button>}
          {focus && <button type="button" className="tw-control tw-icon-button" title={ui("atlas.focus")} aria-label={ui("atlas.focus")}
            onClick={() => focus.choose({ title: task.title, path: `/tasks/task-detail/${task.id}` })}><Scan size={16} aria-hidden="true" /></button>}
          {task.canEdit && <button ref={editButton} className="tw-control" type="button" disabled={blocked}
          onClick={() => { clearFeedback(); setOutlineDraft(undefined); setEditing(true); }}><PencilLine size={15} aria-hidden="true" /><span>{ui("tasks.edit")}</span></button>}
          {(task.isOwner || task.canDelete || task.collaborativeMlConsent) && <div ref={menu} className="tw-more" onBlur={event => {
            if (!event.currentTarget.contains(event.relatedTarget)) setMenuOpen(false);
          }} onKeyDown={menuKey}>
            <button ref={moreButton} className="tw-control tw-icon-button" type="button" aria-label={ui("tasks.actions")}
              aria-expanded={menuOpen} aria-controls="workspace-actions" onClick={() => setMenuOpen(!menuOpen)}><Ellipsis size={17} aria-hidden="true" /></button>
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
      <div className="tw-hero">
        <div className="tw-hero__title">
          <div className="tw-context">
            <span className={`tw-status tw-status--${task.status.toLowerCase()}`}>{taskStatusLabel(task.status)}</span>
            {task.category && <span className="tw-category"><Tag size={13} aria-hidden="true" />{task.category}</span>}
            <span className="tw-meta" data-priority={task.priority}>
              <ChartNoAxesColumnIncreasing size={15} strokeWidth={2.6} aria-hidden="true" />
              {workText("priority", { priority: taskPriorityLabel(task.priority, ui) })}
            </span>
          </div>
          <h1>{task.title}</h1>
          <div className="tw-properties">
            <TaskResponsibility task={task} onChanged={refreshTask} disabled={blocked || editing} />
            <span className="tw-meta" title={ui("common.date")}><CalendarDays size={15} aria-hidden="true" />
              {date ? <time dateTime={date}>{ui("common.due")} {formatDate(date, { dateStyle: "medium" }, language)}</time> : ui("tasks.noDeadline")}</span>
          </div>
        </div>
        <NexusTaskStage view={view} collaborative={collaborative} workCount={subTasks.items?.length ?? 0} onSelect={selectView} />
      </div>
    </header>

    {notice?.version === task.version && <p className="tw-notice" role="status">{notice.message}</p>}
    {error && <p className="tw-notice tw-notice--error" role="alert">{error}</p>}
    {refreshFailed && <div className="tw-notice tw-notice--error" role="alert"><span>{ui("tasks.stale")}</span>{" "}
      <button type="button" className="tw-inline-action" onClick={() => void refreshTask().catch(() => undefined)}>{ui("tasks.reload")}</button></div>}

    <section id="view-work" className="tw-panel" role="tabpanel" aria-labelledby="tab-work" tabIndex={0} hidden={view !== "work"}>
      <TaskSubmissionPanel task={task} openSubTasks={openSubTasks} workflow={workflow} statusBusy={busy || editing || refreshFailed} completionBlocked={completionBlocked}
        onOpenHistory={() => { selectView("activity"); document.getElementById("tab-activity")?.focus(); }}
        onStart={() => execute("start")} onComplete={() => execute("complete")}>

        {collaborative && <SubTasksSection task={task} list={subTasks} active={view === "work"} disabled={blocked || editing}
          editOutline={task.canEdit ? description => {
            if (blocked || editing) return;
            clearFeedback(); setOutlineDraft(description); setEditing(true);
          } : undefined}
          rosterRevision={rosterRevision} openCount={openSubTasks} refreshParent={refreshTask} />}
        {collaborative && <TaskReferenceFiles onOpenFiles={() => { selectView("files"); document.getElementById("tab-files")?.focus(); }} />}
      </TaskSubmissionPanel>
      {collaborative && <TaskMlPredictionPanel key={task.id} task={task} />}
    </section>
    {collaborative && <>
      <section id="view-discussion" className="tw-panel" role="tabpanel" aria-labelledby="tab-discussion" tabIndex={0} hidden={view !== "discussion"}><TaskDiscussion active={view === "discussion"} jumpRequest={jumpToMessage} /></section>
      <section id="view-files" className="tw-panel" role="tabpanel" aria-labelledby="tab-files" tabIndex={0} hidden={view !== "files"}>
        <TaskFiles active={view === "files"} revisions={workflow.submissions} canDeliver={task.canSubmit || workflow.canAttach}
          openMessage={id => { jumpToMessage.current = id; selectView("discussion"); }}
          openRevision={id => { jumpToRevision.current = id; selectView("activity"); }}
          onOpenWork={() => { jumpToSubmission.current = "submit"; selectView("work"); }} />
      </section>
      <section id="view-activity" className="tw-panel" role="tabpanel" aria-labelledby="tab-activity" tabIndex={0} hidden={view !== "activity"}>
        <TaskWorkspaceActivity active={view === "activity"} submissions={workflow.historyError ? [] : workflow.submissions}
          openMessage={id => { jumpToMessage.current = id; selectView("discussion"); }} />
        <TaskSubmissionHistory task={task} workflow={workflow}
          onOpenCurrent={() => { jumpToSubmission.current = "review"; selectView("work"); }} />
      </section>
    </>}
    {launch && collaborative && subTasks.items && !subTasks.error && <Suspense fallback={null}>
      <LaunchCheck key={task.id} task={task} items={subTasks.items} busy={blocked || editing || subTasks.loading} close={() => setLaunch(false)} />
    </Suspense>}
    {editing && <TaskEditDialog task={task} descriptionDraft={outlineDraft} opener={editButton} onClose={() => setEditing(false)} refreshTask={refreshTask}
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
