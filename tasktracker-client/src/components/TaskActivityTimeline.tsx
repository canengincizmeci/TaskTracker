import { messages } from "../i18n/catalog";
import type { Language } from "../i18n/language";
import { translate, useLocale } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { useUiText } from "../i18n/uiText";
import type { TaskActivity } from "../types/taskCollaboration";

function activityText(activity: TaskActivity, language: Language): string {
  const actor = activity.actorUserName;
  const target = activity.targetUserName ?? translate(language, "activity", "Target");
  const revision = activity.revisionNumber;
  const type = activity.activityType;
  if (revision && (type === "SubmissionCreated" || type === "ChangesRequested" || type === "SubmissionApproved"))
    return translate(language, "activity", `${type}Revision`, { actor, revision });

  const key = type !== "Target" && Object.hasOwn(messages.activity, type) ? type as keyof typeof messages.activity : "Unknown";
  return translate(language, "activity", key, { actor, target });
}

export default function TaskActivityTimeline({ activities, loading, error }: {
  activities: TaskActivity[];
  loading: boolean;
  error: string;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  return <section className="tw-activity" aria-labelledby="task-activity-title">
    <h2 id="task-activity-title">{ui("common.activity")}</h2>
    {activities.length >= 100 && <p>{ui("tasks.latestActivity")}</p>}
    {error && <p role="alert" className="error-message">{error}</p>}
    {loading && <p>{ui("tasks.loadingActivity")}</p>}
    {!loading && !error && activities.length === 0 && <p>{ui("tasks.emptyActivity")}</p>}
    <ol>
      {activities.slice().reverse().map((activity) => <li key={activity.id}>
        <span>{activityText(activity, language)}</span>
        {activity.reopeningReason && <p>{activity.reopeningReason}</p>}
        <time dateTime={activity.createdAt}>{formatDate(activity.createdAt, { dateStyle: "medium", timeStyle: "short" }, language)}</time>
      </li>)}
    </ol>
  </section>;
}
