import { ArrowDownRight, Check, ChevronDown, ChevronUp, LockKeyhole, Play, TextAlignStart } from "lucide-react";
import type { Language } from "../i18n/language";
import { uiText } from "../i18n/uiText";
import { formatDate } from "../i18n/format";
import { translate, useLocale, useTranslation } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import CharacterCount from "./CharacterCount";
import { textCapacityIssue, validText } from "../validation/text";
import { useRef, useState, type ReactNode } from "react";
import type { Task } from "../types/task";
import type { TaskSubmission } from "../types/taskSubmission";
import type { TaskSubmissionWorkflow } from "../hooks/useTaskSubmissionWorkflow";
import { useTaskAttachments } from "../hooks/useTaskAttachments";
import { useTaskConversation } from "../hooks/useTaskConversation";
import { TaskDialog } from "./TaskEditDialog";
import { AttachmentChips, FilePicker } from "./TaskFileControls";
import RevisionOrbit from "./RevisionOrbit";
import "../styles/task-workflow.css";

const stageNames = { Pending: "work.statusPending", InProgress: "work.statusInProgress",
  InReview: "deliveryFeedback.inReview", Completed: "work.statusCompleted" } as const;
type Stage = keyof typeof stageNames;

function Progress({ task, delegated }: { task: Task; delegated: boolean }) {
  const ui = useUiText();
  const steps: Stage[] = delegated ? ["Pending", "InProgress", "InReview", "Completed"] : ["Pending", "InProgress", "Completed"];
  const active = steps.findIndex(stage => stage === task.status);
  if (active < 0) return null;
  return <ol className="wf-progress" aria-label={ui("review.progress")}>{steps.map((stage, index) => {
    const passed = index < active || task.status === "Completed";
    return <li key={stage} data-passed={passed} aria-current={index === active ? "step" : undefined}>
      <span className="wf-progress-mark" aria-hidden="true">{passed && <Check size={11} strokeWidth={3} />}</span>
      <span>{ui(stageNames[stage])}</span>
    </li>;
  })}</ol>;
}

function workHeading(task: Task, delegated: boolean, changes: boolean, language: Language) {
  const ui = (key: Parameters<typeof uiText>[0]) => uiText(key, language);
  const actor = task.assigneeUserName || task.ownerUserName;
  if (task.status === "Completed") return [ui("deliveryFeedback.closed"), ui("deliveryFeedback.closedHint")];
  if (task.status === "Cancelled") return [ui("deliveryFeedback.stopped"), task.isOwner ? ui("deliveryFeedback.reopenOwner") : ui("deliveryFeedback.reopenOther")];
  if (task.canStart) return [ui("deliveryFeedback.ready"), delegated ? translate(language, "workflowFeedback", "reviewWithOwner", { name: task.ownerUserName }) :
    task.canManageResponsibility ? ui("deliveryFeedback.startChoose") : ui("deliveryFeedback.startFinish")];
  if (task.status === "Pending") return [translate(language, "workflowFeedback", "waitingFor", { name: actor }), ui("deliveryFeedback.startsWithAssignee")];
  if (changes && !task.canSubmit) return [translate(language, "workflowFeedback", "waitingRevision", { name: actor }), ui("deliveryFeedback.feedbackBelow")];
  if (task.canSubmit) return [changes ? ui("deliveryFeedback.prepareRevision") : ui("deliveryFeedback.prepareDelivery"),
    changes ? ui("deliveryFeedback.readLatest") : translate(language, "workflowFeedback", "submitToOwner", { name: task.ownerUserName })];
  if (task.status === "InProgress") {
    if (!delegated && task.isOwner) return [ui("deliveryFeedback.working"), ui("deliveryFeedback.markComplete")];
    return [translate(language, "workflowFeedback", "workingAs", { name: actor }), delegated ? translate(language, "workflowFeedback", "ownerReviewsNext", { name: task.ownerUserName }) : translate(language, "workflowFeedback", "actorCanComplete", { name: actor })];
  }
  if (task.canReview) return [ui("deliveryFeedback.readyReview"), ui("deliveryFeedback.reviewInstructions")];
  if (task.status === "InReview") {
    if (task.isOwner) return [ui("deliveryFeedback.reviewUnavailable"), ui("deliveryFeedback.reviewUnavailableHint")];
    return [ui("deliveryFeedback.ownerReview"), translate(language, "workflowFeedback", "ownerReviewsDelivery", { name: task.ownerUserName })];
  }
  return ["Task details", ""];
}

function When({ value }: { value: string }) {
  const { language } = useLocale();
  return <time dateTime={value}>{formatDate(value, { dateStyle: "medium", timeStyle: "short" }, language)}</time>;
}

function RevisionBody({ item, attachmentStatus = false }: { item: TaskSubmission; attachmentStatus?: boolean }) {
  const ui = useUiText();
  const attachments = useTaskAttachments();
  return <div className="wf-revision-body">
    <p className="wf-summary">{item.content}</p>
    <AttachmentChips files={attachments.files.filter(file => file.kind === "Submission" && file.taskSubmissionId === item.id)} />
    {attachmentStatus && attachments.loading && <p role="status" className="wf-muted">{ui("review.checkingFiles")}</p>}
    {attachmentStatus && attachments.error && <p role="alert" className="wf-warning">{ui("review.filesFailed")} <button type="button" className="tw-inline-action"
        onClick={() => void attachments.refresh().catch(() => undefined)}>{ui("review.retryFiles")}</button></p>}
    {item.review && <div className={`wf-verdict${item.review.decision === "Approved" ? " wf-verdict--approved" : ""}`}>
      <strong>{item.review.decision === "Approved" ? ui("subtasks.approvedState") : ui("subActivity.changes")}</strong>
      <span>{item.review.reviewerUserName} · <When value={item.review.createdAt} /></span>
      {item.review.feedback && <p>{item.review.feedback}</p>}
    </div>}
  </div>;
}

function SubmissionComparison({workflow,activeOnly}:{workflow:TaskSubmissionWorkflow;activeOnly?:boolean}){
  const attachments=useTaskAttachments();
  return <RevisionOrbit submissions={workflow.submissions} files={attachments.files}
    activeOnly={activeOnly} filesReady={!attachments.loading&&!attachments.error} currentId={workflow.latest?.id}/>;
}

function ReviewForm({ item, workflow, disabled, completionBlocked }: {
  item: TaskSubmission; workflow: TaskSubmissionWorkflow; disabled: boolean; completionBlocked: boolean;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const feedback = useTranslation("workflowFeedback");
  const feedbackInput = useRef<HTMLTextAreaElement>(null);
  const approveButton = useRef<HTMLButtonElement>(null);
  const [missingFeedback, setMissingFeedback] = useState(false);
  const [approval, setApproval] = useState<ReturnType<TaskSubmissionWorkflow["reviewSnapshot"]>>();
  return <div className="wf-form wf-review">
    <label htmlFor="review-feedback">{ui("review.feedback")}</label>
    <CharacterCount field="reviewFeedback" value={workflow.feedback}><textarea ref={feedbackInput} id="review-feedback" rows={3} value={workflow.feedback}
      placeholder={ui("review.feedbackHint")} disabled={disabled} aria-invalid={missingFeedback || undefined}
      aria-describedby={missingFeedback ? "wf-feedback-error" : "wf-feedback-help"}
      onChange={event => { setMissingFeedback(false); workflow.setFeedback(event.target.value); }} /></CharacterCount>
    {missingFeedback ? <p id="wf-feedback-error" role="alert" className="wf-warning">{ui("submission.addFeedback")}</p>
      : <small id="wf-feedback-help">{ui("submission.feedbackHint")}</small>}
    {workflow.reviewFileNotice && <p role="status" className="wf-warning">{workflow.reviewFileNotice}</p>}
    <div className="wf-buttons">
      <button ref={approveButton} type="button" className="tw-control tw-control--primary" disabled={completionBlocked || disabled || !workflow.reviewFilesReady || !!textCapacityIssue(workflow.feedback, "reviewFeedback")}
        onClick={() => setApproval(workflow.reviewSnapshot())}>{workflow.operation === "approve" ? uiText("deliveryFeedback.approving") : uiText("deliveryFeedback.approveComplete")}</button>
      <button type="button" className="tw-control" disabled={disabled || !workflow.reviewFilesReady || !!textCapacityIssue(workflow.feedback, "reviewFeedback")} onClick={() => {
        if (!validText(workflow.feedback, "reviewFeedback", true)) { setMissingFeedback(true); feedbackInput.current?.focus(); return; }
        void workflow.review("ChangesRequested");
      }}>{workflow.operation === "requestChanges" ? uiText("deliveryFeedback.sending") : ui("subtasks.changes")}</button>
    </div>
    {approval && <TaskDialog title={feedback("approveRevision", { revision: item.revisionNumber })} opener={approveButton} onClose={() => setApproval(undefined)}>
      <p>{completionBlocked ? uiText("deliveryFeedback.resolveSubtasks") :
        feedback("approveDelivery", { name: item.submittedByUserName })}</p>
      <p className="wf-muted">{approval.files.length === 0 ? uiText("deliveryFeedback.summaryOnly") :
        feedback(new Intl.PluralRules(language).select(approval.files.length) === "one" ? "reviewFilesOne" : "reviewFilesOther", { count: approval.files.length })}</p>
      <div className="tw-dialog-actions">
        <button type="button" className="tw-control" onClick={() => setApproval(undefined)}>{ui("review.keep")}</button>
        <button type="button" className="tw-control tw-control--primary" disabled={completionBlocked || disabled || !workflow.reviewFilesReady} onClick={() => {
          setApproval(undefined);
          void workflow.review("Approved", approval);
        }}>{ui("subtasks.confirmApproval")}</button>
      </div>
    </TaskDialog>}
  </div>;
}

function UploadRecovery({ workflow, disabled }: { workflow: TaskSubmissionWorkflow; disabled: boolean }) {
  const ui = useUiText();
  const fileText = useTranslation("fileDisplay");
  const pending = workflow.pendingUpload;
  if (!pending) return null;
  return <div className="wf-recovery">
    <strong role="status">{fileText("pendingUpload", { revision: pending.submission.revisionNumber })}</strong>
    <p>{pending.reason}</p>
    {workflow.canRetryAttachment ? <>
      <FilePicker label={ui("review.chooseFile")} file={pending.file} onChange={workflow.setRetryFile} disabled={disabled} />
      <div className="wf-buttons"><button type="button" className="tw-control" disabled={disabled || !pending.file}
        onClick={() => { if (pending.file) void workflow.attachToRevision(pending.submission.id, pending.file); }}>{workflow.operation === "attach" ? uiText("deliveryFeedback.checkingFile") : uiText("deliveryFeedback.retryUpload")}</button>
        <button type="button" className="tw-inline-action" disabled={disabled} onClick={workflow.dismissUpload}>{ui("common.dismiss")}</button></div>
    </> : workflow.loading ? <p role="status">{ui("submission.checkingRevision")}</p> : <>
      <p>{workflow.historyError || workflow.needsRefresh ? ui("deliveryFeedback.reloadToRetry")
        : "This revision can no longer receive files."}</p>
      <button type="button" className="tw-inline-action" onClick={workflow.dismissUpload}>{ui("common.dismiss")}</button>
    </>}
  </div>;
}

function RevisionFileForm({ id, workflow, disabled }: { id: number; workflow: TaskSubmissionWorkflow; disabled: boolean }) {
  const ui = useUiText();
  const [selected, setSelected] = useState<File | null>(null);
  return <details className="wf-add-file"><summary>{ui("review.attachRevision")}</summary>
    <form className="wf-form" onSubmit={async e => {
      e.preventDefault();
      if (!selected || disabled) return;
      await workflow.attachToRevision(id, selected);
      setSelected(null);
    }}>
      <FilePicker label={ui("review.chooseFile")} file={selected} onChange={setSelected} disabled={disabled} />
      <button type="submit" className="tw-control" disabled={disabled || !selected}>
        {workflow.operation === "attach" ? uiText("deliveryFeedback.attaching") : uiText("deliveryFeedback.attach")}</button>
    </form>
  </details>;
}

function HistoryError({ workflow }: { workflow: TaskSubmissionWorkflow }) {
  const ui = useUiText();
  return <p className="wf-warning" role="alert"><span>{workflow.historyError}</span>{" "}
    <button type="button" className="tw-inline-action" onClick={() => void workflow.reloadHistory()}>{ui("review.retrySubmissions")}</button></p>;
}

function TaskDescription({ description }: { description: string }) {
  const ui = useUiText();
  const [expanded, setExpanded] = useState(false);
  const collapsible = description.length > 240 || description.split("\n").length > 4;
  return <section className="tw-description" aria-labelledby="task-description-title">
    <h2 id="task-description-title"><TextAlignStart size={15} aria-hidden="true" /><span>{ui("common.description")}</span></h2>
    <p>{collapsible && !expanded ? `${Array.from(description).slice(0, 220).join("").split("\n").slice(0, 4).join("\n").trimEnd()}…` : description}</p>
    {collapsible && <button type="button" className="tw-inline-action" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
      {expanded ? <ChevronUp size={14} aria-hidden="true" /> : <ChevronDown size={14} aria-hidden="true" />}
      <span>{expanded ? ui("subtasks.closeDetail") : ui("common.details")}</span>
    </button>}
  </section>;
}

export default function TaskSubmissionPanel({ task, workflow, onStart, onComplete, onOpenHistory, statusBusy, completionBlocked, openSubTasks, children }: {
  task: Task; workflow: TaskSubmissionWorkflow; onStart: () => void; onComplete: () => void;
  openSubTasks: number; onOpenHistory?: () => void; statusBusy: boolean; completionBlocked: boolean; children?: ReactNode;
}) {
  const ui = useUiText();
  const artifactHeading = useRef<HTMLHeadingElement>(null);
  const composer = useRef<HTMLTextAreaElement>(null);
  const delegated = task.assigneeUserId != null && task.assigneeUserId !== task.ownerId;
  const latest = workflow.latest;
  const { liveError } = useTaskConversation();
  const changes = delegated && task.status === "InProgress" && task.workflowSubmissionId != null;
  const { language } = useLocale();
  const delivery = useTranslation("workflowFeedback");
  const [title, detail] = workHeading(task, delegated, changes, language);
  const disabled = statusBusy || workflow.busy || workflow.needsRefresh;
  const showArtifact = latest && ((changes && latest.review?.decision === "ChangesRequested") || task.status === "InReview" ||
    (task.status === "Completed" && latest.review?.decision === "Approved"));
  const canCompose = task.canSubmit && !workflow.loading && !workflow.historyError;
  const showReview = task.canReview && showArtifact && !latest.review && latest.submittedByUserId === task.assigneeUserId;
  const jumpToDelivery = () => {
    const target = showArtifact ? artifactHeading.current : composer.current;
    target?.focus({ preventScroll: true });
    target?.scrollIntoView({ block: "center" });
  };
  return <>
    <div className="tw-brief">
    <section className="wf-next" aria-labelledby="wf-next-heading">
      <Progress task={task} delegated={delegated} />
      <div className="wf-next-row"><div><h2 id="wf-next-heading" tabIndex={-1}>{title}</h2>
        <p>{openSubTasks > 0 && task.isOwner && !delegated && task.status === "InProgress"
          ? <button key="blocked" type="button" className="wf-jump" onClick={() => {
              const target = document.querySelector<HTMLElement>("#view-work .st-section h2");
              target?.focus({ preventScroll: true });
              target?.scrollIntoView({ block: "start" });
            }}><span>{ui("subtasks.blocked")}</span> <ArrowDownRight size={14} aria-hidden="true" /></button>
          : <span key="detail">{detail}</span>}</p></div>
        {task.canStart ? <button key="start" type="button" className="tw-control tw-control--primary" disabled={disabled}
          onClick={onStart}><Play size={14} aria-hidden="true" /><span>{statusBusy ? uiText("deliveryFeedback.starting") : ui("tasks.start")}</span></button>
        : task.isOwner && !delegated && task.status === "InProgress" ? <button key={completionBlocked ? "complete-blocked" : "complete"} type="button"
          className={completionBlocked ? "tw-control" : "tw-control tw-control--primary"}
          disabled={disabled || completionBlocked} onClick={onComplete}>
          {completionBlocked ? <LockKeyhole size={14} aria-hidden="true" /> : <Check size={15} aria-hidden="true" />}<span>{statusBusy ? uiText("deliveryFeedback.completing") : ui("tasks.complete")}</span></button>
        : (showReview || canCompose) && <button key="delivery" type="button" className="tw-control tw-control--primary" onClick={jumpToDelivery}>
          <span>{showReview ? delivery("readRevision", { revision: latest.revisionNumber }) : changes ? uiText("deliveryFeedback.readFeedback") : uiText("deliveryFeedback.writeDelivery")}</span><span aria-hidden="true">↓</span>
        </button>}
      </div>
    </section>
    {task.description && <TaskDescription description={task.description} />}
    </div>
    {liveError && <div className="tw-notice tw-notice--offline" role="status"><span>{liveError}</span>{" "}
      <button type="button" className="tw-inline-action" onClick={() => void workflow.sync()}>{ui("review.refresh")}</button></div>}
    {children}
    {workflow.failure && <p role="alert" className="tw-notice tw-notice--error">{workflow.failure}</p>}
    {workflow.success && <p role="status" className="tw-notice">{workflow.success}</p>}
    {workflow.needsRefresh && <p role="alert" className="wf-warning"><span>{ui("submission.reviewLatest")}</span>{" "}
      <button type="button" className="tw-inline-action" onClick={() => void workflow.sync()}>{ui("review.reload")}</button></p>}
    {(!showArtifact || workflow.pendingUpload?.submission.id !== latest.id) && <UploadRecovery workflow={workflow} disabled={disabled} />}
    {workflow.historyError && <HistoryError workflow={workflow} />}
    {workflow.loading && !showArtifact && (task.status === "InReview" || task.canSubmit) && <p role="status" className="wf-muted">{ui("review.loading")}</p>}
    {!workflow.loading && !workflow.historyError && !latest && task.status === "InReview" && task.canViewParticipants &&
      <p className="wf-warning">{ui("submission.noSavedReview")}</p>}
    {showArtifact && <section className="wf-delivery" aria-labelledby="delivery-heading">
      <div className="wf-section-heading"><h2 ref={artifactHeading} tabIndex={-1} id="delivery-heading">{ui("review.latest")}</h2>
        {workflow.submissions.length > 1 && onOpenHistory && <button type="button" className="tw-inline-action" onClick={onOpenHistory}>{ui("review.previous")}</button>}</div>
      {task.canViewParticipants && !workflow.historyError && workflow.submissions.length>1 && <SubmissionComparison workflow={workflow} activeOnly/>}
      <article className="wf-paper"><header><h3>{ui("common.revision")} {latest.revisionNumber}</h3>
        <p>{latest.submittedByUserName} · <When value={latest.createdAt} /></p></header>
        {task.status === "InReview" && !latest.review && <p className="wf-muted">{ui("review.waitingOwner")}</p>}
        <RevisionBody item={latest} attachmentStatus />
        {workflow.pendingUpload?.submission.id === latest.id ? <UploadRecovery workflow={workflow} disabled={disabled} /> :
          workflow.canAttach && <RevisionFileForm key={latest.id} id={latest.id} workflow={workflow} disabled={disabled} />}
        {showReview && <ReviewForm key={latest.id} item={latest} workflow={workflow} disabled={disabled} completionBlocked={completionBlocked} />}
      </article>
    </section>}
    {canCompose && <form className="wf-delivery wf-form" onSubmit={event => { event.preventDefault(); void workflow.submit(); }}>
      <h2>{changes ? uiText("deliveryFeedback.newRevision") : uiText("deliveryFeedback.delivery")}</h2>
      <label htmlFor="submission-content">{ui("review.workSummary")}</label>
      <CharacterCount field="submission" value={workflow.content}><textarea ref={composer} id="submission-content" rows={4} disabled={disabled} value={workflow.content}
        placeholder={changes ? uiText("deliveryFeedback.describeChanges") : uiText("deliveryFeedback.describeDelivery")}
        onChange={event => workflow.setContent(event.target.value)} /></CharacterCount>
      <div className="wf-compose-actions">
        <FilePicker label={ui("review.attach")} file={workflow.file} onChange={workflow.setFile} disabled={disabled} />
        <button type="submit" className="tw-control tw-control--primary" disabled={disabled || !validText(workflow.content, "submission", true)}>
          {workflow.operation === "submit" ? uiText("deliveryFeedback.submitting") : changes ? uiText("deliveryFeedback.resubmit") : uiText("deliveryFeedback.submit")}</button>
      </div>
    </form>}
  </>;
}

export function TaskSubmissionHistory({ task, workflow, onOpenCurrent }: {
  task: Task; workflow: TaskSubmissionWorkflow; onOpenCurrent: () => void;
}) {
  const ui = useUiText();
  if (!task.canViewParticipants) return null;
  if (!workflow.loading && !workflow.historyError && workflow.submissions.length === 0 && !task.assigneeUserId) return null;
  return <section className="wf-history" aria-labelledby="wf-history-heading">
    <h2 id="wf-history-heading">{ui("subtasks.history")}</h2>
    {!workflow.historyError && workflow.submissions.length>1 && <SubmissionComparison workflow={workflow}/>}
    {task.status === "InReview" && task.workflowSubmissionId != null && <p className="wf-muted">
      <span>{workflow.latest ? `Revision ${workflow.latest.revisionNumber} is awaiting review.` : "A delivery is awaiting review."}</span>{" "}
      <button type="button" className="tw-inline-action" onClick={onOpenCurrent}>{ui("submission.openWork")}</button></p>}
    {workflow.loading && <p role="status" className="wf-muted">{workflow.submissions.length ? uiText("deliveryFeedback.refreshing") : uiText("deliveryFeedback.loading")}</p>}
    {workflow.historyError && <HistoryError workflow={workflow} />}
    {!workflow.loading && !workflow.historyError && workflow.submissions.length === 0 && <p className="wf-muted">{ui("review.noRevisions")}</p>}
    {workflow.submissions.slice().reverse().map(item => <details className="wf-history-entry" id={`wf-revision-${item.id}`} key={item.id}>
        <summary><strong>{ui("common.revision")} {item.revisionNumber}</strong><span>{item.submittedByUserName} · <When value={item.createdAt} /></span>
          <small>{item.review?.decision === "Approved" ? ui("subtasks.approvedState") : ui(item.review ? "subActivity.changes" : "subActivity.submitted")}</small></summary>
        <RevisionBody item={item} attachmentStatus />
      </details>)}
  </section>;
}
