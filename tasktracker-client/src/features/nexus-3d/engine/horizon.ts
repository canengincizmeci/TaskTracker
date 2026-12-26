import type { WorkTaskListItem } from "../../../types/workDashboard";
import { focusTitle, workItemPath } from "../../task-universe/types";
import { validationContract } from "../../../validation/contract.generated";

// Due dates are calendar days. Keeping the day index independent of the
// clock means that the spring and autumn DST transitions still have 7 ticks.
export function dayIndex(date: string) {
  return Date.parse(date.slice(0,10)+"T00:00:00Z") / 86400000;
}

export function dayString(day: number) {
  return new Date(day * 86400000).toISOString().split("T")[0];
}

export function validDraftDay(value: string | null, today: string) {
  return value && /^\d{4}-\d{2}-\d{2}$/.test(value) && value >= today
    && value <= validationContract.lastTaskDueDate && Number.isFinite(dayIndex(value))
    && dayString(dayIndex(value)) === value ? value : null;
}

const urgency = {Critical:0, High:1, Medium:2, Low:3};
export type WindowFilter = "all" | "late" | "unscheduled" | {start:number; end:number};
export type Deadline = {task: WorkTaskListItem; day: number | null};

export function orderDeadlines(items: readonly WorkTaskListItem[], today: number): Deadline[] {
  const dayBand = (day: number | null) => day == null ? 4 : day < today ? 0 :
    day === today ? 1 : day < today+7 ? 2 : 3;
  return items.filter(task => task.status !== "Completed" && task.status !== "Cancelled")
    .map(task => ({task,day:task.dueDate ? dayIndex(task.dueDate) : null}))
    .sort((a,b) =>
      Number(a.task.nextAction === "View") - Number(b.task.nextAction === "View")
      || dayBand(a.day) - dayBand(b.day)
      || urgency[a.task.priority] - urgency[b.task.priority]
      || (a.day ?? 0) - (b.day ?? 0)
    );
}

export function inWindow(row: Deadline, today: number, filter: WindowFilter) {
  if (filter === "all") return true;
  if (filter === "unscheduled") return row.day === null;
  if (row.day === null) return false;
  return filter === "late" ? row.day < today : row.day >= filter.start && row.day <= filter.end;
}

export function horizonDays(rows: Deadline[], start: number) {
  const days = Array.from({length:7}, (_,index) => {
    const day = start+index;
    const tasks = rows.filter(row => row.day === day);
    return {day, count: tasks.length, critical: tasks.some(row => row.task.priority === "Critical")};
  });
  const max = Math.max(2, ...days.map(d => d.count));
  return days.map(d => ({...d, level:d.count ? .20+.80*d.count/max : 0}));
}

export function nextActions(rows: Deadline[], taken: readonly {path:string}[], limit: number) {
  const paths = new Set(taken.map(t => t.path));
  const result: {path:string; title:string}[] = [];
  for (const {task} of rows) {
    if (result.length >= limit) break;
    if (task.nextAction === "View") continue;
    const path = workItemPath(task);
    if (paths.has(path)) continue;
    result.push({path, title:focusTitle(task)});
    paths.add(path);
  }
  return result;
}
