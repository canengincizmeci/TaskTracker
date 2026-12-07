import { formatDate } from "../i18n/format";
import { useLocale } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useState } from "react";
import axiosClient from "../api/axiosClient";
import { errorMessage } from "../api/errorMessage";
import { permissionText, type TaskPermission } from "../types/taskPermission";

type Participant = {
  userId: number;
  userName: string;
  permission: TaskPermission | null;
  sharedAt: string | null;
};

export default function TaskParticipants({ taskId }: { taskId: number }) {
  const ui = useUiText();
  const { language } = useLocale();
  const [participants, setParticipants] = useState<Participant[] | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    let cancelled = false;
    axiosClient.get<Participant[]>(`/TaskShare/task-participants/${taskId}`).then(({ data }) => {
      if (!cancelled) setParticipants(data);
    }).catch((reason: unknown) => {
      if (!cancelled) setError(errorMessage(reason, uiText("feedback.participantsLoad")));
    });
    return () => { cancelled = true; };
  }, [taskId]);

  return <section className="task-detail-section" aria-label={ui("common.participants")}>
    <h2>{ui("common.participants")}</h2>
    {error && <p role="alert" className="error-message">{error}</p>}
    {!participants && !error && <p>{ui("collaboration.loadingParticipants")}</p>}
    {participants?.length === 0 && <p>{ui("collaboration.noParticipants")}</p>}
    <ul>{participants?.map((participant) => <li key={participant.userId}>
      <strong>{participant.userName}</strong> — {permissionText(participant.permission)}
      {participant.sharedAt && <span> · {ui("common.joined")} {formatDate(participant.sharedAt, { dateStyle: "medium", timeStyle: "short" }, language)}</span>}
    </li>)}</ul>
  </section>;
}
