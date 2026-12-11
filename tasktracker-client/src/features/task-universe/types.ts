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
  detailPath: string;
};

export function toUniverseNodes(tasks: WorkTaskListItem[]): UniverseNode[] {
  return tasks.map((item) => ({
    id: `${item.taskId}:${item.subTaskId ?? "task"}`,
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
    detailPath:
      item.subTaskId == null
        ? `/tasks/task-detail/${item.taskId}`
        : subTaskLink(item.taskId, item.subTaskId, item.nextAction === "Review" ? item.latestSubmissionId : null),
  }));
}
