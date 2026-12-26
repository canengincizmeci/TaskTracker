import { ChevronLeft, ChevronRight, List, Orbit, Plus } from "lucide-react";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent } from "react";
import { useLocation, useNavigate } from "react-router-dom";
import { createSubTask } from "../api/subTaskService";
import { subTaskDetailRefreshKey, subTaskMutationError, subTaskResponseStatus, type SubTaskList } from "../hooks/useSubTasks";
import type { SubTaskFields, SubTaskStatus } from "../types/subTask";
import type { Task } from "../types/task";
import { parentAllowsSubTaskChanges } from "../utils/subTaskWorkflow";
import SubTaskConstellation from "../features/nexus-3d/SubTaskConstellation";
import type { SubTaskTransitionEvent, SubTaskTransitionKind } from "../features/nexus-3d/SubTaskConstellationCanvas";
import { detectWebGLSupport } from "../features/nexus-3d/webglSupport";
import SubTaskDetail, { SubTaskMetadata } from "./SubTaskDetail";
import { SubTaskFieldsDialog } from "./SubTaskDialogs";
import type { SelectedDiscussionFile } from "./TaskFileControls";
import "../styles/subtasks.css";
import { useTaskConversation } from "../hooks/useTaskConversation";
import { defaultLens, lensResults, localDay, reviewTarget } from "../utils/subtaskLens";
import SubtaskLensBar from "./SubtaskLensBar";
import BlueprintButton from "./BlueprintButton";

export default function SubTasksSection({ task, list, active, disabled, rosterRevision, openCount, refreshParent, editOutline }: {
  editOutline?: (description: string) => void;
  task: Task; list: SubTaskList; active: boolean; disabled: boolean; rosterRevision: number; openCount: number;
  refreshParent: () => Promise<unknown>;
}) {
  const ui = useUiText();
  const {language} = useLocale();
  const {currentUserId} = useTaskConversation();
  const t = useTranslation("subtasks");
  const location = useLocation();
  const navigate = useNavigate();
  const label = useId();
  const panel = useId();
  const heading = useRef<HTMLHeadingElement>(null);
  const createButton = useRef<HTMLButtonElement>(null);
  const listElement = useRef<HTMLUListElement>(null);
  const restore = useRef<number | "heading" | null>(null);
  const creating = useRef(false);
  const mounted = useRef(false);
  const [createOpen, setCreateOpen] = useState(false);
  const [seed, setSeed] = useState<SubTaskFields>();
  const [createBusy, setCreateBusy] = useState(false);
  const [createError, setCreateError] = useState("");
  const [notice, setNotice] = useState("");
  const [drafts, setDrafts] = useState<Record<number, string>>({});
  const [fileDrafts, setFileDrafts] = useState<Record<number, SelectedDiscussionFile[]>>({});
  const [feedback, setFeedback] = useState<Record<string, string>>({});
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const [viewMode, setViewMode] = useState<"spatial" | "list">(() => (canWebGL ? "spatial" : "list"));
  const [materializedId, setMaterializedId] = useState<number | null>(null);
  const [transitionEvent, setTransitionEvent] = useState<SubTaskTransitionEvent | null>(null);
  const parentLocked = !parentAllowsSubTaskChanges(task.status);
  const canCreate = task.canManageResponsibility && !parentLocked;
  const selectedParam = new URLSearchParams(location.search).get("subtask");
  const reviewSubmissionId = Number(new URLSearchParams(location.search).get("submission")) || undefined;
  const candidate = selectedParam && /^[1-9]\d*$/.test(selectedParam) ? Number(selectedParam) : 0;
  const selectedId = Number.isSafeInteger(candidate) && candidate > 0 ? candidate : null;
  const selected = list.items?.find(item => item.id === selectedId);
  const total = list.items?.length ?? 0;
  const completed = list.items?.filter(item => item.status === "Completed").length ?? 0;
  const [lens, setLens] = useState(defaultLens);
  const [today, setToday] = useState(() => localDay(new Date()));
  const resetLens = () => setLens(defaultLens);
  const locked = parentLocked || disabled || list.loading || Boolean(list.error);
  const results = useMemo(() => lensResults(list.items ?? [], lens, parentLocked, language, today, currentUserId),
    [list.items, lens, parentLocked, language, today, currentUserId]);
  const {matches} = results;
  const chooseStatus = (stage: SubTaskStatus) => setLens(old=>({...old,stage:old.stage === stage ? "all" : stage}));
  const selectedIndex = matches.findIndex(item => item.id === selectedId);
  useEffect(() => {
    if (!active || !total) return;
    let timer: number;
    function refreshDay() {
      window.clearTimeout(timer);
      const now = new Date();
      setToday(localDay(now));
      timer = window.setTimeout(refreshDay, new Date(now.getFullYear(),now.getMonth(),now.getDate()+1).getTime()-now.getTime()+20);
    }
    refreshDay();
    window.addEventListener("focus", refreshDay);
    return () => {window.clearTimeout(timer); window.removeEventListener("focus", refreshDay);};
  }, [active,total]);

  const watchStage = useCallback((stage: HTMLDivElement | null) => {
    if (!stage) return;
    // A WebGL loss doesn't bubble. Catch it before the canvas is unmounted.
    const lost = () => {
      const button = stage.querySelector<HTMLButtonElement>("button[data-subtask]:focus");
      setViewMode("list");
      if (button) requestAnimationFrame(() => {
        listElement.current?.querySelector<HTMLButtonElement>(`[data-subtask="${button.dataset.subtask}"]`)?.focus({preventScroll:true});
      });
    };
    stage.addEventListener("webglcontextlost", lost, true);
    return () => stage.removeEventListener("webglcontextlost", lost, true);
  }, []);

  function browseSubtasks(event: KeyboardEvent<HTMLDivElement>) {
    if (event.altKey || event.ctrlKey || event.metaKey || !listElement.current) return;
    const buttons = Array.from(listElement.current.querySelectorAll<HTMLButtonElement>("button[data-subtask]"));
    const index = buttons.findIndex(button => button === event.target);
    if (index < 0) return;
    const count = buttons.length;
    const next = event.key === "Home" ? 0 : event.key === "End" ? count - 1
      : ["ArrowRight", "ArrowDown"].includes(event.key) ? (index + 1) % count
      : ["ArrowLeft", "ArrowUp"].includes(event.key) ? (index + count - 1) % count : -1;
    if (next < 0) return;
    event.preventDefault();
    buttons[next].focus();
  }

  useLayoutEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  useLayoutEffect(() => {
    if (selectedId == null && restore.current != null) {
      const target = typeof restore.current === "number" ?
        listElement.current?.querySelector<HTMLButtonElement>(`[data-subtask="${restore.current}"]`) : null;
      (target ?? heading.current)?.focus({ preventScroll: true });
      restore.current = null;
    }
  }, [selectedId]);

  function selectAdjacent(offset: number) {
    const item = matches[(selectedIndex + offset + matches.length) % matches.length];
    if (item) select(item.id);
  }

  function select(id: number | null) {
    const params = new URLSearchParams(location.search);
    params.delete("submission");
    if (id == null) params.delete("subtask");
    else {
      params.set("subtask", String(id));
      params.delete("view");
      const submission = reviewTarget(list.items?.find(item => item.id === id), lens.person, locked);
      if (submission) params.set("submission", String(submission));
    }
    navigate({ pathname: location.pathname, search: params.toString(), hash: "" }, { replace: true, preventScrollReset: true });
  }

  async function create(fields: SubTaskFields, assigneeUserId?: number | number[]) {
    if (!canCreate || disabled || list.loading || creating.current) return;
    creating.current = true; setCreateBusy(true); setCreateError(""); setNotice("");
    try {
      const item = await createSubTask(task.id, fields, assigneeUserId);
      if (!mounted.current) return;
      setCreateOpen(false);
      resetLens();
      setMaterializedId(item.id);
      list.reload();
      select(item.id);
      setNotice(uiText("feedback.childCreated"));
    } catch (failure) {
      if (!mounted.current) return;
      setCreateError(subTaskMutationError(failure));
      const status = subTaskResponseStatus(failure);
      if (status === 409 || status === 403 || status === 404 || status == null || status >= 500) {
        list.reload();
        void refreshParent().catch(() => undefined);
      }
    } finally {
      creating.current = false;
      if (mounted.current) setCreateBusy(false);
    }
  }

  const triggerTransition = (subTaskId: number, kind: SubTaskTransitionKind) => {
    setTransitionEvent((prev) => ({ subTaskId, kind, nonce: (prev?.nonce ?? 0) + 1 }));
  };

  const compactList = (
    <ul className="st-list" ref={listElement} aria-busy={list.loading}>
      {matches.map(item => <li key={item.id} data-selected={item.id === selectedId}>
        <button type="button" className="st-select" data-subtask={item.id}
          aria-expanded={item.id === selectedId} aria-controls={item.id === selectedId ? panel : undefined}
          onClick={() => select(item.id === selectedId ? null : item.id)}>{item.title}</button>
        <SubTaskMetadata item={item} />
      </li>)}
    </ul>
  );

  if (!task.canViewParticipants || (!total && !canCreate && !list.loading && !list.error && !selectedId && !notice)) return null;
  return <section className="st-section" aria-labelledby={label}>
    <header className="st-heading">
      <div>
        <div className="st-heading__title-row">
          <h2 ref={heading} id={label} tabIndex={-1}>{ui("subtasks.items")}</h2>
          <span className="st-count-pill">{total}</span>
        </div>
        {total > 0 && <div className="st-progress">
          <progress max={total} value={completed} aria-label={ui("subtasks.completion")} />
          <span>{t("completed", { completed, total })}</span>
        </div>}
      </div>
      <div className="st-heading__actions">
        {canWebGL && total > 0 && (
          <div className="st-view-switch" role="group" aria-label={ui("subtasks.constellationLabel")}>
            <button
              type="button"
              className={`st-view-btn${viewMode === "spatial" ? " st-view-btn--active" : ""}`}
              aria-pressed={viewMode === "spatial"}
              onClick={() => setViewMode("spatial")}
            >
              <Orbit size={14} aria-hidden="true" />{ui("subtasks.viewSpatial")}
            </button>
            <button
              type="button"
              className={`st-view-btn${viewMode === "list" ? " st-view-btn--active" : ""}`}
              aria-pressed={viewMode === "list"}
              onClick={() => setViewMode("list")}
            >
              <List size={15} aria-hidden="true" />{ui("subtasks.viewList")}
            </button>
          </div>
        )}
        {list.items && !list.error && <BlueprintButton active={active} title={task.title} description={task.description}
          items={list.items} busy={disabled || list.loading || createBusy} dueDate={task.dueDate} onApply={editOutline}
          onOpen={id => { resetLens(); select(id); }}
          onPrepare={canCreate ? draft => {
            if (locked || createBusy) return;
            setCreateError(""); setNotice(""); setSeed(draft); setCreateOpen(true);
          } : undefined} />}
        {canCreate && <button ref={createButton} className="tw-control tw-control--primary" type="button" disabled={disabled || list.loading || createBusy}
          onClick={() => { setSeed(undefined); setCreateError(""); setNotice(""); setCreateOpen(true); }}><Plus size={16} aria-hidden="true" />{ui("subtasks.new")}</button>}
      </div>
    </header>
    {notice && <p role="status" className="tw-notice">{notice}</p>}
    {openCount > 0 && task.status !== "Completed" && task.status !== "Cancelled" &&
      !(task.isOwner && task.status === "InProgress" && (task.assigneeUserId == null || task.assigneeUserId === task.ownerId)) &&
      <p className="st-muted">{ui("subtasks.blocked")}      {task.status === "InReview" && task.canReview && " " + ui("subtasks.resumeParent")}
    </p>}
    {parentLocked && total > 0 && <p className="st-muted">{ui(task.status === "InReview" ? "subtasks.parentReviewLock" :
      task.status === "Completed" ? "subtasks.parentCompletedLock" : "subtasks.parentCancelledLock")}</p>}
    {list.loading && total === 0 && <p role="status" className="st-muted">{ui("subtasks.loading")}</p>}
    {list.error && <p role="alert" className="tw-notice tw-notice--error">{list.error}
      <button type="button" className="tw-inline-action" onClick={list.reload}>{ui("subtasks.retry")}</button></p>}
    {!total && !list.loading && !list.error && <p className="st-muted">{ui("subtasks.empty")}</p>}
    {(total > 1 || results.roster.length > 1 || (total > 0 && lens !== defaultLens)) &&
      <SubtaskLensBar lens={lens} update={patch => setLens(old=>({...old,...patch}))}
        reset={resetLens} total={total} locked={parentLocked} results={results} chooseStatus={chooseStatus}/>}
    {total > 0 && (
      <div className={`st-workspace${matches.length && viewMode === "spatial" && canWebGL ? " st-workspace--spatial" : ""}`} data-inspecting={Boolean(selected)}>
        <div className="st-stage-col" ref={watchStage} onKeyDown={browseSubtasks}>
          {!matches.length ? <p className="st-lens-empty" role="status">
            {language==="tr" ? "Eşleşen alt görev yok." : "No matching subtasks."}
            <button type="button" className="tw-inline-action" onClick={resetLens}>{ui("dashboard.clearFilters")}</button>
          </p> : viewMode === "spatial" && canWebGL ? (
            <SubTaskConstellation
              items={matches}
              person={results.person && {...results.person, chooseStatus}}
              clearPerson={()=>setLens(old=>({...old,person:null}))}
              selectedId={selectedId}
              panelId={panel}
              materializedId={materializedId}
              transitionEvent={transitionEvent}
              onSelect={select}
              listRef={listElement}
              busy={list.loading}
              fallback={compactList}
            />
          ) : compactList}
        </div>
        {selectedId != null && selected && <div className="st-inspector-col">
          {selectedIndex < 0 && <p className="st-lens-outside">
            {language==="tr" ? "Açık alt görev filtrelerin dışında." : "The open subtask is outside this filter."}
            <button type="button" className="tw-inline-action" onClick={resetLens}>{ui("dashboard.clearFilters")}</button>
          </p>}
          {matches.length > 1 && selectedIndex >= 0 && <div className="st-inspector-controls">
            <button type="button" className="tw-control" onClick={() => selectAdjacent(-1)}>
              <ChevronLeft size={14} aria-hidden="true" />{ui("dashboard.previous")}
            </button>
            <span>{selectedIndex + 1} / {matches.length}</span>
            <button type="button" className="tw-control" onClick={() => selectAdjacent(1)}>
              {ui("dashboard.next")}<ChevronRight size={14} aria-hidden="true" />
            </button>
          </div>}
            <SubTaskDetail key={`${selectedId}:${reviewSubmissionId ?? ""}`} task={task}
              id={selectedId} reviewSubmissionId={reviewSubmissionId} panelId={panel} active={active}
              refreshKey={subTaskDetailRefreshKey(selected, task.status, task.currentUserPermission, rosterRevision)}
              rosterRevision={rosterRevision}
              parentLocked={parentLocked} disabled={disabled || list.loading || Boolean(list.error)}
              reload={list.reload} refreshParent={refreshParent} draft={drafts[selectedId] ?? ""}
              setDraft={value => setDrafts(current => ({ ...current, [selectedId]: value }))}
              selectedFiles={fileDrafts[selectedId] ?? []}
              setSelectedFiles={value => setFileDrafts(current => ({ ...current, [selectedId]: value }))}
              feedbackFor={revision => feedback[`${selectedId}:${revision}`] ?? ""}
              saveFeedback={(revision, value) => setFeedback(current => ({ ...current, [`${selectedId}:${revision}`]: value }))}
              onWorkflowTransition={(kind) => triggerTransition(selectedId, kind)}
              onClose={() => { restore.current = selectedId; select(null); }}
              onDeleted={() => { restore.current = "heading"; select(null); setNotice(uiText("feedback.childDeleted")); }} />
        </div>}
      </div>
    )}
    {active && selectedId != null && !selected && !list.loading && !list.error && <p className="tw-notice" role="status">{ui("subtasks.missing")}<button className="tw-inline-action" type="button" onClick={() => select(null)}>{ui("common.dismiss")}</button></p>}
    {active && createOpen && <SubTaskFieldsDialog seed={seed} assignment={{ task, revision: `${list.key}:${rosterRevision}` }} state={{
      busy: createBusy, blocked: !canCreate || disabled || list.loading,
      error: createError || (!canCreate ? uiText("feedback.childClosed") : ""),
      onClose: () => setCreateOpen(false), opener: createButton, fallback: heading,
    }} onSave={(fields, userId) => void create(fields, userId)} />}
  </section>;
}
