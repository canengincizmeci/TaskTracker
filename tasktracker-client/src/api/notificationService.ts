import axiosClient from "./axiosClient";
import type { Notification } from "../types/notification";

export const UNREAD_COUNT_EVENT = "notification-unread-count-change";

export async function getNotificationPage(beforeId?: number, signal?: AbortSignal) {
  const { data } = await axiosClient.get<{ items: Notification[]; nextBeforeId: number | null }>(
    "/Notification/user-notifications/page", { params: { beforeId }, signal });
  return data;
}

export async function getUnreadCount(signal: AbortSignal) {
  const { data } = await axiosClient.get<{ count: number }>("/Notification/unread-count", { signal });
  return data.count;
}

async function markAsRead(notificationId: number): Promise<string> {
  const response = await axiosClient.post(
    `/Notification/mark-as-read/${notificationId}`
  );

  return response.data;
}

async function markAllAsRead(): Promise<string> {
  const response = await axiosClient.post(
    "/Notification/mark-all-as-read"
  );

  return response.data;
}

export {
  markAsRead,
  markAllAsRead
};
