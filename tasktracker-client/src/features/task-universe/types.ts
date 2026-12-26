import { subTaskLink } from "../../utils/subTaskWorkflow";
import type { WorkTaskListItem, WorkTaskPriority, WorkTaskStatus } from "../../types/workDashboard";

export type UniverseNode = {
  id: string;
  taskId: number;
  subTaskId: number | null;
  parentTitle: string | null;
  title: string;
  description: string;
  category: string;
  status: WorkTaskStatus;
  priority: WorkTaskPriority;
  dueDate: string | null;
  assigneeName: string;
  ownerName: string;
  assignedTo: string | null;
  detailPath: string;
  focusTitle: string;
};

export function workItemId(item: WorkTaskListItem) {
  // A review page can contain multiple assignees' submissions for one child.
  const identity = `${item.taskId}:${item.subTaskId ?? "task"}`;
  return item.subTaskId != null && item.assigneeUserId != null
    ? `${identity}:${item.assigneeUserId}` : identity;
}

export function workItemPath(item: WorkTaskListItem) {
  return item.subTaskId == null
    ? `/tasks/task-detail/${item.taskId}`
    : subTaskLink(item.taskId, item.subTaskId, item.nextAction === "Review" ? item.latestSubmissionId : null);
}

export function focusTitle(item: WorkTaskListItem) {
  return item.subTaskId!=null && item.nextAction==="Review" && item.assigneeUserName
    ? item.title+" · "+item.assigneeUserName : item.title;
}

export function toUniverseNodes(tasks: WorkTaskListItem[]): UniverseNode[] {
  return tasks.map((item) => ({
    id: workItemId(item),
    taskId: item.taskId,
    subTaskId: item.subTaskId,
    parentTitle: item.parentTitle,
    title: item.title,
    description: item.description,
    category: item.category,
    status: item.status,
    priority: item.priority,
    dueDate: item.dueDate,
    assigneeName: item.assigneeUserName ?? item.ownerUserName,
    ownerName: item.ownerUserName,
    assignedTo: item.assigneeUserName,
    detailPath: workItemPath(item),
    focusTitle: focusTitle(item),
  }));
}
