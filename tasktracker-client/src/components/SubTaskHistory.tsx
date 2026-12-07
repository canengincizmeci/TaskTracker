import { useLocale, useTranslation } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { useUiText, type UiKey } from "../i18n/uiText";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import type { SubTaskActivity, SubTaskSubmission } from "../types/subTask";
import type { TaskAttachment } from "../types/taskAttachment";
import { AttachmentChips } from "./TaskFileControls";

const activityLabels: Readonly<Partial<Record<string, UiKey>>> = {
  TaskCreated: "subActivity.TaskCreated",
  TaskDetailsUpdated: "subActivity.TaskDetailsUpdated",
  UserAssigned: "subActivity.UserAssigned",
  UserUnassigned: "subActivity.UserUnassigned",
  WorkStarted: "subActivity.WorkStarted",
  SubmissionCreated: "subActivity.SubmissionCreated",
  ChangesRequested: "subActivity.ChangesRequested",
  SubmissionApproved: "subActivity.SubmissionApproved",
  TaskCompleted: "subActivity.TaskCompleted",
  TaskCancelled: "subActivity.TaskCancelled",
  TaskReopened: "subActivity.TaskReopened",
  ResponsibilityReset: "subActivity.ResponsibilityReset",
};

function When({ value }: { value: string }) {
  const { language } = useLocale();
  return <time dateTime={value}>{formatDate(value, { dateStyle: "medium", timeStyle: "short" }, language)}</time>;
}

export function SubTaskRevision({ item, files, download }: {
  item: SubTaskSubmission; files: TaskAttachment[]; download: (file: TaskAttachment) => Promise<void>;
}) {
  const ui = useUiText();
  const revisionFiles = files.filter(file => file.subTaskSubmissionId === item.id);
  return <div className="wf-revision-body">
    <p className="st-muted">{item.submittedByUserName || ui("subActivity.assignee")} · <When value={item.createdAt} /></p>
    {item.content && <p className="wf-summary">{item.content}</p>}
    <AttachmentChips files={revisionFiles} download={download} />
    {(item.deliveryFileCount ?? 0) > revisionFiles.length &&
      <p className="st-muted">{ui("subtasks.loadingFiles")}</p>}
    {item.review && <div className={`wf-verdict${item.review.decision === "Approved" ? " wf-verdict--approved" : ""}`}>
      <strong>{item.review.decision === "Approved" ? ui("subtasks.approvedState") : ui("subActivity.changes")}</strong>
      <span>{item.review.reviewerUserName || ui("subActivity.reviewer")} · <When value={item.review.createdAt} /></span>
      {item.review.feedback && <p>{item.review.feedback}</p>}
    </div>}
  </div>;
}

export default function SubTaskHistory({ submissions, activities, files, download }: {
  submissions: SubTaskSubmission[]; activities: SubTaskActivity[]; files: TaskAttachment[];
  download: (file: TaskAttachment) => Promise<void>;
}) {
  const ui = useUiText();
  const taskStatusLabel = useTaskStatusLabel();
  const t = useTranslation("subtasks");
  const revisions = new Map(submissions.map(item => [item.id, item.participantRevision ?? item.revisionNumber]));
  return <div className="st-history">
    <details>
      <summary>{ui("subtasks.history")} <span>({submissions.length})</span></summary>
      {submissions.length === 0 ? <p className="st-muted">{ui("subtasks.emptyHistory")}</p> : submissions.map(item =>
        <details className="wf-history-entry" key={item.id}>
          <summary><strong>{item.submittedByUserName ? `${item.submittedByUserName} · ` : ""}{ui("common.revision")} {item.participantRevision ?? item.revisionNumber}</strong><span>{item.review?.decision === "Approved" ?
            ui("subtasks.approvedState") : item.review ? ui("subActivity.changes") : ui("subActivity.submitted")}</span></summary>
          <SubTaskRevision item={item} files={files} download={download} />
        </details>)}
    </details>
    <details>
      <summary>{ui("subtasks.activity")}</summary>
      {activities.length === 0 ? <p className="st-muted">{ui("subtasks.emptyActivity")}</p> :
        <ol className="st-events">{activities.slice().reverse().map(item => {
          const revision = item.submissionId == null ? undefined : revisions.get(item.submissionId);
          return <li key={item.id}>
            <div><strong>{item.actorUserName || ui("subActivity.actor")}</strong> {ui(Object.hasOwn(activityLabels, item.activityType) ? activityLabels[item.activityType] ?? "subActivity.Unknown" : "subActivity.Unknown")}
              {item.targetUserName && ` (${item.targetUserName})`}{revision != null && " · " + t("revision", { revision })}
              {item.fromStatus && item.toStatus && <small>{taskStatusLabel(item.fromStatus)} → {taskStatusLabel(item.toStatus)}</small>}</div>
            <When value={item.createdAt} />
          </li>;
        })}</ol>}
    </details>
  </div>;
}
