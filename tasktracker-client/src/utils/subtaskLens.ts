import type { SubTask, SubTaskStatus } from "../types/subTask";
import type { Language } from "../i18n/language";
import { isOpenSubTask } from "./subTaskWorkflow";

export const subtaskColors: Record<SubTaskStatus, string> = {
  Pending: "#ffb86d", InProgress: "#61e3ff", InReview: "#bfa3ff",
  Completed: "#bdff6c", Cancelled: "#fb7185",
};
export const stages = Object.keys(subtaskColors) as SubTaskStatus[];
export type Lens = {
  query: string;
  stage: SubTaskStatus | "open" | "all" | "due";
  order: "created" | "deadline" | "priority";
  actionable: boolean;
  person: number | null;
};
export const defaultLens: Lens = {query:"", stage:"all", order:"created", actionable:false, person:null};
const rank = { Critical:0, High:1, Medium:2, Low:3 };
export const unassigned = 0;
type Person = {id:number; name:string; total:number; open:number; counts:Record<SubTaskStatus,number>};

// Group by stable user identity. Older work has a single assignee, newer work
// can have different progress and pending submissions for each participant.
export function assignments(item: SubTask) {
  return item.participants?.length ? item.participants : [{
    userId:item.assigneeUserId ?? unassigned, userName:item.assigneeUserName ?? "", status:item.status,
    latestSubmissionId:item.currentSubmissionId,
  }];
}

export function participantStatus(item: SubTask, status: SubTaskStatus) {
  return isOpenSubTask(item.status) ? status : item.status;
}

export function reviewTarget(item: SubTask | undefined, person: number | null, locked: boolean) {
  if (!item || locked || !item.capabilities?.canReview || item.status !== "InReview" || !person) return;
  return assignments(item).find(p => p.userId === person && p.status === "InReview")?.latestSubmissionId ?? undefined;
}

export function localDay(date: Date) {
  return [date.getFullYear(),String(date.getMonth()+1).padStart(2,"0"),String(date.getDate()).padStart(2,"0")].join("-");
}

export function lensResults(items: SubTask[], lens: Lens, locked: boolean, language: Language, today: string, viewerId: number | null) {
  const roster = new Map<number, Person>();
  const needle = lens.query.trim().toLocaleLowerCase(language);
  const matches: SubTask[] = [];
  let actionableCount = 0;
  for (const item of items) {
    const people = assignments(item);
    for (const p of people) {
      const person = roster.get(p.userId) ?? {
        id:p.userId, name:p.userName, total:0, open:0,
        counts:{Pending:0, InProgress:0, InReview:0, Completed:0, Cancelled:0},
      };
      const status = participantStatus(item, p.status);
      person.total++;
      person.counts[status]++;
      if (isOpenSubTask(status)) person.open++;
      roster.set(p.userId, person);
    }
    if (needle && ![item.title, item.description, ...people.map(p => p.userName)]
      .some(s => s?.toLocaleLowerCase(language).includes(needle))) continue;
    const person = people.find(p => p.userId === lens.person);
    if (lens.person !== null && !person) continue;
    const stage = person ? participantStatus(item, person.status) : item.status;
    const open = isOpenSubTask(stage);
    if (lens.stage === "open" ? !open : lens.stage === "due"
      ? !open || !item.dueDate || item.dueDate.slice(0,10) > today
      : lens.stage !== "all" && lens.stage !== stage) continue;
    const can = locked ? null : item.capabilities;
    const ownWork = !person || !person.userId || person.userId === viewerId;
    const actionable = open && ((ownWork && (can?.canStart || can?.canSubmit || can?.canComplete)) ||
      (can?.canReview && (!person || person.status === "InReview")));
    if (actionable) actionableCount++;
    if (lens.actionable && !actionable) continue;
    // Only for rendering the projection. The inspector always receives the original.
    matches.push(stage === item.status ? item : {...item, status: stage});
  }
  const byDue = (a:SubTask, b:SubTask) => !a.dueDate ? Number(!!b.dueDate) : !b.dueDate ? -1
    : a.dueDate.slice(0,10).localeCompare(b.dueDate.slice(0,10));
  const byRank = (a:SubTask, b:SubTask) => rank[a.priority]-rank[b.priority];
  if (lens.order === "deadline") matches.sort((a,b) => byDue(a,b) || byRank(a,b));
  if (lens.order === "priority") matches.sort((a,b) => byRank(a,b) || byDue(a,b));
  return {
    matches, actionableCount, person: lens.person === null ? undefined : roster.get(lens.person),
    roster:[...roster.values()].sort((a,b) => b.open-a.open || b.total-a.total || a.name.localeCompare(b.name,language)),
  };
}
