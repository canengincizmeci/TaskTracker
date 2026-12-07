import { useTranslation } from "../i18n/localeContext";
import { useRef, useState, type FormEvent, type RefObject } from "react";
import { isAxiosError } from "axios";
import { updateTaskCollaborativeMlConsent, updateTaskMlConsent } from "../api/taskService";
import type { Task } from "../types/task";
import MlConsentCheckbox from "./MlConsentCheckbox";
import { TaskDialog } from "./TaskEditDialog";

export default function TaskMlConsentDialog({ task, onClose, onSaved, refreshTask, opener, collaborative = false }: {
  task: Task;
  onClose: () => void;
  onSaved: () => Promise<void>;
  refreshTask: () => Promise<number | undefined>;
  opener: RefObject<HTMLElement | null>;
  collaborative?: boolean;
}) {
  const t = useTranslation("privacy");
  const policyVersion = collaborative
    ? task.collaborativeMlConsent?.currentPolicyVersion
    : (task.mlConsent?.currentPolicyVersion ?? "1.0");
  const [initial] = useState(() => ({
    granted: (collaborative ? task.collaborativeMlConsent?.granted : task.mlConsent?.granted) === true,
    version: task.version, policyVersion,
  }));
  const [granted, setGranted] = useState(initial.granted);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [stale, setStale] = useState(false);
  const sending = useRef(false);
  const changed = stale || task.version !== initial.version || policyVersion !== initial.policyVersion ||
    (collaborative && !initial.policyVersion);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (sending.current || changed || granted === initial.granted) return;
    sending.current = true;
    setBusy(true);
    setError("");
    try {
      if (collaborative && initial.policyVersion)
        await updateTaskCollaborativeMlConsent(task.id, granted, initial.version, initial.policyVersion);
      else
        await updateTaskMlConsent(task.id, granted, initial.version, granted ? initial.policyVersion : undefined);
      await onSaved();
    } catch (reason) {
      if (isAxiosError(reason) && reason.response?.status === 409) {
        setStale(true);
        await refreshTask().catch(() => undefined);
      } else {
        setError("saveFailed");
      }
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  return <TaskDialog title={t(collaborative ? "collaborativeName" : "ownerName")}
    onClose={onClose} opener={opener} busy={busy}>
    <form onSubmit={save}>
      <MlConsentCheckbox collaborative={collaborative} checked={granted} disabled={busy || changed} onChange={setGranted} />
      {collaborative && task.isOwner && <p>{t("exportRequirements")}</p>}
      <p>{t("historical")}</p>
      {(error || changed) && <p className="tw-notice tw-notice--error" role="alert">
        {t(changed ? "stale" : "saveFailed")}
      </p>}
      <div className="tw-dialog-actions">
        <button className="tw-control" type="button" disabled={busy} onClick={onClose}>{t("cancel")}</button>
        <button className="tw-control tw-control--primary" type="submit"
          disabled={busy || changed || granted === initial.granted}>{t(busy ? "saving" : "save")}</button>
      </div>
    </form>
  </TaskDialog>;
}
