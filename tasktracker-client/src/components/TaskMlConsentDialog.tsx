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
  const policyVersion = collaborative ? task.collaborativeMlConsent?.currentPolicyVersion : undefined;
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
      if (initial.policyVersion)
        await updateTaskCollaborativeMlConsent(task.id, granted, initial.version, initial.policyVersion);
      else
        await updateTaskMlConsent(task.id, granted, initial.version);
      await onSaved();
    } catch (reason) {
      if (isAxiosError(reason) && reason.response?.status === 409) {
        setStale(true);
        await refreshTask().catch(() => undefined);
      } else {
        setError("Veri kullanım izni kaydedilemedi. Görev durumunu kontrol edip tekrar deneyin.");
      }
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  return <TaskDialog title={collaborative ? "İşbirlikli ML veri kullanım izni" : "Makine öğrenmesi veri kullanım izni"}
    onClose={onClose} opener={opener} busy={busy}>
    <form onSubmit={save} lang="tr">
      <MlConsentCheckbox collaborative={collaborative} checked={granted} disabled={busy || changed} onChange={setGranted} />
      {collaborative && task.isOwner && <p>Dışa aktarım için görev sahibinin veri kullanım izni ve katkıda bulunan herkesin işbirlikli kullanım izni gerekir.</p>}
      <p>Daha önce indirilmiş veri setleri ve eğitilmiş modeller otomatik olarak güncellenmez.</p>
      {(error || changed) && <p className="tw-notice tw-notice--error" role="alert">
        {changed ? "Görev değişti. Güncel izni görmek için bu pencereyi kapatıp yeniden açın." : error}
      </p>}
      <div className="tw-dialog-actions">
        <button className="tw-control" type="button" disabled={busy} onClick={onClose}>Vazgeç</button>
        <button className="tw-control tw-control--primary" type="submit"
          disabled={busy || changed || granted === initial.granted}>{busy ? "Kaydediliyor…" : "İzni kaydet"}</button>
      </div>
    </form>
  </TaskDialog>;
}
