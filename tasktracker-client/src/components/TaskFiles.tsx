import { useTranslation } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useRef, useState } from "react";
import { uploadTaskAttachment } from "../api/taskAttachmentService";
import { errorMessage } from "../api/errorMessage";
import { useTaskAttachments } from "../hooks/useTaskAttachments";
import { useTaskConversation } from "../hooks/useTaskConversation";
import type { TaskSubmission } from "../types/taskSubmission";
import { AttachmentChips, CollaborationIcon, FilePicker } from "./TaskFileControls";
import FileAtlas, {type SourceLinks} from "./FileAtlas";

export function TaskReferenceFiles({ onOpenFiles }: { onOpenFiles: () => void }) {
  const ui = useUiText();
  const t = useTranslation("fileDisplay");
  const { files, loading, error } = useTaskAttachments();
  const references = files.filter((item) => item.kind === "Task");
  return <section className="tc-references" aria-label={ui("files.taskReference")}>
    <div className="tc-section-head"><h3>{ui("files.reference")}</h3>
      <button className="tc-link" type="button" onClick={onOpenFiles}>
        {references.length || error ? ui("files.openSection") : ui("files.addReference")} <span aria-hidden="true">↗</span>
      </button></div>
    {error ? <p className="tc-muted">{ui("files.referenceFailed")}</p> : references.length ?
      <AttachmentChips files={references.slice(0, 3)} /> :
      <p className="tc-muted">{loading ? ui("files.upload") : ui("files.noReferences")}</p>}
    {references.length > 3 && <span className="tc-muted">{t("remaining", { count: references.length - 3 })}</span>}
  </section>;
}

export default function TaskFiles({ active = true, revisions = [], canDeliver, onOpenWork, openMessage, openRevision }: SourceLinks & {
  active?: boolean; revisions?: Pick<TaskSubmission, "id" | "revisionNumber">[]; canDeliver: boolean; onOpenWork: () => void;
}) {
  const ui = useUiText();
  const { taskId } = useTaskConversation();
  const { files, loading, error, refresh } = useTaskAttachments();
  const [selected, setSelected] = useState<File | null>(null);
  const [uploading, setUploading] = useState(false);
  const [failure, setFailure] = useState("");
  const [notice, setNotice] = useState("");
  const guard = useRef(false);

  const send = async () => {
    if (!selected || guard.current) return;
    guard.current = true; setUploading(true); setFailure(""); setNotice("");
    try {
      await uploadTaskAttachment(taskId, selected);
      setNotice(uiText("feedback.fileUpload"));
      setSelected(null);
    } catch (reason) {
      setFailure(errorMessage(reason, uiText("feedback.fileUploadFailed")));
    } finally {
      guard.current = false; setUploading(false);
    }
  };

  const delivery = files.filter((item) => item.kind === "Submission");
  const submissionIds = [...new Set(delivery.map((item) => item.taskSubmissionId))];
  return <section className="tc-files" aria-label={ui("files.shared")}>
    <div className="tc-view-head"><div><h2>{ui("common.files")}</h2><p>{ui("files.sharedHint")}</p></div>
      <button className="tc-icon-button" type="button" title={ui("files.refresh")} aria-label={ui("files.refresh")} disabled={loading}
        onClick={() => void refresh().catch(() => undefined)}><CollaborationIcon name="refresh" /></button>
    </div>
    {active && !error && files.length>0 && <FileAtlas files={files} revisions={revisions} openMessage={openMessage} openRevision={openRevision}/>}
    <p className="tc-muted">{ui("files.referenceHint")}{" "}
      {canDeliver ? <button type="button" className="tc-link" onClick={onOpenWork}>{ui("files.openWork")}</button>
        : ui("files.deliveryFromWork")}</p>
    <div className="tc-uploader">
      <FilePicker label={ui("files.chooseReference")} file={selected} disabled={uploading}
        onChange={(file) => { setSelected(file); setFailure(""); setNotice(""); }} />
      {selected ? <button type="button" className="tc-action tc-action--primary" disabled={uploading} onClick={() => void send()}>
        {uploading ? ui("files.uploading") : ui("files.uploadFile")}
      </button> : <span className="tc-drop-hint">{ui("files.drop")}</span>}
    </div>
    {failure && <p role="alert" className="tc-error">{failure}</p>}
    {notice && <p role="status" className="tc-notice">{notice}</p>}
    {error && <p role="alert" className="tc-error">{error} <button className="tc-link" type="button"
      onClick={() => void refresh().catch(() => undefined)}>{ui("common.retry")}</button></p>}
    {loading && !files.length && <p className="tc-muted" role="status">{ui("files.upload")}</p>}
    {!loading && !error && !files.length && <div className="tc-empty"><CollaborationIcon name="file" />
      <div><h3>{ui("files.empty")}</h3><p>{ui("files.first")}</p></div></div>}
    {(["Task", "Message"] as const).map((kind) => {
      const group = files.filter((item) => item.kind === kind);
      return group.length > 0 && <section className="tc-file-group" key={kind}>
        <h3>{kind === "Task" ? ui("files.referenceGroup") : ui("files.discussionGroup")}</h3>
        <AttachmentChips files={group} detailed />
      </section>;
    })}
    {submissionIds.length > 0 && <section className="tc-file-group"><h3>{ui("files.submission")}</h3>
      {submissionIds.map((id) => {
        const revision = revisions.find((item) => item.id === id);
        return <div className="tc-revision-group" key={id}>
          {revision && <h4>{ui("common.revision")} {revision.revisionNumber}</h4>}
          <AttachmentChips files={delivery.filter((item) => item.taskSubmissionId === id)} detailed />
        </div>;
      })}
    </section>}
  </section>;
}
