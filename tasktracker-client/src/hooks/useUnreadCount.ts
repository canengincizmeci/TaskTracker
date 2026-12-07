import { useEffect, useState } from "react";
import { getUnreadCount, UNREAD_COUNT_EVENT } from "../api/notificationService";
import { notificationHubConnection, onNotificationReconnect } from "../services/signalRService";

export function useUnreadCount(account: string | null) {
  const [snapshot, setSnapshot] = useState<{ account: string; count: number }>();
  useEffect(() => {
    if (account === null) return;
    const controller = new AbortController();
    let inFlight = false;
    let dirty = false;

    const refresh = async () => {
      dirty = true;
      if (inFlight) return;
      inFlight = true;
      try {
        while (dirty && !controller.signal.aborted) {
          dirty = false;
          try {
            const count = await getUnreadCount(controller.signal);
            if (!dirty && !controller.signal.aborted) setSnapshot({ account, count });
          } catch {
            // Keep the last successful snapshot until the next notification, change or focus.
          }
        }
      } finally {
        inFlight = false;
      }
    };
    notificationHubConnection.on("ReceiveNotification", refresh);
    const removeReconnectListener = onNotificationReconnect(refresh);
    window.addEventListener(UNREAD_COUNT_EVENT, refresh);
    window.addEventListener("focus", refresh);
    void refresh();
    return () => {
      controller.abort();
      notificationHubConnection.off("ReceiveNotification", refresh);
      removeReconnectListener();
      window.removeEventListener(UNREAD_COUNT_EVENT, refresh);
      window.removeEventListener("focus", refresh);
    };
  }, [account]);
  return snapshot && snapshot.account === account ? snapshot.count : 0;
}
