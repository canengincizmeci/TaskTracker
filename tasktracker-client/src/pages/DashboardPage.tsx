import {
  ArrowRight, CalendarDays, ChevronDown, CircleHelp, ClipboardCheck, ClockAlert,
  Columns3, List, Mail, Orbit, Plus, RefreshCw, Search, SlidersHorizontal, UserRound, Users, X, Mountain,
} from "lucide-react";
import { workItemId } from "../features/task-universe/types";
import { prefersReducedMotion } from "../features/nexus-3d/webglSupport";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { uiText, useUiText, type UiKey } from "../i18n/uiText";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { FormEvent } from "react";
import { Link, useLocation, useNavigate, useSearchParams } from "react-router-dom";
import { getWorkDashboardSummary, getWorkDashboardTasks } from "../api/workDashboardService";
import { errorMessage } from "../api/errorMessage";
import { trackFeatureUsed, trackSearchResults } from "../analytics/productAnalytics";
import DashboardWorkItem from "../components/DashboardWorkItem";
import WorkViews from "../components/WorkViews";
import LoadingSpinner from "../components/LoadingSpinner";
import NexusTaskUniverse from "../features/nexus-3d/NexusTaskUniverse";
import { useAllWork } from "../features/nexus-3d/engine/allWork";
import { normalizeText, textCapacityIssue } from "../validation/text";
import { validationContract } from "../validation/contract.generated";
import type {
  PagedWorkTasks,
  WorkDashboardSummary,
  WorkDueFilter,
  WorkScope,
  WorkSort,
  WorkTaskPriority,
  WorkTaskQuery,
  WorkTaskListItem,
  WorkTaskStatus,
} from "../types/workDashboard";

const scopes: { value: WorkScope; label: UiKey }[] = [
  { value: "all", label: "work.scopeAll" },
  { value: "owned", label: "work.scopeOwned" },
  { value: "assigned", label: "work.scopeAssigned" },
  { value: "shared", label: "work.scopeShared" },
];

const statuses: { value: WorkTaskStatus; label: UiKey }[] = [
  { value: "Pending", label: "work.statusPending" },
  { value: "InProgress", label: "work.statusInProgress" },
  { value: "InReview", label: "work.statusInReview" },
  { value: "Completed", label: "work.statusCompleted" },
  { value: "Cancelled", label: "work.statusCancelled" },
];

const priorities: WorkTaskPriority[] = ["Low", "Medium", "High", "Critical"];

const dueFilters: { value: WorkDueFilter; label: UiKey }[] = [
  { value: "all", label: "work.dateAll" },
  { value: "overdue", label: "work.dateOverdue" },
  { value: "today", label: "work.dateToday" },
  { value: "soon", label: "work.dateSoon" },
  { value: "none", label: "work.dateNone" },
];

const sorts: { value: WorkSort; label: UiKey }[] = [
  { value: "due", label: "work.sortDue" },
  { value: "priority", label: "work.sortPriority" },
  { value: "recent", label: "work.sortRecent" },
  { value: "reviewAge", label: "work.sortReviewAge" },
];

const validScope = new Set<WorkScope>(scopes.map(({ value }) => value));
const validStatus = new Set<WorkTaskStatus>(statuses.map(({ value }) => value));
const validPriority = new Set<WorkTaskPriority>(priorities);
const validDue = new Set<WorkDueFilter>(dueFilters.map(({ value }) => value));
const validSort = new Set<WorkSort>(sorts.map(({ value }) => value));

function valueOrDefault<T extends string>(value: string | null, valid: Set<T>, fallback: T): T {
  return value && valid.has(value as T) ? value as T : fallback;
}

function readPage(value: string | null) {
  if (!value || !/^\d+$/.test(value)) return 1;
  const page = Number(value);
  const maxPage = 1 + Math.floor(validationContract.maxPageOffset / validationContract.defaultPageSize);
  return Number.isSafeInteger(page) && page >= 1 && page <= maxPage ? page : 1;
}

function isOverdue(task: WorkTaskListItem) {
  if (!task.dueDate || task.status === "Completed" || task.status === "Cancelled") return false;
  const today = new Date();
  const localToday = new Date(today.getFullYear(), today.getMonth(), today.getDate());
  const [year, month, day] = task.dueDate.split("-").map(Number);
  return new Date(year, month - 1, day) < localToday;
}

export default function DashboardPage() {
  const ui = useUiText();
  const t = useTranslation("dashboard");
  const { language } = useLocale();
  const location = useLocation();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const [successMessage] = useState(() => {
    const state = location.state as { successMessage?: unknown } | null;
    return typeof state?.successMessage === "string" ? state.successMessage : "";
  });
  const [materializedTitle] = useState(() => {
    const state = location.state as { materializedTitle?: unknown } | null;
    return typeof state?.materializedTitle === "string" ? state.materializedTitle : "";
  });

  const scope = valueOrDefault(searchParams.get("scope"), validScope, "all");
  const search = normalizeText(searchParams.get("search") ?? "");
  const status = valueOrDefault<WorkTaskStatus | "">(
    searchParams.get("status"),
    new Set<WorkTaskStatus | "">([...validStatus, ""]),
    ""
  );
  const priority = valueOrDefault<WorkTaskPriority | "">(
    searchParams.get("priority"),
    new Set<WorkTaskPriority | "">([...validPriority, ""]),
    ""
  );
  const due = valueOrDefault(searchParams.get("due"), validDue, "all");
  const sort = valueOrDefault(searchParams.get("sort"), validSort, "due");
  const page = readPage(searchParams.get("page"));

  const [quickTitle, setQuickTitle] = useState("");
  const [filtersOpen, setFiltersOpen] = useState(
    Boolean(status || priority || due !== "all" || sort !== "due")
  );
  const [guideOpen, setGuideOpen] = useState(false);
  const [capture, setCapture] = useState(false);
  const [board, setBoard] = useState(false);
  const [horizon, setHorizon] = useState(false);
  const [selectedId, select] = useState("");
  const [showMap, setShowMap] = useState(() => {
    try { return localStorage.getItem("tasktracker.map") !== "hidden"; } catch { return true; }
  });
  function toggleMap(open: boolean) {
    setShowMap(open);
    try { localStorage.setItem("tasktracker.map", open ? "visible" : "hidden"); } catch { /* session only */ }
  }

  const [summary, setSummary] = useState<WorkDashboardSummary | null>(null);
  const [summaryLoading, setSummaryLoading] = useState(true);
  const [summaryRefreshing, setSummaryRefreshing] = useState(false);
  const [summaryFailure, setSummaryFailure] = useState("");
  const summaryRequestId = useRef(0);

  const [work, setWork] = useState<PagedWorkTasks | null>(null);
  const [shownQuery,setShownQuery] = useState<WorkTaskQuery>();
  const revealAfterLoad = useRef<{id:string;page:number} | null>(null);
  const [workLoading, setWorkLoading] = useState(true);
  const [workFailure, setWorkFailure] = useState("");
  const workRequestId = useRef(0);
  const lastTrackedSearchRef = useRef("");
  const invalidateWorkRequests = useCallback(() => { workRequestId.current++; }, []);

  useEffect(() => {
    if (!successMessage) return;
    navigate(`${location.pathname}${location.search}`, { replace: true, state: null });
  }, [location.pathname, location.search, navigate, successMessage]);

  const query = useMemo<WorkTaskQuery>(() => ({
    scope,
    ...(search ? { search } : {}),
    ...(status ? { status } : {}),
    ...(priority ? { priority } : {}),
    due,
    sort,
    page,
    pageSize: validationContract.defaultPageSize,
  }), [due, page, priority, scope, search, sort, status]);

  const updateQuery = useCallback((changes: Partial<{
    scope: WorkScope;
    search: string;
    status: WorkTaskStatus | "";
    priority: WorkTaskPriority | "";
    due: WorkDueFilter;
    sort: WorkSort;
    page: number;
  }>, replace = false) => {
    if (
      changes.scope !== undefined ||
      changes.status !== undefined ||
      changes.priority !== undefined ||
      changes.due !== undefined ||
      changes.sort !== undefined
    ) {
      trackFeatureUsed("task_filter");
    }
    const next = { scope, search, status, priority, due, sort, page, ...changes };
    const params = new URLSearchParams();
    if (next.scope !== "all") params.set("scope", next.scope);
    if (normalizeText(next.search)) params.set("search", normalizeText(next.search));
    if (next.status) params.set("status", next.status);
    if (next.priority) params.set("priority", next.priority);
    if (next.due !== "all") params.set("due", next.due);
    if (next.sort !== "due") params.set("sort", next.sort);
    if (next.page > 1) params.set("page", String(next.page));
    setSearchParams(params, { replace });
  }, [due, page, priority, scope, search, setSearchParams, sort, status]);

  const loadSummary = useCallback(async (initial = false) => {
    const currentRequest = ++summaryRequestId.current;
    if (initial) {
      setSummaryLoading(true);
      setSummaryFailure("");
    } else setSummaryRefreshing(true);
    try {
      const data = await getWorkDashboardSummary();
      if (currentRequest !== summaryRequestId.current) return;
      setSummary(data);
      setSummaryFailure("");
    } catch (reason: unknown) {
      if (currentRequest !== summaryRequestId.current) return;
      setSummaryFailure(errorMessage(reason, uiText("dashboard.summaryLoadFailed")));
    } finally {
      if (currentRequest === summaryRequestId.current) {
        setSummaryLoading(false);
        setSummaryRefreshing(false);
      }
    }
  }, []);

  const loadWork = useCallback(async () => {
    const currentRequest = ++workRequestId.current;
    setWorkLoading(true);
    setWorkFailure("");
    try {
      const data = await getWorkDashboardTasks(query);
      if (currentRequest !== workRequestId.current) return;
      const lastPage = Math.max(1, data.totalPages);
      if (query.page > lastPage) {
        updateQuery({ page: lastPage }, true);
        return;
      }
      setWork(data);
      setShownQuery(query);
      if (query.search && query.search !== lastTrackedSearchRef.current) {
        lastTrackedSearchRef.current = query.search;
        trackSearchResults("tasks", data.totalCount);
      } else if (!query.search) {
        lastTrackedSearchRef.current = "";
      }
    } catch (reason: unknown) {
      if (currentRequest !== workRequestId.current) return;
      setWorkFailure(errorMessage(reason, uiText("dashboard.workLoadFailed")));
    } finally {
      if (currentRequest === workRequestId.current) setWorkLoading(false);
    }
  }, [query, updateQuery]);

  const planning = showMap && horizon && !workLoading && !workFailure && shownQuery===query;
  const allWork=useAllWork(planning,query,work,loadWork);
  useEffect(()=>{
    const pending=revealAfterLoad.current;
    if(!pending || shownQuery!==query || !work || workLoading)return;
    revealAfterLoad.current=null;
    if(work.page===pending.page && work.items.some(row=>workItemId(row)===pending.id))revealRow(pending.id);
  },[shownQuery,query,work,workLoading]);

  useEffect(() => {
    const initial = window.setTimeout(() => { void loadSummary(true); }, 0);
    const refresh = () => { void loadSummary(); };
    window.addEventListener("focus", refresh);
    return () => {
      window.clearTimeout(initial);
      window.removeEventListener("focus", refresh);
    };
  }, [loadSummary]);

  useEffect(() => {
    const request = window.setTimeout(() => { void loadWork(); }, 0);
    const refresh = () => { void loadWork(); };
    window.addEventListener("focus", refresh);
    return () => {
      window.clearTimeout(request);
      window.removeEventListener("focus", refresh);
      invalidateWorkRequests();
    };
  }, [invalidateWorkRequests, loadWork]);

  useEffect(() => {
    const handleShortcut = (event: KeyboardEvent) => {
      if (event.key !== "/" || event.metaKey || event.ctrlKey || event.altKey) return;
      const target = event.target as HTMLElement | null;
      if (target && (target.tagName === "INPUT" || target.tagName === "TEXTAREA" || target.tagName === "SELECT" || target.isContentEditable)) {
        return;
      }
      const searchInput = document.getElementById("dashboard-search") as HTMLInputElement | null;
      if (searchInput) {
        event.preventDefault();
        searchInput.focus();
      }
    };
    window.addEventListener("keydown", handleShortcut);
    return () => window.removeEventListener("keydown", handleShortcut);
  }, []);

  const validationText = useTranslation("validation");
  const [searchIssue, setSearchIssue] = useState<ReturnType<typeof textCapacityIssue>>();
  const submitSearch = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const draft = String(data.get("search") ?? "");
    const issue = textCapacityIssue(draft, "search");
    setSearchIssue(issue);
    if (!issue) updateQuery({ search: draft, page: 1 });
  };

  const quickIssue = textCapacityIssue(quickTitle,"taskTitle");
  const handleQuickCapture = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const trimmed = normalizeText(quickTitle);
    if (quickIssue) return;
    navigate(trimmed ? `/tasks/create-task?title=${encodeURIComponent(trimmed)}` : "/tasks/create-task");
  };

  const allClear = summary !== null && Object.values(summary).every((c) => c === 0);
  const filtersActive = Boolean(search || status || priority || due !== "all");
  const secondaryFiltersCount = [status, priority, due !== "all" ? due : "", sort !== "due" ? sort : ""].filter(Boolean).length;
  const resultStart = work && work.totalCount > 0 ? (work.page - 1) * work.pageSize + 1 : 0;
  const resultEnd = work ? Math.min(work.page * work.pageSize, work.totalCount) : 0;
  const todayLabel = formatDate(new Date(), { weekday: "long", month: "short", day: "numeric" }, language);

  const groupedWork = useMemo(() => {
    const groups = {
      attention: [] as WorkTaskListItem[],
      active: [] as WorkTaskListItem[],
      awaiting: [] as WorkTaskListItem[],
      recent: [] as WorkTaskListItem[],
    };
    for (const task of work?.items ?? []) {
      const terminal = task.status === "Completed" || task.status === "Cancelled";
      if (terminal) groups.recent.push(task);
      else if (task.nextAction !== "View" || isOverdue(task)) groups.attention.push(task);
      else if (
        (task.isOwned && task.assigneeUserId != null && task.assigneeUserId !== task.ownerId) ||
        (task.isAssigned && task.status === "InReview")
      ) {
        groups.awaiting.push(task);
      } else {
        groups.active.push(task);
      }
    }
    return groups;
  }, [work]);

  const sections = board ? statuses.map(({value,label}) => ({
    id:value, title:ui(value === "InReview" ? "atlas.review" : label), hint:"",
    items:work?.items.filter(task => task.status === value) ?? [],
  })) : [
    {id:"attention", title:ui("dashboard.attention"), hint:ui("dashboard.attentionHint"), items:groupedWork.attention},
    {id:"active", title:ui("dashboard.active"), hint:ui("dashboard.activeHint"), items:groupedWork.active},
    {id:"others", title:ui("dashboard.others"), hint:ui("dashboard.othersHint"), items:groupedWork.awaiting},
    {id:"recent", title:ui("dashboard.recent"), hint:"", items:groupedWork.recent},
  ];
  const newUser = allClear && work?.totalCount === 0 && !filtersActive && scope === "all";
  function revealRow(id: string) {
    const row = document.querySelector<HTMLElement>(`[data-work-item="${id}"]`);
    if (!row) return;
    const group = row.closest("details");
    if (group) group.open = true;
    row.querySelector<HTMLElement>("h3 a")?.focus({preventScroll:true});
    row.scrollIntoView({behavior:prefersReducedMotion() ? "instant" : "smooth", block:"center"});
  }
  const locate = (id: string) => {
    select(id);
    setHorizon(false);
    toggleMap(true);
    window.requestAnimationFrame(() => {
      const node = document.querySelector<HTMLElement>(`#work-map [data-node="${id}"]`);
      node?.focus({ preventScroll:true });
      node?.scrollIntoView({behavior:prefersReducedMotion() ? "instant" : "smooth", block:"center"});
    });
  };
  const selected = work?.items.find(task => workItemId(task) === selectedId)
    ?? work?.items.find(task => task.subTaskId == null && materializedTitle && task.title.trim().toLowerCase() === materializedTitle.trim().toLowerCase())
    ?? work?.items[0];

  return (
    <main className="page dashboard-page">
      <div className="work-desk">
        {successMessage && <p className="success-message" role="status">{successMessage}</p>}
        <header className="desk-head">
          <div className="desk-title">
            <h1 id="dashboard-work-heading">{ui("dashboard.myWork")}</h1>
            <span><CalendarDays size={15}/>{todayLabel}</span>
          </div>
          <div className="desk-actions">
            <button type="button" className="desk-day" aria-pressed={horizon && showMap}
              title={ui("horizon.plan")} aria-label={ui("horizon.plan")} onClick={()=>{
                setHorizon(!horizon || !showMap);
                toggleMap(true);
              }}>
              <Mountain size={16}/><span>{ui("horizon.plan")}</span>
            </button>
            <button type="button" aria-label={ui("desk.guideToggle")} title={ui("desk.guideToggle")}
              aria-expanded={guideOpen} onClick={() => setGuideOpen(!guideOpen)}><CircleHelp size={18}/></button>
            <button type="button" disabled={summaryRefreshing || workLoading} aria-label={ui("dashboard.refresh")}
              title={ui("dashboard.refresh")} onClick={() => {void loadSummary(); void loadWork();}}>
              <RefreshCw size={17} className={summaryRefreshing ? "is-spinning" : ""}/>
            </button>
            <div className="desk-create">
              <Link to="/tasks/create-task"><Plus size={18}/>{ui("nav.quickCreate")}</Link>
              <button type="button" aria-label={ui("atlas.quick")} title={ui("atlas.quick")}
                aria-expanded={capture} onClick={() => setCapture(!capture)}><ChevronDown size={16}/></button>
            </div>
          </div>
          <div className="desk-signals" aria-label={ui("dashboard.pulse")}>
            {summaryLoading && !summary && <span>{ui("dashboard.summaryLoading")}</span>}
            {summaryFailure && <button type="button" onClick={() => void loadSummary(true)}>{summaryFailure} · {ui("common.retry")}</button>}
            {summary && <>
              <Link to="/dashboard?scope=assigned"><UserRound size={15}/><b>{summary.assignedToMeCount}</b>{ui("dashboard.assigned")}</Link>
              <Link to="/dashboard?scope=owned&status=InReview&sort=reviewAge"><ClipboardCheck size={15}/><b>{summary.awaitingMyReviewCount}</b>{ui("dashboard.awaitingMine")}</Link>
              <Link to="/dashboard?due=overdue"><ClockAlert size={15}/><b>{summary.overdueCount}</b>{ui("dashboard.overdue")}</Link>
              {summary.pendingTaskInvitationsCount > 0 && <Link to="/tasks/invitations"><Mail size={15}/><b>{summary.pendingTaskInvitationsCount}</b>{ui("inbox.invites")}</Link>}
              {summary.pendingWorkspaceInvitationsCount > 0 && <Link to="/workspaces"><Users size={15}/><b>{summary.pendingWorkspaceInvitationsCount}</b>{ui("inbox.workspaceInvites")}</Link>}
            </>}
          </div>
        </header>
        {(capture || newUser) && <form className="desk-capture" onSubmit={handleQuickCapture}>
          <Plus size={18}/><input autoFocus={capture} value={quickTitle} onChange={e => setQuickTitle(e.target.value)}
            aria-label={ui("desk.quickCapturePlaceholder")} placeholder={ui("atlas.quickHint")}
            onKeyDown={e => { if (e.key === "Escape") setCapture(false); }}/>
          {quickIssue && <small role="alert" className="validation-count-issue">
            {validationText(quickIssue, {max:validationContract.fields.taskTitle.max})}
          </small>}
          <button className="primary-button" type="submit" aria-label={ui("common.createTask")}><ArrowRight size={17}/></button>
        </form>}
        {guideOpen && <section className="desk-guide" aria-label={ui("desk.guideToggle")}>
          {([1,2,3] as const).map(i => <div key={i}>
            <strong>{ui(`desk.guideStep${i}Title`)}</strong><p>{ui(`desk.guideStep${i}Body`)}</p>
          </div>)}
          <p>{ui("atlas.hint")} {ui("atlas.timerHelp")}</p>
        </section>}
        {showMap && <NexusTaskUniverse
          tasks={work?.items ?? []}
          horizonKey={JSON.stringify([scope,search,status,priority,due,sort])}
          allWork={planning ? allWork : undefined}
          horizon={horizon}
          onHorizon={setHorizon}
          selectedId={horizon && selectedId ? selectedId : selected ? workItemId(selected) : ""}
          onHorizonLocate={(id,page)=>{
            select(id);
            if(page===work?.page){revealRow(id);return;}
            revealAfterLoad.current={id,page};
            updateQuery({page});
          }}
          onLocate={revealRow}
          onSelect={select}
          onHide={() => toggleMap(false)}
          page={work && work.totalPages > 1 ? work.page : undefined}
          materializedTitle={materializedTitle}
          activeStatus={status}
          activePriority={priority}
          onPriorityFilter={priority => updateQuery({priority, page:1})}
          onStatusFilter={status => updateQuery({status, page:1})}
        />}

        <section className="desk-toolbar" aria-labelledby="dashboard-work-heading">
          <div className="desk-toolbar__row">
            <div className="dashboard-scope-tabs" role="group" aria-label={ui("dashboard.scope")}>
              {scopes.map((item) => (
                <button
                  key={item.value}
                  type="button"
                  className={scope === item.value ? "dashboard-scope-tab dashboard-scope-tab--active" : "dashboard-scope-tab"}
                  aria-pressed={scope === item.value}
                  onClick={() => updateQuery({ scope: item.value, page: 1 })}
                >
                  {ui(item.label)}
                  {scope === item.value && work && <b>{work.totalCount}</b>}
                </button>
              ))}
            </div>

            <form className="desk-search" onSubmit={submitSearch}>
              <div className="desk-search-box">
              <button type="submit" aria-label={ui("common.search")}><Search size={16}/></button>
              <input
                key={search}
                id="dashboard-search"
                name="search"
                type="search"
                defaultValue={search}
                placeholder={ui("dashboard.search")}
                title={ui("dashboard.queryHint")}
                aria-label={ui("dashboard.search")}
                onChange={() => setSearchIssue(undefined)}
                aria-invalid={!!searchIssue}
                aria-describedby={searchIssue ? "dashboard-search-validation" : undefined}
              />
              {!search && <kbd>/</kbd>}
              {search && (
                <button
                  type="button"
                  aria-label={ui("dashboard.clear")}
                  onClick={() => { setSearchIssue(undefined); updateQuery({ search: "", page: 1 }); }}
                >
                  <X size={14}/>
                </button>
              )}
              </div>
              <WorkViews query={query} apply={updateQuery} />
              <button
                type="button"
                className="desk-filters-toggle"
                aria-label={ui("desk.filtersToggle")}
                aria-expanded={filtersOpen}
                onClick={() => setFiltersOpen((prev) => !prev)}
              >
                <SlidersHorizontal size={15}/><span>{ui("desk.filtersToggle")}</span>{secondaryFiltersCount > 0 ? ` (${secondaryFiltersCount})` : ""}
              </button>
              <div className="desk-views">
                <button type="button" title={ui("atlas.list")} aria-label={ui("atlas.list")} aria-pressed={!board} onClick={() => setBoard(false)}><List size={17}/></button>
                <button type="button" title={ui("atlas.board")} aria-label={ui("atlas.board")} aria-pressed={board} onClick={() => setBoard(true)}><Columns3 size={16}/></button>
              </div>
              {!showMap && <button type="button" className="desk-filters-toggle" title={ui("nexus.show3DSpace")} aria-label={ui("nexus.show3DSpace")} onClick={() => toggleMap(true)}><Orbit size={17}/></button>}
            </form>
          </div>

          {searchIssue && (
            <small id="dashboard-search-validation" className="validation-count-issue" role="alert">
              {validationText(searchIssue, { max: validationContract.fields.search.max })}
            </small>
          )}

          {!filtersOpen && secondaryFiltersCount>0 && <div className="desk-active-filters" role="group" aria-label={ui("desk.filtersToggle")}>
            {status && <button type="button" onClick={()=>updateQuery({status:"",page:1})}>
              {ui(`work.status${status}`)}<X size={12}/></button>}
            {priority && <button type="button" onClick={()=>updateQuery({priority:"",page:1})}>
              {ui(`priority.${priority}`)}<X size={12}/></button>}
            {due!=="all" && <button type="button" onClick={()=>updateQuery({due:"all",page:1})}>
              {ui(dueFilters.find(option=>option.value===due)!.label)}<X size={12}/></button>}
            {sort!=="due" && <button type="button" onClick={()=>updateQuery({sort:"due",page:1})}>
              {ui(sorts.find(option=>option.value===sort)!.label)}<X size={12}/></button>}
          </div>}
          <div className="dashboard-filter-grid" hidden={!filtersOpen}>
            <label>
              {ui("common.status")}
              <select
                value={status}
                onChange={(event) => updateQuery({ status: event.target.value as WorkTaskStatus | "", page: 1 })}
              >
                <option value="">{ui("work.allStatuses")}</option>
                {statuses.map((item) => <option key={item.value} value={item.value}>{ui(item.label)}</option>)}
              </select>
            </label>
            <label>
              {ui("common.priority")}
              <select
                value={priority}
                onChange={(event) => updateQuery({ priority: event.target.value as WorkTaskPriority | "", page: 1 })}
              >
                <option value="">{ui("work.allPriorities")}</option>
                {priorities.map((item) => <option key={item} value={item}>{ui(`priority.${item}`)}</option>)}
              </select>
            </label>
            <label>
              {ui("common.due")}
              <select
                value={due}
                onChange={(event) => updateQuery({ due: event.target.value as WorkDueFilter, page: 1 })}
              >
                {dueFilters.map((item) => <option key={item.value} value={item.value}>{ui(item.label)}</option>)}
              </select>
            </label>
            <label>
              {ui("dashboard.sort")}
              <select
                value={sort}
                onChange={(event) => updateQuery({ sort: event.target.value as WorkSort, page: 1 })}
              >
                {sorts.map((item) => <option key={item.value} value={item.value}>{ui(item.label)}</option>)}
              </select>
            </label>
            {(filtersActive || sort !== "due") && (
              <button
                type="button"
                className="dashboard-clear-filters"
                onClick={() => updateQuery({ search: "", status: "", priority: "", due: "all", sort: "due", page: 1 })}
              >
                {ui("dashboard.clearFilters")}
              </button>
            )}
          </div>
        </section>

        <div className="dashboard-work__results" aria-live="polite" hidden={!workLoading && (work?.totalPages ?? 0) < 2}>
          <span>
            {work
              ? work.totalCount === 0
                ? ui("dashboard.noItems")
                : t("showing", { start: resultStart, end: resultEnd, total: work.totalCount })
              : ui("dashboard.loadingResults")}
          </span>
          {workLoading && work && <span className="dashboard-work__updating">{ui("dashboard.refreshing")}</span>}
        </div>

        {workLoading && !work && (
          <div className="dashboard-work-state">
            <LoadingSpinner text={ui("dashboard.workLoading")} />
          </div>
        )}

        {workFailure && !work && (
          <section className="dashboard-work-state dashboard-work-state--error" role="alert">
            <h3>{ui("dashboard.loadFailed")}</h3>
            <p>{workFailure}</p>
            <button type="button" className="primary-button" onClick={() => void loadWork()}>
              {ui("common.retry")}
            </button>
          </section>
        )}

        {workFailure && work && (
          <div className="dashboard-refresh-error" role="alert">
            <span>{workFailure} {ui("dashboard.previousShown")}</span>
            <button type="button" onClick={() => void loadWork()}>{ui("common.retry")}</button>
          </div>
        )}

        {work && work.items.length > 0 && (
          <div className={board ? "desk-board" : "desk-list"} aria-busy={workLoading}>
            {sections.filter(({items}) => items.length).map(({id,title,hint,items}) =>
              <details key={id} className="desk-group" data-kind={id}
                open={id !== "recent" || sections.every(s => s.id === "recent" || !s.items.length) || selected?.status === "Completed" || selected?.status === "Cancelled"}>
                <summary title={hint}><ChevronDown size={15}/><h2>{title}</h2><b>{items.length}</b></summary>
                <div className="desk-items">
                  {items.map(task => (
                    <DashboardWorkItem key={workItemId(task)}
                      task={task} selected={showMap && task === selected && (!horizon || !selectedId || workItemId(task)===selectedId)} locate={locate}
                      related={showMap && selected?.taskId === task.taskId && task !== selected} />
                  ))}
                </div>
              </details>)}
          </div>
        )}

        {work && !workLoading && work.items.length === 0 && (
          <section className="dashboard-work-empty">
            <h3>
              {newUser ? ui("atlas.empty") : search
                ? ui("dashboard.noSearchMatch")
                : scope === "assigned" && !filtersActive
                  ? ui("dashboard.noAssignedWork")
                  : ui("dashboard.noViewMatch")}
            </h3>
            <p>{filtersActive ? ui("dashboard.clearSearchHint") : ui("dashboard.emptyWorkHint")}</p>
            <div>
              {filtersActive && (
                <button
                  type="button"
                  className="secondary-button"
                  onClick={() => updateQuery({ search: "", status: "", priority: "", due: "all", sort: "due", page: 1 })}
                >
                  {ui("dashboard.clearFilters")}
                </button>
              )}
              {scope === "all" && !filtersActive && (
                <Link className="primary-button" to="/tasks/create-task">
                  {ui("dashboard.createCapital")}
                </Link>
              )}
            </div>
          </section>
        )}

        {work && work.totalPages > 1 && (
          <nav className="dashboard-pagination" aria-label={ui("dashboard.pages")}>
            <button
              type="button"
              className="secondary-button"
              disabled={workLoading || page <= 1}
              onClick={() => updateQuery({ page: page - 1 })}
            >
              {ui("dashboard.previous")}
            </button>
            <span>{t("page", { page: work.page, total: work.totalPages })}</span>
            <button
              type="button"
              className="secondary-button"
              disabled={workLoading || page >= work.totalPages}
              onClick={() => updateQuery({ page: page + 1 })}
            >
              {ui("dashboard.next")}
            </button>
          </nav>
        )}
      </div>
    </main>
  );
}
