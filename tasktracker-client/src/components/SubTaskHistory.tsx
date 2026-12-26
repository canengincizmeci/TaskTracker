import { useLocale, useTranslation } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { useUiText, type UiKey } from "../i18n/uiText";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import type { SubTaskActivity, SubTaskSubmission } from "../types/subTask";
import type { TaskAttachment } from "../types/taskAttachment";
import { AttachmentChips } from "./TaskFileControls";
import RevisionOrbit from "./RevisionOrbit";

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

function isSelfReviewSubmission(item: SubTaskSubmission): boolean {
  return Boolean(
    item.review &&
    (item.review.isSelfReview ??
      (item.review.reviewerUserId != null &&
       item.submittedByUserId != null &&
       item.review.reviewerUserId === item.submittedByUserId))
  );
}

export function SubTaskRevision({ item, files, download }: {
  item: SubTaskSubmission; files: TaskAttachment[]; download: (file: TaskAttachment) => Promise<void>;
}) {
  const ui = useUiText();
  const revisionFiles = files.filter(file => file.subTaskSubmissionId === item.id);
  const selfReview = isSelfReviewSubmission(item);
  return <div className="wf-revision-body">
    <p className="st-muted">{item.submittedByUserName || ui("subActivity.assignee")} · <When value={item.createdAt} /></p>
    {item.content && <p className="wf-summary">{item.content}</p>}
    <AttachmentChips files={revisionFiles} download={download} />
    {(item.deliveryFileCount ?? 0) > revisionFiles.length &&
      <p className="st-muted">{ui("subtasks.loadingFiles")}</p>}
    {item.review && <div className={`wf-verdict${item.review.decision === "Approved" ? " wf-verdict--approved" : ""}`}>
      <strong>
        {item.review.decision === "Approved"
          ? ui(selfReview ? "subtasks.selfApprovedState" : "subtasks.approvedState")
          : ui(selfReview ? "subtasks.selfChangesRequested" : "subActivity.changes")}
        {selfReview && <span className="st-self-review-badge">{ui("subtasks.selfReviewedBadge")}</span>}
      </strong>
      <span>{item.review.reviewerUserName || ui("subActivity.reviewer")} · <When value={item.review.createdAt} /></span>
      {item.review.feedback && <p>{item.review.feedback}</p>}
    </div>}
  </div>;
}

export default function SubTaskHistory({ submissions, activities, files, download, currentId, filesReady=false }: {
  submissions: SubTaskSubmission[]; activities: SubTaskActivity[]; files: TaskAttachment[];
  currentId?:number; filesReady?:boolean;
  download: (file: TaskAttachment) => Promise<void>;
}) {
  const ui = useUiText();
  const taskStatusLabel = useTaskStatusLabel();
  const t = useTranslation("subtasks");
  const revisions = new Map(submissions.map(item => [item.id, item.participantRevision ?? item.revisionNumber]));
  return <div className="st-history">
    {submissions.length>1 && <RevisionOrbit submissions={submissions} files={files}
      currentId={currentId} child filesReady={filesReady} download={download}/>}
    <details open={submissions.length > 0}>
      <summary>{ui("subtasks.history")} <span>({submissions.length})</span></summary>
      {submissions.length === 0 ? <p className="st-muted">{ui("subtasks.emptyHistory")}</p> : (
        <ol className="st-timeline">
          {submissions.map((item, idx) => {
            const revNum = item.participantRevision ?? item.revisionNumber;
            const selfReview = isSelfReviewSubmission(item);
            const decisionLabel = item.review?.decision === "Approved"
              ? ui(selfReview ? "subtasks.selfApprovedState" : "subtasks.approvedState")
              : item.review
                ? ui(selfReview ? "subtasks.selfChangesRequested" : "subActivity.changes")
                : ui("subActivity.submitted");
            return (
              <li key={item.id} className={`st-timeline__item${idx === 0 ? " st-timeline__item--latest" : ""}`}>
                <details className="wf-history-entry st-timeline__entry" open={idx === 0}>
                  <summary>
                    <strong>
                      {idx === 0 && <span className="st-timeline__badge">{ui("subtasks.latestRevision")}</span>}
                      {item.submittedByUserName ? `${item.submittedByUserName} · ` : ""}
                      {ui("common.revision")} {revNum}
                    </strong>
                    <span>{decisionLabel}</span>
                  </summary>
                  <SubTaskRevision item={item} files={files} download={download} />
                </details>
              </li>
            );
          })}
        </ol>
      )}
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
