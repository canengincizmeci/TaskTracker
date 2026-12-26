import { isAxiosError } from "axios";
import axiosClient from "../api/axiosClient";
import { errorMessage } from "../api/errorMessage";
import type { Task } from "../types/task";
import type { SubTask } from "../types/subTask";
import { getAuthGeneration } from "../utils/authStorage";
import type { FocusBlock } from "./focusPlan";
import { focusPlanLimit } from "./focusSession";

export type SavedBlock = Pick<FocusBlock, "path" | "minutes" | "seconds">;
type Target = { task: number; child?: number; submission?: number };

// Local storage is untrusted. Only accept the exact routes emitted by the
// task map and inspector, using the API's positive Int32 identifiers.
function parsePath(path: unknown): Target | undefined {
  if (typeof path !== "string") return;
  const match = /^\/tasks\/task-detail\/([1-9]\d{0,9})(?:\?subtask=([1-9]\d{0,9})(?:&submission=([1-9]\d{0,9}))?)?$/.exec(path);
  if (!match || match.slice(1).some(value => Number(value) > 2147483647)) return;
  return {
    task: Number(match[1]),
    child: match[2] ? Number(match[2]) : undefined,
    submission: match[3] ? Number(match[3]) : undefined,
  };
}

export function isPlanPath(path: unknown): path is string {
  return !!parsePath(path);
}

// TaskRequest/get-task still uses 400 for missing and denied tasks.
const unavailableMessages = new Set([
  "Yetkiniz Yok", "You do not have permission to perform this action.", "Bu işlemi yapma yetkiniz yok.",
  "Veri bulunamadı", "The requested record was not found.", "İstenen kayıt bulunamadı.",
]);
function unavailable(error: unknown) {
  const status = isAxiosError(error) ? error.response?.status : undefined;
  return status === 403 || status === 404 || status === 410 ||
    (status === 400 && unavailableMessages.has(errorMessage(error, "")));
}

function childTitle(item: SubTask, submission?: number) {
  if (submission == null) return item.title;
  if (item.status !== "InReview" || item.capabilities?.canReview !== true) return;

  // CurrentSubmissionId can be null when several people are awaiting review.
  // Never substitute another person's submission or a later revision.
  if (item.currentSubmissionId != null && item.currentSubmissionId !== submission) return;
  let name: string | null;
  if (item.participants?.length) {
    const person = item.participants.find(p => p.status === "InReview" && p.latestSubmissionId === submission);
    if (!person) return;
    name = person.userName;
  } else {
    if (item.currentSubmissionId !== submission) return;
    name = item.assigneeUserName;
  }
  return name ? item.title + " · " + name : item.title;
}

type Entry = Target & { block: SavedBlock; index: number };

// These are permission-checked reads, scoped to this invocation. The child
// projection already includes pending revision IDs, so no files or submission
// contents need to be downloaded to check a saved review.
async function readChildren(entries: Entry[], signal?: AbortSignal) {
  const {task, child} = entries[0];
  const options = {signal, timeout: 10000};
  const url = `/TaskRequest/${task}/subtasks`;
  const single = entries.every(entry => entry.child === child);
  const items = single
    ? [(await axiosClient.get<SubTask>(`${url}/${child}`, options)).data]
    : (await axiosClient.get<SubTask[]>(url, options)).data;
  if (!Array.isArray(items) || items.some(item => item?.taskRequestId !== task || typeof item.title !== "string")) {
    throw new Error("Invalid subtask response");
  }
  return entries.map(entry => {
    const item = items.find(row => row.id === entry.child);
    return item && childTitle(item, entry.submission);
  });
}

export async function resolvePlan(saved: readonly SavedBlock[], signal?: AbortSignal) {
  const generation = getAuthGeneration();
  function checkSession() {
    if (signal?.aborted || generation !== getAuthGeneration()) {
      throw new DOMException("Plan verification cancelled", "AbortError");
    }
  }
  checkSession();
  const groups = new Map<number, Entry[]>();
  const seen = new Set<string>();
  const resolved: FocusBlock[] = [];
  let failed = 0;
  saved.slice(0, focusPlanLimit).forEach((block, index) => {
    const target = parsePath(block?.path);
    if (!target || seen.has(block.path) ||
      !Number.isInteger(block.minutes) || block.minutes < 1 || block.minutes > 90 ||
      !Number.isInteger(block.seconds) || block.seconds < 0 || block.seconds > block.minutes * 60) return;
    seen.add(block.path);
    const group = groups.get(target.task) ?? [];
    group.push({...target, block, index});
    groups.set(target.task, group);
  });

  function accept({index, block: {path, minutes, seconds}}: Entry, title?: string) {
    if (title) resolved[index] = {path, title, minutes, seconds};
  }

  // Limit concurrent requests and retain the original order even when the
  // same child appears at several points in the plan.
  const pending = groups.values();
  async function worker() {
    for (const entries of pending) {
      checkSession();
      const parent = entries.find(entry => entry.child == null);
      const children = entries.filter(entry => entry.child != null);
      let remaining = entries.length;
      try {
        if (parent) {
          const {data} = await axiosClient.get<Task>(`/TaskRequest/get-task/${parent.task}`, {signal, timeout: 10000});
          if (data?.id !== parent.task || typeof data.title !== "string") throw new Error("Invalid task response");
          if (data.canView === false || data.activity === false) continue;
          accept(parent, data.title);
          remaining--;
          if (data.canViewParticipants === false) continue;
        }
        if (children.length) {
          checkSession();
          const titles = await readChildren(children, signal);
          children.forEach((entry, i) => accept(entry, titles[i]));
        }
      } catch (error) {
        checkSession();
        if (!unavailable(error)) failed += remaining;
      }
    }
  }
  await Promise.all(Array.from({length: Math.min(groups.size, 3)}, worker));
  checkSession();
  const blocks = resolved.filter(Boolean);
  return {blocks, unavailable: saved.length - blocks.length - failed, failed};
}
