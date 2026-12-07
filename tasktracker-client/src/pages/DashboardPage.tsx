import { useLocale, useTranslation } from "../i18n/localeContext";
import { uiText, useUiText, type UiKey } from "../i18n/uiText";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { FormEvent } from "react";
import { Link, useLocation, useNavigate, useSearchParams } from "react-router-dom";
import { getWorkDashboardSummary, getWorkDashboardTasks } from "../api/workDashboardService";
import { errorMessage } from "../api/errorMessage";
import { trackFeatureUsed, trackSearchResults } from "../analytics/productAnalytics";
import DashboardSummaryCard from "../components/DashboardSummaryCard";
import DashboardWorkItem from "../components/DashboardWorkItem";
import LoadingSpinner from "../components/LoadingSpinner";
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

function DashboardTaskSection({ title, description, tasks, kind = "standard" }: {
  title: string;
  description: string;
  tasks: WorkTaskListItem[];
  kind?: "attention" | "standard";
}) {
  if (tasks.length === 0) return null;
  return <section className={`dashboard-task-section dashboard-task-section--${kind}`}
    aria-labelledby={`dashboard-${title.toLowerCase().replaceAll(" ", "-")}`}>
    <header><div><h3 id={`dashboard-${title.toLowerCase().replaceAll(" ", "-")}`}>{title}</h3>
      <p>{description}</p></div><span>{tasks.length}</span></header>
    <div className="dashboard-work-list">{tasks.map((task) =>
      <DashboardWorkItem key={`${task.taskId}:${task.subTaskId ?? "task"}:${task.latestSubmissionId ?? ""}`} task={task} />)}</div>
  </section>;
}

export default function DashboardPage() {
  const ui = useUiText();
  const t = useTranslation("dashboard");
  const { language } = useLocale();
  const count = (name: "active" | "review" | "late" | "invitation", value: number) =>
    t(`${name}${new Intl.PluralRules(language).select(value) === "one" ? "One" : "Other"}`, { count: value });
  const location = useLocation();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const [successMessage] = useState(() => {
    const state = location.state as { successMessage?: unknown } | null;
    return typeof state?.successMessage === "string" ? state.successMessage : "";
  });
  const scope = valueOrDefault(searchParams.get("scope"), validScope, "all");
  const search = normalizeText(searchParams.get("search") ?? "");
  const status = valueOrDefault<WorkTaskStatus | "">(searchParams.get("status"),
    new Set<WorkTaskStatus | "">([...validStatus, ""]), "");
  const priority = valueOrDefault<WorkTaskPriority | "">(searchParams.get("priority"),
    new Set<WorkTaskPriority | "">([...validPriority, ""]), "");
  const due = valueOrDefault(searchParams.get("due"), validDue, "all");
  const sort = valueOrDefault(searchParams.get("sort"), validSort, "due");
  const page = readPage(searchParams.get("page"));

  const [summary, setSummary] = useState<WorkDashboardSummary | null>(null);
  const [summaryLoading, setSummaryLoading] = useState(true);
  const [summaryRefreshing, setSummaryRefreshing] = useState(false);
  const [summaryFailure, setSummaryFailure] = useState("");
  const summaryRequestId = useRef(0);

  const [work, setWork] = useState<PagedWorkTasks | null>(null);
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

  const allClear = summary !== null && Object.values(summary).every((count) => count === 0);
  const filtersActive = Boolean(search || status || priority || due !== "all");
  const resultStart = work && work.totalCount > 0 ? (work.page - 1) * work.pageSize + 1 : 0;
  const resultEnd = work ? Math.min(work.page * work.pageSize, work.totalCount) : 0;
  const groupedWork = useMemo(() => {
    const groups = { attention: [] as WorkTaskListItem[], active: [] as WorkTaskListItem[],
      awaiting: [] as WorkTaskListItem[], recent: [] as WorkTaskListItem[] };
    for (const task of work?.items ?? []) {
      const terminal = task.status === "Completed" || task.status === "Cancelled";
      if (terminal) groups.recent.push(task);
      else if (task.nextAction !== "View" || isOverdue(task)) groups.attention.push(task);
      else if ((task.isOwned && task.assigneeUserId != null && task.assigneeUserId !== task.ownerId) ||
        (task.isAssigned && task.status === "InReview")) groups.awaiting.push(task);
      else groups.active.push(task);
    }
    return groups;
  }, [work]);

  return (
    <main className="page public-page dashboard-page">
      <section className="dashboard-shell">
        {successMessage && <p className="success-message" role="status">{successMessage}</p>}
        <div className="dashboard-command-layout">
        <section className="dashboard-work" aria-labelledby="dashboard-work-heading">
          <header className="dashboard-work__header">
            <div><h1 id="dashboard-work-heading">{ui("dashboard.myWork")}</h1>
              <p>{ui("dashboard.summary")}</p></div>
            <div className="dashboard-work__header-actions">
              <div className="dashboard-scope-tabs" role="group" aria-label={ui("dashboard.scope")}>
                {scopes.map((item) => <button key={item.value} type="button"
                  className={scope === item.value ? "dashboard-scope-tab dashboard-scope-tab--active" : "dashboard-scope-tab"}
                  aria-pressed={scope === item.value}
                  onClick={() => updateQuery({ scope: item.value, page: 1 })}>{ui(item.label)}</button>)}
              </div>
              <Link className="primary-button" to="/tasks/create-task"><span aria-hidden="true">＋</span> {ui("common.newTask")}</Link>
            </div>
          </header>

          <form className="dashboard-work-controls" onSubmit={submitSearch}>
            <div className="dashboard-search-control">
              <label htmlFor="dashboard-search">{ui("dashboard.search")}</label>
              <div><input key={search} id="dashboard-search" name="search" type="search"
                defaultValue={search} placeholder={ui("dashboard.queryHint")} onChange={() => setSearchIssue(undefined)}
                aria-invalid={!!searchIssue} aria-describedby={searchIssue ? "dashboard-search-validation" : undefined} />
                <button type="submit" className="secondary-button">{ui("common.search")}</button>
                {search && <button type="button" className="dashboard-text-button"
                  onClick={() => { setSearchIssue(undefined); updateQuery({ search: "", page: 1 }); }}>{ui("dashboard.clear")}</button>}
              </div>
              {searchIssue && <small id="dashboard-search-validation" className="validation-count-issue" role="alert">
                {validationText(searchIssue, { max: validationContract.fields.search.max })}
              </small>}
            </div>

            <div className="dashboard-filter-grid">
              <label>{ui("common.status")}<select value={status}
                onChange={(event) => updateQuery({ status: event.target.value as WorkTaskStatus | "", page: 1 })}>
                <option value="">{ui("work.allStatuses")}</option>
                {statuses.map((item) => <option key={item.value} value={item.value}>{ui(item.label)}</option>)}
              </select></label>
              <label>{ui("common.priority")}<select value={priority}
                onChange={(event) => updateQuery({ priority: event.target.value as WorkTaskPriority | "", page: 1 })}>
                <option value="">{ui("work.allPriorities")}</option>
                {priorities.map((item) => <option key={item} value={item}>{ui(`priority.${item}`)}</option>)}
              </select></label>
              <label>{ui("common.due")}<select value={due}
                onChange={(event) => updateQuery({ due: event.target.value as WorkDueFilter, page: 1 })}>
                {dueFilters.map((item) => <option key={item.value} value={item.value}>{ui(item.label)}</option>)}
              </select></label>
              <label>{ui("dashboard.sort")}<select value={sort}
                onChange={(event) => updateQuery({ sort: event.target.value as WorkSort, page: 1 })}>
                {sorts.map((item) => <option key={item.value} value={item.value}>{ui(item.label)}</option>)}
              </select></label>
            </div>

            {filtersActive && <button type="button" className="dashboard-clear-filters"
              onClick={() => updateQuery({ search: "", status: "", priority: "", due: "all", page: 1 })}>{ui("dashboard.clearFilters")}            </button>}
          </form>

          <div className="dashboard-work__results" aria-live="polite">
            <span>{work ? work.totalCount === 0 ? ui("dashboard.noItems") :
              t("showing", { start: resultStart, end: resultEnd, total: work.totalCount }) : ui("dashboard.loadingResults")}</span>
            {workLoading && work && <span className="dashboard-work__updating">{ui("dashboard.refreshing")}</span>}
          </div>

          {workLoading && !work && <div className="dashboard-work-state">
            <LoadingSpinner text={ui("dashboard.workLoading")} />
          </div>}

          {workFailure && !work && <section className="dashboard-work-state dashboard-work-state--error" role="alert">
            <h3>{ui("dashboard.loadFailed")}</h3><p>{workFailure}</p>
            <button type="button" className="primary-button" onClick={() => void loadWork()}>{ui("common.retry")}</button>
          </section>}

          {workFailure && work && <div className="dashboard-refresh-error" role="alert">
            <span>{workFailure} {ui("dashboard.previousShown")}</span>
            <button type="button" onClick={() => void loadWork()}>{ui("common.retry")}</button>
          </div>}

          {work && work.items.length > 0 && <div className="dashboard-work-sections" aria-busy={workLoading}>
            <DashboardTaskSection title={ui("dashboard.attention")} description={ui("dashboard.attentionHint")}
              tasks={groupedWork.attention} kind="attention" />
            <DashboardTaskSection title={ui("dashboard.active")} description={ui("dashboard.activeHint")}
              tasks={groupedWork.active} />
            <DashboardTaskSection title={ui("dashboard.others")} description={ui("dashboard.othersHint")}
              tasks={groupedWork.awaiting} />
            {groupedWork.recent.length > 0 && <details className="dashboard-recent">
              <summary>{ui("dashboard.recent")} <span>{groupedWork.recent.length}</span></summary>
              <div className="dashboard-work-list">{groupedWork.recent.map((task) =>
                <DashboardWorkItem key={`${task.taskId}:${task.subTaskId ?? "task"}:${task.latestSubmissionId ?? ""}`} task={task} />)}</div>
            </details>}
          </div>}

          {work && !workLoading && work.items.length === 0 && <section className="dashboard-work-empty">
            <h3>{search ? ui("dashboard.noSearchMatch") : scope === "assigned" && !filtersActive ?
              ui("dashboard.noAssignedWork") : ui("dashboard.noViewMatch")}</h3>
            <p>{filtersActive ? ui("dashboard.clearSearchHint") :
              ui("dashboard.emptyWorkHint")}</p>
            <div>
              {filtersActive && <button type="button" className="secondary-button"
                onClick={() => updateQuery({ search: "", status: "", priority: "", due: "all", page: 1 })}>{ui("dashboard.clearFilters")}              </button>}
              {scope === "all" && !filtersActive && <Link className="primary-button" to="/tasks/create-task">{ui("dashboard.createCapital")}</Link>}
            </div>
          </section>}

          {work && work.totalPages > 1 && <nav className="dashboard-pagination" aria-label={ui("dashboard.pages")}>
            <button type="button" className="secondary-button" disabled={workLoading || page <= 1}
              onClick={() => updateQuery({ page: page - 1 })}>{ui("dashboard.previous")}</button>
            <span>{t("page", { page: work.page, total: work.totalPages })}</span>
            <button type="button" className="secondary-button" disabled={workLoading || page >= work.totalPages}
              onClick={() => updateQuery({ page: page + 1 })}>{ui("dashboard.next")}</button>
          </nav>}
        </section>

        <aside className="dashboard-pulse" aria-labelledby="dashboard-attention-heading">
          <header className="dashboard-pulse__header">
            <div><span className="dashboard-section-number">02</span>
              <h2 id="dashboard-attention-heading">{ui("dashboard.pulse")}</h2></div>
            {summary && <button type="button" className="dashboard-icon-button" disabled={summaryRefreshing || workLoading}
              aria-label={ui("dashboard.refresh")} title={ui("dashboard.refresh")} onClick={() => { void loadSummary(); void loadWork(); }}>
              <span aria-hidden="true" className={summaryRefreshing ? "is-spinning" : ""}>↻</span>
            </button>}
          </header>
          <p className="dashboard-pulse__intro">{ui("dashboard.signals")}</p>

          {summaryLoading && !summary && <div className="dashboard-state" aria-live="polite">
            <LoadingSpinner text={ui("dashboard.summaryLoading")} />
          </div>}

          {summaryFailure && !summary && <section className="dashboard-state dashboard-state--error" role="alert">
            <div><h3>{ui("dashboard.unavailable")}</h3><p>{summaryFailure}</p></div>
            <button type="button" className="secondary-button" onClick={() => void loadSummary(true)}>{ui("common.retry")}</button>
          </section>}

          {summary && <>
            {summaryFailure && <div className="dashboard-refresh-error" role="alert">
              <span>{summaryFailure}</span><button type="button" onClick={() => void loadSummary()}>{ui("common.retry")}</button>
            </div>}
            <div className="dashboard-summary-grid">
              <DashboardSummaryCard title={ui("dashboard.assigned")} count={summary.assignedToMeCount}
                description={summary.assignedToMeCount === 0 ? ui("dashboard.noActive") : count("active", summary.assignedToMeCount)}
                tone="assigned" to="/dashboard?scope=assigned" />
              <DashboardSummaryCard title={ui("dashboard.awaitingMine")} count={summary.awaitingMyReviewCount}
                description={summary.awaitingMyReviewCount === 0 ? ui("dashboard.noSubmissions") : count("review", summary.awaitingMyReviewCount)}
                tone="review" to="/dashboard?scope=owned&status=InReview&sort=reviewAge" />
              <DashboardSummaryCard title={ui("dashboard.overdue")} count={summary.overdueCount}
                description={summary.overdueCount === 0 ? ui("dashboard.onSchedule") : count("late", summary.overdueCount)}
                tone="overdue" to="/dashboard?due=overdue" />
              <DashboardSummaryCard title={ui("inbox.invites")} count={summary.pendingTaskInvitationsCount}
                description={summary.pendingTaskInvitationsCount === 0 ? ui("dashboard.noResponses") : count("invitation", summary.pendingTaskInvitationsCount)}
                tone="invitation" to="/tasks/invitations" />
              <DashboardSummaryCard title={ui("inbox.workspaceInvites")} count={summary.pendingWorkspaceInvitationsCount}
                description={summary.pendingWorkspaceInvitationsCount === 0 ? ui("dashboard.noResponses") : count("invitation", summary.pendingWorkspaceInvitationsCount)}
                tone="invitation" to="/workspaces" />
            </div>
            {allClear && <div className="dashboard-all-clear">
              <span aria-hidden="true">✓</span><div><strong>{ui("dashboard.clearAlerts")}</strong><p>{ui("dashboard.noAlerts")}</p></div>
            </div>}
          </>}

          <div className="dashboard-pulse__footer">
            <Link to="/notifications"><span>{ui("dashboard.openInbox")}</span><span aria-hidden="true">→</span></Link>
            <Link to="/workspaces"><span>{ui("dashboard.browse")}</span><span aria-hidden="true">→</span></Link>
          </div>
        </aside>
        </div>
      </section>
    </main>
  );
}
