export function subTaskLink(taskId: number, subTaskId: number, submissionId?: number | null) {
  const path = `/tasks/task-detail/${taskId}?subtask=${subTaskId}`;
  return submissionId == null ? path : `${path}&submission=${submissionId}`;
}

export function parentAllowsSubTaskChanges(status: string) {
  return status === "Pending" || status === "InProgress";
}

export function isOpenSubTask(status: string) {
  return status === "Pending" || status === "InProgress" || status === "InReview";
}
