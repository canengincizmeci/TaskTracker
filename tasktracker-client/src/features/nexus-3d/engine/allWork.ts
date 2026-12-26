import { useEffect, useMemo, useState } from "react";
import { getWorkDashboardTasks } from "../../../api/workDashboardService";
import type { PagedWorkTasks, WorkTaskListItem, WorkTaskQuery } from "../../../types/workDashboard";
import { getAuthGeneration } from "../../../utils/authStorage";
import { validationContract } from "../../../validation/contract.generated";
import { workItemId } from "../../task-universe/types";

const { maxPageSize, maxPageOffset } = validationContract;
const lastPage = (size: number) => 1 + Math.floor(maxPageOffset / size);
const maxRows = lastPage(maxPageSize) * maxPageSize;
const autoRows = 5 * maxPageSize;
const empty: WorkTaskListItem[] = [];

export type AllWork = {
  items: WorkTaskListItem[];
  status: "idle" | "confirm" | "loading" | "ready" | "error" | "limit";
  total: number;
  loaded: number;
  retry: () => void;
  pageFor: (id: string) => number | undefined;
};

class ChangedResults extends Error {}

function consistent(result: PagedWorkTasks, request: WorkTaskQuery, total: number) {
  const { page, pageSize } = request;
  const offset = (page - 1) * pageSize;
  return Number.isSafeInteger(total) && total >= 0 && result.totalCount === total &&
    page === result.page && pageSize === result.pageSize &&
    Number.isSafeInteger(pageSize) && pageSize >= 1 && pageSize <= maxPageSize &&
    Number.isSafeInteger(page) && page >= 1 && offset <= maxPageOffset &&
    result.totalPages === Math.min(lastPage(pageSize), Math.ceil(total / pageSize)) &&
    result.items.length === Math.min(total - offset, pageSize);
}

// Only the dashboard's authorized query determines membership and order.
// Each request has its own database snapshot. Reject gaps, shifted overlaps or
// repeats rather than silently presenting a partial set as the entire horizon.
export async function collectWork(
  query: WorkTaskQuery, visible: PagedWorkTasks, signal: AbortSignal,
  progress: (loaded: number) => void, load = getWorkDashboardTasks,
) {
  const total = visible.totalCount;
  if (total > maxRows || !consistent(visible, query, total)) throw new ChangedResults();
  const generation = getAuthGeneration();
  const controller = new AbortController();
  const abort = () => controller.abort();
  const check = () => {
    if (signal.aborted || controller.signal.aborted || generation !== getAuthGeneration()) {
      throw new DOMException("Loading stopped", "AbortError");
    }
  };
  const rows = new Array<WorkTaskListItem>(total);
  const indices = new Map<string, number>();
  const merge = (part: PagedWorkTasks) => {
    const start = (part.page - 1) * part.pageSize;
    part.items.forEach((item, i) => {
      const id = workItemId(item);
      const index = start + i;
      const previous = rows[index];
      if ((indices.has(id) && indices.get(id) !== index) ||
          (previous && (id !== workItemId(previous) || previous.version !== item.version ||
            previous.latestSubmissionId !== item.latestSubmissionId))) throw new ChangedResults();
      indices.set(id, index);
      rows[index] = item;
    });
  };
  check();
  merge(visible);
  // For two pages fetch only the missing one. Larger sets use batches of 100,
  // skipping any batch already covered by the dashboard (e.g. the final page).
  const size = visible.totalPages <= 2 ? query.pageSize : maxPageSize;
  const start = (visible.page - 1) * visible.pageSize;
  let cursor = 0;
  const worker = async () => {
    while (cursor < total) {
      check();
      const offset = cursor;
      cursor += size;
      if (offset >= start && Math.min(offset + size, total) <= start + visible.items.length) continue;
      const request = { ...query, pageSize: size, page: 1 + offset / size };
      const timeout = setTimeout(abort, 30_000);
      try {
        const part = await load(request, controller.signal);
        check();
        if (!consistent(part, request, total)) throw new ChangedResults();
        merge(part);
        progress(indices.size);
      } finally {
        clearTimeout(timeout);
      }
    }
  };
  signal.addEventListener("abort", abort);
  try {
    await Promise.all([worker(), worker()]);
    check();
    if (indices.size !== total) throw new ChangedResults();
    return rows;
  } finally {
    signal.removeEventListener("abort", abort);
    abort();
  }
}

type Report = {
  key: symbol;
  loaded: number;
  items?: WorkTaskListItem[];
  error?: "changed" | "network";
};

export function useAllWork(
  enabled: boolean, query: WorkTaskQuery, page: PagedWorkTasks | null, refresh?: () => void,
): AllWork {
  const snapshot = useMemo(() => ({ page, generation: getAuthGeneration() }), [page]);
  const current = snapshot.generation === getAuthGeneration() ? snapshot.page : null;
  const source = useMemo(() => enabled && current && current.page === query.page &&
    current.pageSize === query.pageSize ? { key: Symbol(), query, page: current } : null,
  [enabled, query, current]);
  const [approval, approve] = useState<symbol>();
  const [report, publish] = useState<Report>();
  if (report && report.key !== source?.key) publish(undefined);
  const result = report?.key === source?.key ? report : undefined;
  const total = current?.totalCount ?? 0;
  const local = current?.items ?? empty;
  const status = !source ? "idle" : total > maxRows ? "limit" :
    total > autoRows && approval !== source.key ? "confirm" :
    result?.error ? "error" : total <= local.length || result?.items ? "ready" : "loading";

  useEffect(() => {
    if (!source || status !== "loading") return;
    const controller = new AbortController();
    const { key, page, query } = source;
    const send = (data: Omit<Report, "key">) => {
      if (!controller.signal.aborted && snapshot.generation === getAuthGeneration()) publish({ key, ...data });
    };
    // Let a pending filter change, unmount or StrictMode replay cancel before any I/O.
    const start = setTimeout(() => {
      if (snapshot.generation !== getAuthGeneration()) return;
      collectWork(query, page, controller.signal, loaded => send({ loaded })).then(
        items => send({ items, loaded: items.length }),
        reason => send({ loaded: page.items.length, error: reason instanceof ChangedResults ? "changed" : "network" }),
      );
    }, 0);
    return () => { clearTimeout(start); controller.abort(); };
  }, [source, status, snapshot]);

  const items = result?.items ?? local;
  const offset = result?.items ? 0 : query.page - 1;
  const pageFor = useMemo(() => {
    const pages = new Map<string, number>();
    items.forEach((item, i) => {
      const page = offset + 1 + Math.floor(i / query.pageSize);
      if (page <= lastPage(query.pageSize)) pages.set(workItemId(item), page);
    });
    return (id: string) => pages.get(id);
  }, [items, offset, query.pageSize]);

  const retry = () => {
    if (status === "confirm") approve(source?.key);
    if (status === "error") {
      if (result?.error === "changed" && refresh) refresh();
      else publish(undefined);
    }
  };
  return { items, status, total, loaded: result?.loaded ?? local.length, pageFor, retry };
}
