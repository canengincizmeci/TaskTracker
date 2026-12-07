import { messages } from "./catalog";
import type { Language } from "./language";
import { translate } from "./localeContext";
import type { Notification } from "../types/notification";

export function notificationText(notification: Notification, language: Language) {
  const { title, message, templateKey, templateTaskTitle, templateActorName, templateRevision } = notification;
  if (!templateKey?.endsWith("_v1") || templateTaskTitle == null) return { title, message };
  const stem = templateKey.slice(0, -3);
  const titleKey = `${stem}_title` as keyof typeof messages.notifications;
  const bodyKey = `${stem}_body` as keyof typeof messages.notifications;
  if (!Object.hasOwn(messages.notifications, titleKey) || !Object.hasOwn(messages.notifications, bodyKey))
    return { title, message };

  const parameters = { task: templateTaskTitle, actor: templateActorName, revision: templateRevision };
  const required = messages.notifications[bodyKey][0].matchAll(/\{(task|actor|revision)\}/g);
  if (Array.from(required).some(([, key]) => parameters[key as keyof typeof parameters] == null))
    return { title, message };

  return {
    title: translate(language, "notifications", titleKey),
    message: translate(language, "notifications", bodyKey, {
      task: templateTaskTitle, actor: templateActorName ?? "", revision: templateRevision ?? 0,
    }),
  };
}
