import CharacterCount from "./CharacterCount";
import { ListCheck, ListPlus } from "lucide-react";
import { useNavigate } from "react-router-dom";
import { useTaskFocus } from "./focusSession";
import { subTaskLink } from "../utils/subTaskWorkflow";
import { normalizeText, validText } from "../validation/text";
import { formatDate } from "../i18n/format";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useId, useLayoutEffect, useRef, useState, type FormEvent, type MouseEvent } from "react";
import { isAxiosError } from "axios";
import { errorMessage } from "../api/errorMessage";
import { assignSubTask, deleteSubTask, downloadSubTaskFile, reviewSubTask, setSubTaskAssignments, submitSubTask, subTaskAction,
  updateSubTask } from "../api/subTaskService";
import { subTaskMutationError, subTaskResponseStatus, useSubTaskDetails } from "../hooks/useSubTasks";
import { useTaskConversation } from "../hooks/useTaskConversation";
import type { SubTask, SubTaskFields, SubTaskParticipant, SubTaskSubmission } from "../types/subTask";
import type { Task } from "../types/task";
import type { TaskAttachment } from "../types/taskAttachment";
import type { DiscussionAttachmentSettings } from "../types/taskCollaboration";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import { SubTaskConfirmation, SubTaskFieldsDialog, SubTaskParticipantsDialog,
  type SubTaskDialogState } from "./SubTaskDialogs";
import SubTaskHistory, { SubTaskRevision } from "./SubTaskHistory";
import RevisionOrbit from "./RevisionOrbit";
import SubTaskParticipationConsentSection from "./SubTaskParticipationConsentSection";
import { DiscussionFilePicker, type SelectedDiscussionFile } from "./TaskFileControls";
import { Avatar } from "./TaskPeopleViews";
import type { SubTaskTransitionKind } from "../features/nexus-3d/SubTaskConstellationCanvas";

const dialogCapability = {
  edit: "canEdit", assign: "canAssign", delete: "canDelete", cancel: "canCancel", approve: "canReview",
} as const;
type Dialog = keyof typeof dialogCapability;

function newDeliveryId() {
  if (typeof crypto.randomUUID === "function") return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const id = Array.from(bytes, value => value.toString(16).padStart(2, "0")).join("");
  return `${id.slice(0, 8)}-${id.slice(8, 12)}-${id.slice(12, 16)}-${id.slice(16, 20)}-${id.slice(20)}`;
}

export function SubTaskMetadata({ item }: { item: SubTask }) {
  const t = useTranslation("subtasks");
  const { language } = useLocale();
  const ui = useUiText();
  const taskStatusLabel = useTaskStatusLabel();
  return <div className="st-meta">
    <span className={`tw-status tw-status--${item.status.toLowerCase()}`}>{taskStatusLabel(item.status)}</span>
    {item.participants?.length ? <span className="st-assignee-avatars"
      role="img" aria-label={item.participants.map(person => person.userName).join(", ")}
      title={item.participants.map(person => person.userName).join(", ")}>
      {item.participants.slice(0, 3).map(person => <Avatar key={person.assignmentId} name={person.userName} />)}
      {item.participants.length > 3 && <span>+{item.participants.length - 3}</span>}
    </span> : <span>{item.assigneeUserName || (item.assigneeUserId == null ? ui("tasks.optionUnassigned") : ui("feedback.childAssignmentPresent"))}</span>}
    <span>{t("priority", { priority: ui(`priority.${item.priority}`) })}</span>
    {item.dueDate ? <time dateTime={item.dueDate}>{ui("common.due")} {formatDate(item.dueDate, { dateStyle: "medium" }, language)}</time> : <span>{ui("tasks.noDeadline")}</span>}
  </div>;
}

function ParticipantProgress({ participants, submissions }: {
  participants: SubTaskParticipant[];
  submissions: SubTaskSubmission[];
}) {
  const ui = useUiText();
  const taskStatusLabel = useTaskStatusLabel();
  const t = useTranslation("subtasks");
  const rows = participants.map(person => {
    const latest = submissions.find(submission => submission.id === person.latestSubmissionId);
    const approved = person.status === "Completed" && latest?.review?.decision === "Approved";
    const selfApproved = approved && Boolean(
      latest?.review &&
      (latest.review.isSelfReview ??
        (latest.review.reviewerUserId != null &&
         latest.submittedByUserId != null &&
         latest.review.reviewerUserId === latest.submittedByUserId))
    );
    const status = selfApproved ? ui("subtasks.selfApprovedState") : approved ? ui("subtasks.approvedBadge") :
      person.needsRevision ? ui("subtasks.needsRevision") :
      person.status === "InReview" ? ui("subtasks.submittedReview") : taskStatusLabel(person.status);
    return { person, status, approved };
  });
  return <section className="st-participants" aria-label={ui("subtasks.progress")}>
    {rows.length > 1 && <p className="st-participant-count">
      {t("approved", { approved: rows.filter(row => row.approved).length, total: rows.length })}
    </p>}
    <ul>
      {rows.map(({ person, status, approved }) => <li key={person.assignmentId}>
        <span>{person.userName}</span>
        <span className={approved ? "tw-status tw-status--completed" : "st-muted"}>{status}</span>
      </li>)}
    </ul>
  </section>;
}

export default function SubTaskDetail({ task, id, reviewSubmissionId, panelId, refreshKey, rosterRevision, parentLocked, active, disabled: parentBusy,
  draft, setDraft, selectedFiles, setSelectedFiles, feedbackFor, saveFeedback, reload, refreshParent, onWorkflowTransition, onClose, onDeleted }: {
  task: Task; id: number; reviewSubmissionId?: number; panelId: string; refreshKey: string; rosterRevision: number; parentLocked: boolean; disabled: boolean;
  active: boolean; draft: string; setDraft: (value: string) => void;
  selectedFiles: SelectedDiscussionFile[]; setSelectedFiles: (value: SelectedDiscussionFile[]) => void;
  feedbackFor: (submissionId: number) => string; saveFeedback: (submissionId: number, value: string) => void;
  reload: () => void; refreshParent: () => Promise<unknown>;
  onWorkflowTransition?: (kind: SubTaskTransitionKind) => void;
  onClose: () => void; onDeleted: () => void;
}) {
  const feedback = useTranslation("workflowFeedback");
  const revisionText = useTranslation("subtasks");
  const ui = useUiText();
  const details = useSubTaskDetails(task.id, id, refreshKey, reload);
  const { currentUserId } = useTaskConversation();
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState<number>();
  const [retryId, setRetryId] = useState<string>();
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [dialog, setDialog] = useState<{ mode: Dialog; item: SubTask; submissionId?: number; invalidated?: boolean }>();
  const navigate = useNavigate();
  const {language} = useLocale();
  const doing = useRef(false);
  const sending = useRef<AbortController | null>(null);
  const focused = useRef(false);
  const opener = useRef<HTMLElement>(null);
  const article = useRef<HTMLElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const label = useId();
  const item = details.data?.item;
  const capabilities = parentLocked ? null : item?.capabilities;
  const disabled = !active || parentBusy || busy || details.loading || Boolean(details.error);
  const ownAssignment = item?.participants?.find(person => person.userId === currentUserId);
  const pendingIds = item?.participants?.length
    ? item.participants.filter(person => item.status === "InReview" && person.status === "InReview" &&
      (capabilities?.canReview || person === ownAssignment)).map(person => person.latestSubmissionId)
    : [item?.currentSubmissionId];
  const pending = details.data?.submissions.filter(submission => pendingIds.includes(submission.id) && !submission.review) ?? [];
  // A saved review link must not silently retarget a teammate's submission.
  const current = reviewSubmissionId == null ? pending[0] : pending.find(s=>s.id===reviewSubmissionId);
  const staleReview = reviewSubmissionId != null && !current;
  const focus = useTaskFocus();
  const review = capabilities?.canReview ? current : undefined;
  const path = subTaskLink(task.id,id,review?.id);
  const planned = focus?.plan?.some(block=>block.path===path);
  const queueLabel = ui(planned ? "horizon.remove" : "horizon.add");
  const latest = ownAssignment ? details.data?.submissions.find(submission => submission.id === ownAssignment.latestSubmissionId)
    : details.data?.submissions[0];
  const historical = staleReview ? details.data?.submissions.find(s=>s.id===reviewSubmissionId) : latest;
  const visibleRevision = current ?? (historical?.review ? historical : undefined);
  const message = current ? feedbackFor(current.id) : "";
  const files = details.data?.files;
  const evidenceCurrent = files?.version === item?.version;
  const download = (attachment: TaskAttachment) => item ? downloadSubTaskFile(item, attachment) : Promise.resolve();
  const uploadSettings: DiscussionAttachmentSettings = {
    uploadsEnabled: Boolean(files?.uploadsEnabled),
    maxFiles: files?.maxFiles ?? 5,
    maxFileSizeBytes: files?.maxFileSizeBytes ?? 20 * 1024 * 1024,
    maxTotalBytes: files?.maxTotalBytes ?? 40 * 1024 * 1024,
  };
  const canSubmitDelivery = Boolean(capabilities?.canSubmit) &&
    validText(draft, "submission", selectedFiles.length === 0) &&
    (selectedFiles.length === 0 || uploadSettings.uploadsEnabled || Boolean(retryId));

  useLayoutEffect(() => {
    if (active && item && !focused.current) {
      heading.current?.focus();
      focused.current = true;
    }
  }, [active, item]);

  useEffect(() => () => sending.current?.abort(), []);

  function openDialog(mode: Dialog, event: MouseEvent<HTMLButtonElement>) {
    if (!item || disabled || !capabilities?.[dialogCapability[mode]]) return;
    opener.current = event.currentTarget;
    setError(""); setNotice(""); setDialog({ mode, item, submissionId: mode === "approve" ? current?.id : undefined });
  }

  async function perform(action: () => Promise<void>, success: string, after?: () => void) {
    if (disabled || doing.current) return;
    doing.current = true; setBusy(true); setError(""); setNotice("");
    try {
      await action();
      setDialog(undefined);
      setNotice(success);
      after?.();
      reload();
      if (!dialog && article.current?.contains(document.activeElement)) heading.current?.focus({ preventScroll: true });
    } catch (failure) {
      const status = subTaskResponseStatus(failure);
      setError(subTaskMutationError(failure));
      if (status === 409 || status === 403 || status === 404 || status == null || status >= 500) {
        setDialog(previous => previous && { ...previous, invalidated: true });
        reload();
        details.reload();
        void refreshParent().catch(() => undefined);
      }
    } finally {
      doing.current = false; setBusy(false);
    }
  }

  async function submitDelivery(event: FormEvent) {
    event.preventDefault();
    if (disabled || doing.current || !item || !canSubmitDelivery) return;
    const deliveryId = retryId ?? newDeliveryId();
    const request = new AbortController();
    sending.current = request;
    doing.current = true;
    setBusy(true); setProgress(undefined); setError(""); setNotice("");
    try {
      await submitSubTask(item, deliveryId, normalizeText(draft), selectedFiles.map(entry => entry.file), request.signal, percent => {
        if (!request.signal.aborted) setProgress(percent);
      });
      if (request.signal.aborted) return;
      const hadFiles = selectedFiles.length > 0;
      setDraft("");
      setSelectedFiles([]);
      setRetryId(undefined);
      setNotice(hadFiles ? uiText("feedback.childWithFiles") : uiText("feedback.childSubmitted"));
      onWorkflowTransition?.("submit");
      reload();
      if (article.current?.contains(document.activeElement)) heading.current?.focus({ preventScroll: true });
    } catch (failure) {
      if (request.signal.aborted) return;
      const response = isAxiosError<{ code?: string; message?: string }>(failure) ? failure.response : undefined;
      const status = response?.status;
      const code = response?.data?.code;
      const knownUnavailable = code === "subtask_upload_unavailable" || code === "file_scan_unavailable";
      if (!response || (status != null && status >= 500 && !knownUnavailable)) {
        setRetryId(deliveryId);
        setError(uiText("feedback.childUncertain"));
        reload();
        details.reload();
        void refreshParent().catch(() => undefined);
      } else if (status === 413) {
        setError(errorMessage(failure, uiText("feedback.filesTooLarge")));
      } else if (status === 400 || status === 503) {
        setError(errorMessage(failure, uiText("feedback.childSubmitFailed")));
      } else {
        setRetryId(undefined);
        setError(code === "delivery_conflict"
          ? errorMessage(failure, uiText("feedback.childRetries"))
          : subTaskMutationError(failure));
        if (status === 409 || status === 403 || status === 404) {
          reload();
          details.reload();
          void refreshParent().catch(() => undefined);
        }
      }
    } finally {
      if (sending.current === request) sending.current = null;
      doing.current = false;
      if (!request.signal.aborted) { setBusy(false); setProgress(undefined); }
    }
  }

  const staleDialog = dialog && (dialog.invalidated || !item || item.version !== dialog.item.version ||
    (dialog.submissionId != null && current?.id !== dialog.submissionId));
  const dialogState: SubTaskDialogState | undefined = (active && dialog) ? {
    busy, blocked: disabled || Boolean(staleDialog) || !capabilities?.[dialogCapability[dialog.mode]] ||
      (dialog.mode === "approve" && (!current || !evidenceCurrent || !validText(message, "reviewFeedback"))),
    error: error || (staleDialog ? ui("feedback.childDialogStale") :
      !details.loading && !capabilities?.[dialogCapability[dialog.mode]] ? ui("feedback.childActionUnavailable") : ""),
    onClose: () => { setDialog(undefined); setError(""); },
    opener, fallback: heading,
  } : undefined;
  function saveFields(fields: SubTaskFields) {
    if (dialog && !dialogState?.blocked) void perform(() => updateSubTask(dialog.item, fields), uiText("feedback.childUpdated"));
  }

  return <article ref={article} id={panelId} className="st-detail st-detail--inspector" aria-labelledby={label}>
    <div className="st-heading">
      <h3 ref={heading} id={label} tabIndex={-1}>{item?.title ?? ui("feedback.childDetails")}</h3>
      <div className="st-heading__actions">
        {focus && item && !details.error && !staleReview && <button type="button" className="tw-control" aria-label={queueLabel} title={queueLabel}
          aria-pressed={planned} disabled={disabled} onClick={()=>focus.togglePlan({path,
            title:review?.submittedByUserName ? item.title+" · "+review.submittedByUserName : item.title})}>
          {planned ? <ListCheck size={16}/> : <ListPlus size={16}/>}
        </button>}
        <button type="button" className="tw-control" onClick={onClose}>{ui("subtasks.closeDetail")}</button>
      </div>
    </div>
    {notice && <p className="tw-notice" role="status">{notice}</p>}
    {error && !dialog && <p className="tw-notice tw-notice--error" role="alert">{error}</p>}
    {details.loading && <p className="st-muted" role="status">{item ? ui("feedback.childRefreshing") : ui("feedback.childLoading")}</p>}
    {details.error && <p className="tw-notice tw-notice--error" role="alert">{details.error}
      <button type="button" className="tw-inline-action" onClick={() => { reload(); details.reload(); }}>{ui("subtasks.reload")}</button></p>}
    {item && details.data && <>
      <SubTaskMetadata item={item} />
      {item.participants && item.participants.length > 0 &&
        <ParticipantProgress participants={item.participants} submissions={details.data.submissions} />}
      <p className="st-description">{item.description}</p>
      {capabilities && <div className="st-actions">
        {capabilities.canStart && <button type="button" className="tw-control tw-control--primary" disabled={disabled}
          onClick={() => void perform(() => subTaskAction(item, "start"), uiText("feedback.childStarted"), () => onWorkflowTransition?.("start"))}>{ui("subtasks.start")}</button>}
        {capabilities.canComplete && <button type="button" className="tw-control tw-control--primary" disabled={disabled}
          onClick={() => void perform(() => subTaskAction(item, "complete"), uiText("feedback.childCompleted"), () => onWorkflowTransition?.("complete"))}>{ui("subtasks.complete")}</button>}
        {capabilities.canReopen && <button type="button" className="tw-control tw-control--primary" disabled={disabled}
          onClick={() => void perform(() => subTaskAction(item, "reopen"), uiText("feedback.childReopened"), () => onWorkflowTransition?.("reopen"))}>{ui("subtasks.reopen")}</button>}
        {capabilities.canEdit && <button type="button" className="tw-control" disabled={disabled}
          onClick={event => openDialog("edit", event)}>{ui("subtasks.edit")}</button>}
        {capabilities.canAssign && <button type="button" className="tw-control" disabled={disabled}
          onClick={event => openDialog("assign", event)}>{item.participants ? ui("subtasks.manage") :
            item.assigneeUserId == null ? ui("feedback.childAssign") : ui("feedback.childChangeAssignee")}</button>}
        {(capabilities.canCancel || capabilities.canDelete) && (
          <details className="st-more-menu">
            <summary className="tw-control">{ui("subtasks.moreActions")}</summary>
            <div className="st-more-menu__list">
              {capabilities.canCancel && <button type="button" className="tw-control" disabled={disabled}
                onClick={event => openDialog("cancel", event)}>{ui("subtasks.cancel")}</button>}
              {capabilities.canDelete && <button type="button" className="tw-control tw-control--danger" disabled={disabled}
                onClick={event => openDialog("delete", event)}>{ui("subtasks.delete")}</button>}
            </div>
          </details>
        )}
      </div>}
      {capabilities?.canSubmit && <form className="wf-form st-delivery" onSubmit={submitDelivery}>
        <label>{ui("subtasks.summary")}<CharacterCount field="submission" value={draft}><textarea rows={4} disabled={disabled}
          placeholder={ui("subtasks.summaryHint")}
          value={draft} onChange={event => { setDraft(event.target.value); setRetryId(undefined); setError(""); setNotice(""); }} /></CharacterCount></label>
        <div className="tc-composer-tools">
          <div className="tc-discussion-picker">
            {(uploadSettings.uploadsEnabled || selectedFiles.length > 0) && <DiscussionFilePicker
              files={selectedFiles}
              settings={uploadSettings}
              disabled={disabled}
              onChange={next => { setSelectedFiles(next); setRetryId(undefined); setError(""); setNotice(""); }} />}
            {files && !uploadSettings.uploadsEnabled && <p className="st-muted">{ui("subtasks.uploadUnavailable")}</p>}
          </div>
          <div className="st-actions"><button type="submit" className="tw-control tw-control--primary"
            disabled={disabled || !canSubmitDelivery}>{busy ? uiText("deliveryFeedback.submitting") : ui("subtasks.submit")}</button></div>
        </div>
        {busy && selectedFiles.length > 0 && <div className="tc-upload-progress">
          <progress value={progress} max={100} aria-label={ui("files.uploadProgress")} />
          <span role="status">{progress === 100 ? ui("feedback.uploadChecking") :
            progress == null ? ui("feedback.uploading") : feedback("uploadProgress", { progress })}</span>
        </div>}
      </form>}
      {(draft || selectedFiles.length > 0) && !capabilities?.canSubmit && <details className="st-draft">
        <summary>{ui("subtasks.draft")}</summary>
        {draft && <p className="st-description">{draft}</p>}
        {selectedFiles.length > 0 && <p className="st-muted">{selectedFiles.map(entry => entry.file.name).join(", ")}</p>}
      </details>}
      {staleReview && !details.loading && <p className="tw-notice" role="status">
        {language==="tr" ? "Bu teslim artık inceleme beklemiyor veya kullanılamıyor." :
          "This submission is no longer awaiting review or is unavailable."}
      </p>}
      {capabilities?.canReview && !pending.length && !details.loading && <p className="tw-notice" role="status">{ui("subtasks.revisionError")}        <button type="button" className="tw-inline-action" onClick={() => { reload(); details.reload(); }}>{ui("subtasks.reload")}</button></p>}
      {capabilities?.canReview && pending.length > 0 && (pending.length > 1 || staleReview) && <div className="wf-form">
        <label>{ui("subtasks.reviewChoice")}
        <select className="tw-control" style={{minWidth:0,width:"100%",textOverflow:"ellipsis"}} value={current?.id ?? ""} disabled={disabled}
          onChange={event=>navigate(subTaskLink(task.id,id,Number(event.target.value)),{replace:true,preventScrollReset:true})}>
          {!current && <option disabled value="">{ui("subtasks.reviewChoice")}</option>}
          {pending.map(submission => <option key={submission.id} value={submission.id}>
            {submission.submittedByUserName} · {revisionText("revision", { revision: submission.participantRevision ?? submission.revisionNumber })}
          </option>)}
        </select>
        </label>
      </div>}
      {visibleRevision && <section className="st-delivery" aria-label={ui("subtasks.latest")}>
        <h4>{feedback(current ? capabilities?.canReview ? "reviewRevision" : "awaitingRevision" :
          visibleRevision.review?.decision === "Approved" ? "approvedRevision" : "requestedRevision",
          { revision: visibleRevision.participantRevision ?? visibleRevision.revisionNumber })}</h4>
        <SubTaskRevision item={visibleRevision} files={files?.files ?? []} download={download} />
        <RevisionOrbit submissions={details.data.submissions} files={files?.files ?? []} download={download}
          currentId={visibleRevision.id} child activeOnly filesReady={evidenceCurrent && !details.loading} />
        {capabilities?.canReview && !evidenceCurrent && !details.loading && <p className="tw-notice" role="status">{ui("subtasks.filesChanged")} <button type="button" className="tw-inline-action" onClick={() => { reload(); details.reload(); }}>{ui("subtasks.reloadRevision")}</button></p>}
        {capabilities?.canReview && current && <form className="wf-form" onSubmit={event => {
          event.preventDefault();
          if (validText(message, "reviewFeedback", true) && evidenceCurrent) void perform(() => reviewSubTask(item, current.id, "ChangesRequested", normalizeText(message)),
            ui("feedback.childRevisionRequested"), () => saveFeedback(current.id, ""));
        }}>
          {current.submittedByUserId === currentUserId && <p className="st-muted">{ui("subtasks.selfReviewHint")}</p>}
          <label>{ui("subtasks.feedback")}<CharacterCount field="reviewFeedback" value={message}><textarea rows={3} disabled={disabled}
            value={message} onChange={event => saveFeedback(current.id, event.target.value)} /></CharacterCount></label>
          <div className="st-actions">
            <button type="button" className="tw-control tw-control--primary" disabled={disabled || !evidenceCurrent || !validText(message, "reviewFeedback")}
              onClick={event => openDialog("approve", event)}>{ui("subtasks.approve")}</button>
            <button type="submit" className="tw-control" disabled={disabled || !evidenceCurrent || !validText(message, "reviewFeedback", true)}>{ui("subtasks.changes")}</button>
          </div>
        </form>}
      </section>}
      <SubTaskParticipationConsentSection
        taskId={task.id}
        subTask={item}
        currentUserId={currentUserId}
        refreshKey={refreshKey}
        disabled={disabled}
        onConsentChanged={() => {
          reload();
          details.reload();
          void refreshParent().catch(() => undefined);
        }}
      />
      <SubTaskHistory submissions={details.data.submissions} activities={details.data.activities}
        currentId={visibleRevision?.id} filesReady={evidenceCurrent && !details.loading}
        files={files?.files ?? []} download={download} />
    </>}
    {dialog?.mode === "edit" && dialogState && <SubTaskFieldsDialog item={dialog.item} state={dialogState} onSave={saveFields} />}
    {dialog?.mode === "assign" && dialogState && <SubTaskParticipantsDialog
      task={task} item={dialog.item} state={dialogState} revision={`${refreshKey}:${rosterRevision}`}
      onSave={(ids, reason) => {
        if (dialogState.blocked) return;
        if (dialog.item.participants) {
          void perform(() => setSubTaskAssignments(dialog.item, ids, reason), uiText("feedback.childAssignmentsUpdated"));
        } else {
          const [userId] = ids;
          void perform(() => userId == null ? subTaskAction(dialog.item, "unassign", reason) :
            assignSubTask(dialog.item, userId, reason), userId == null ? ui("feedback.childUnassigned") : ui("feedback.childAssigned"));
        }
      }} />}
    {dialog?.mode === "cancel" && dialogState && <SubTaskConfirmation state={dialogState}
      title={ui("subtasks.cancelConfirm")} explanation={ui("feedback.childCancelHint")}
      label={ui("subtasks.cancel")} danger onConfirm={() => void perform(() => subTaskAction(dialog.item, "cancel"), uiText("feedback.childCancelled"))} />}
    {dialog?.mode === "delete" && dialogState && <SubTaskConfirmation state={dialogState}
      title={ui("subtasks.deleteConfirm")} explanation={ui("feedback.childDeleteHint")}
      label={ui("subtasks.delete")} danger onConfirm={() => void perform(() => deleteSubTask(dialog.item), uiText("feedback.childDeleted"), () => {
        if (article.current?.isConnected) onDeleted();
      })} />}
    {dialog?.mode === "approve" && dialogState && <SubTaskConfirmation state={dialogState}
      title={current?.submittedByUserId === currentUserId ? ui("subtasks.selfApproveConfirm") : ui("subtasks.approveConfirm")}
      explanation={(dialog.item.participants?.length ?? 0) > 1
        ? ui("feedback.approveParticipant")
        : ui("feedback.approveChild")}
      label={ui("subtasks.confirmApproval")} onConfirm={() => {
        const submissionId = dialog.submissionId;
        if (submissionId != null) void perform(
          () => reviewSubTask(dialog.item, submissionId, "Approved", normalizeText(feedbackFor(submissionId))),
          (dialog.item.participants?.length ?? 0) > 1 ? ui("feedback.childApproved") : ui("feedback.childApprovedAndCompleted"),
          () => {
            saveFeedback(submissionId, "");
            onWorkflowTransition?.("approve");
          });
      }} />}
  </article>;
}
