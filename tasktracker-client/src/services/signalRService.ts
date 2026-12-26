import { HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import { getValidAccessToken } from "../utils/authSession";

const apiBaseUrl = import.meta.env.VITE_API_BASE_URL.replace(/\/api\/?$/, "");

const notificationHubConnection = new HubConnectionBuilder()
  .withUrl(`${apiBaseUrl}/hubs/notifications`, {
    accessTokenFactory: async () => (await getValidAccessToken()) ?? "",
  })
  .configureLogging(LogLevel.None)
  .withAutomaticReconnect()
  .build();

const reconnectListeners = new Set<() => void>();
notificationHubConnection.onreconnected(() => reconnectListeners.forEach(listener => listener()));

export function onNotificationReconnect(listener: () => void) {
  reconnectListeners.add(listener);
  return () => { reconnectListeners.delete(listener); };
}

export { notificationHubConnection };
