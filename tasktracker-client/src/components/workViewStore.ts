import type { AuthContextType } from "../context/authContextValue";
import type { WorkTaskQuery, WorkTaskPriority, WorkTaskStatus } from "../types/workDashboard";
import { decodeJwt } from "../utils/jwtHelper";

export type Filters = Pick<WorkTaskQuery, "scope" | "due" | "sort"> & {
  status: WorkTaskStatus | "";
  priority: WorkTaskPriority | "";
  search: string;
};

export type View = {name: string; filters: Filters};
export const defaultFilters: Filters = {scope:"all", due:"all", sort:"due", status:"", priority:"", search:""};

export function filtersFromQuery({scope,due,sort,status,priority,search}: WorkTaskQuery): Filters {
  return {scope,due,sort,status:status ?? "", priority:priority ?? "", search:search ?? ""};
}

export function matches(a: Filters, b: Filters) {
  return a.scope===b.scope && a.search===b.search && a.status===b.status
    && a.priority===b.priority && a.due===b.due && a.sort===b.sort;
}

// The auth context outlives route changes but is replaced on logout or account change.
// Keep search views, including their labels, only for that object's lifetime.
const temporary = new WeakMap<AuthContextType, View[]>();

export function viewKey(auth: AuthContextType) {
  if (!auth.token) return;
  const claims = decodeJwt(auth.token);
  const id = claims?.["http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier"] ?? claims?.sub;
  if (typeof id !== "string" && typeof id !== "number") return;
  if (/^[1-9]\d*$/.test(String(id))) return "tasktracker.views.v1."+id;
}

function readView(value: unknown): View[] {
  if (!value || typeof value !== "object" || !("name" in value) || !("filters" in value)) return [];
  const { name, filters } = value;
  if (typeof name !== "string" || !name.trim() || name.length>40 || !filters || typeof filters !== "object") return [];
  const {scope,due,sort,status,priority,search} = filters as Filters;
  if (search ||
    !["all","assigned","owned","shared"].includes(scope) ||
    !["all","overdue","today","soon","none"].includes(due) ||
    !["due","priority","recent","reviewAge"].includes(sort) ||
    !["","Pending","InProgress","InReview","Completed","Cancelled"].includes(status) ||
    !["","Low","Medium","High","Critical"].includes(priority)) return [];
  return [{name,filters:{scope,due,sort,status,priority,search:""}}];
}

export function loadViews(auth: AuthContextType) {
  const key = viewKey(auth);
  const memory = temporary.get(auth) ?? [];
  if (key) {
    try {
      const stored: unknown = JSON.parse(localStorage.getItem(key) || "[]");
      const saved = Array.isArray(stored) ? stored.flatMap(readView) : [];
      return {views:[...memory, ...saved], persistent:true};
    } catch { /* storage disabled or malformed */ }
  }
  return {views:memory, persistent:false};
}

export function saveViews(auth: AuthContextType, views: View[], persistent: boolean) {
  const key = viewKey(auth);
  if (persistent && key) {
    const prefs = views.filter(view => !view.filters.search);
    try {
      if (prefs.length) localStorage.setItem(key, JSON.stringify(prefs));
      else localStorage.removeItem(key);
    } catch { return false; }
    temporary.set(auth, views.filter(view => view.filters.search));
  } else temporary.set(auth, views);
  return true;
}
