import { notificationText } from "../i18n/notificationText";
import { useTranslation, useLocale } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { uiText, useUiText } from "../i18n/uiText";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import {
  getNotificationPage,
  UNREAD_COUNT_EVENT,
  markAllAsRead,
  markAsRead,
} from "../api/notificationService";
import { notificationHubConnection, onNotificationReconnect } from "../services/signalRService";
import type { Notification } from "../types/notification";
import InboxLocalNav from "../components/InboxLocalNav";
import { useAuth } from "../context/AuthContext";
import { useUnreadCount } from "../hooks/useUnreadCount";
import InboxSweep from "../components/InboxSweep";


function mergeNotifications(preferred: Notification[], incoming: Notification[]) {
  const byId = new Map(incoming.map(item => [item.id, item]));
  for (const item of preferred) byId.set(item.id, item);
  return [...byId.values()].sort((x, y) => Date.parse(y.createdAt) - Date.parse(x.createdAt) || y.id - x.id);
}

function NotificationsPage() {
  const ui = useUiText();
  const t = useTranslation("notifications");
  const { language } = useLocale();
  const [notifications, setNotifications] = useState<Notification[]>([]);
  const [located, setLocated] = useState<number>();
  const [loading, setLoading] = useState(true);
  const unreadCount = useUnreadCount(useAuth().token);
  const [nextBeforeId, setNextBeforeId] = useState<number | null>(null);
  const [markingAll, setMarkingAll] = useState(false);
  const [failure, setFailure] = useState("");
  const [actionError, setActionError] = useState<"notification.readFailed" | "notification.markAllFailed">();
  const pendingFocus = useRef<{ id: number; opener: HTMLButtonElement; row: HTMLElement }>(null);
  useLayoutEffect(() => {
    const focus = pendingFocus.current;
    if (!focus || !notifications.some(notification => notification.id === focus.id && notification.isRead)) return;
    pendingFocus.current = null;
    if (focus.row.isConnected && (document.activeElement === document.body || document.activeElement === focus.opener)) {
      focus.row.focus();
    }
  }, [notifications]);
  const request = useRef<AbortController | null>(null);
  const retryBeforeId = useRef<number | undefined>(undefined);
  const arrivals = useRef<Notification[]>([]);
  const markingAllRequest = useRef(false);

  const loadPage = useCallback(async (beforeId?: number) => {
    request.current?.abort();
    const controller = new AbortController();
    request.current = controller;
    retryBeforeId.current = beforeId;
    arrivals.current = [];
    setLoading(true);
    setFailure("");
    try {
      const page = await getNotificationPage(beforeId, controller.signal);
      if (controller.signal.aborted) return;
      const duringLoad = arrivals.current;
      setNotifications(previous => {
        if (beforeId !== undefined) return mergeNotifications(previous, page.items);
        return mergeNotifications(page.items, duringLoad);
      });
      setNextBeforeId(page.nextBeforeId);
    } catch {
      if (!controller.signal.aborted) setFailure(uiText("feedback.notificationLoad"));
    } finally {
      if (!controller.signal.aborted) {
        request.current = null;
        setLoading(false);
      }
    }
  }, []);

  useEffect(() => {
    const receive = (notification: Notification) => {
      if (request.current) arrivals.current = mergeNotifications(arrivals.current, [notification]);
      setNotifications(previous => mergeNotifications(previous, [notification]));
    };
    notificationHubConnection.on("ReceiveNotification", receive);
    const removeReconnectListener = onNotificationReconnect(() => void loadPage());
    const initial = window.setTimeout(() => void loadPage(), 0);
    return () => {
      window.clearTimeout(initial);
      request.current?.abort();
      notificationHubConnection.off("ReceiveNotification", receive);
      removeReconnectListener();
    };
  }, [loadPage]);

  const handleMarkAsRead = async (notificationId: number, opener?: HTMLButtonElement) => {
    setActionError(undefined);
    try {
      await markAsRead(notificationId);
      const row = opener?.closest<HTMLElement>("li");
      if (row && opener) pendingFocus.current = { id: notificationId, opener, row };
      const readAt = new Date().toISOString();

      setNotifications((currentNotifications) =>
        currentNotifications.map((notification) =>
          notification.id === notificationId
            ? { ...notification, isRead: true, readAt }
            : notification
        )
      );

      window.dispatchEvent(new window.Event(UNREAD_COUNT_EVENT));
    } catch {
      setActionError("notification.readFailed");
    }
  };

  const handleMarkAllAsRead = async () => {
    if (loading || markingAllRequest.current) return;
    markingAllRequest.current = true;
    setActionError(undefined);
    setMarkingAll(true);
    try {
      await markAllAsRead();
      window.dispatchEvent(new window.Event(UNREAD_COUNT_EVENT));
      await loadPage();
    } catch {
      setActionError("notification.markAllFailed");
    } finally {
      markingAllRequest.current = false;
      setMarkingAll(false);
    }
  };

  return (
    <main className="page public-page inbox-page">
      <div className="inbox-shell">
        <header className="inbox-header">
          <div>
            <p className="eyebrow">{ui("inbox.heading")}</p>
            <h1>{ui("nav.inbox")}</h1>
            <p>{ui("inbox.reviewUpdates")}</p>
          </div>
          <div className="inbox-header__actions">
            <span className="inbox-count" aria-live="polite" aria-atomic="true">{unreadCount} {ui("inbox.unread")}</span>
            <button type="button" className="secondary-button" onClick={() => void handleMarkAllAsRead()}
              disabled={loading || markingAll || unreadCount === 0}>
              {ui(markingAll ? "notification.markingAll" : "notification.markAll")}
            </button>
          </div>
        </header>

        <InboxLocalNav />
        {notifications.length>0 && <InboxSweep items={notifications} onLocate={setLocated} onOpen={id=>void handleMarkAsRead(id)}/>}

        <section className="inbox-section" aria-labelledby="notifications-title">
          <div className="inbox-section__heading">
            <div><p className="eyebrow">{ui("inbox.updates")}</p><h2 id="notifications-title">{ui("inbox.notifications")}</h2></div>
          </div>

          {failure && <p role="alert" className="inbox-alert">{failure}{" "}
            <button className="tw-inline-action" type="button" onClick={() => void loadPage(retryBeforeId.current)}>{ui("common.retry")}</button>
          </p>}
          {actionError && <p role="alert" className="inbox-alert">{ui(actionError)}</p>}
          {loading && <div className="inbox-state" role="status">{ui("inbox.loading")}</div>}
          {!loading && !failure && notifications.length === 0 && <div className="inbox-state">
            <strong>{ui("inbox.empty")}</strong><span>{ui("inbox.future")}</span></div>}
          {notifications.length > 0 && <ol className="inbox-list">
            {notifications.map((notification) => {
              const text = notificationText(notification, language);
              return (
              <li className={`inbox-row${notification.isRead ? " inbox-row--read" : " inbox-row--unread"}`}
                key={notification.id} id={`inbox-note-${notification.id}`} tabIndex={-1} aria-label={text.title}>
                <div className="inbox-row__marker" aria-hidden="true" />
                <div className="inbox-row__content">
                  <div className="inbox-row__title-line">
                    <h3>{text.title}</h3>
                    <span className={`inbox-status${notification.isRead ? "" : " inbox-status--unread"}`}>
                      {ui(notification.isRead ? "inbox.read" : "inbox.unread")}
                    </span>
                  </div>
                  <p>{text.message}</p>
                  <time dateTime={notification.createdAt}>{formatDate(notification.createdAt, { dateStyle: "medium", timeStyle: "short" }, language)}</time>
                </div>
                <div className="inbox-row__actions">
                  {located===notification.id&&<button className="tw-inline-action" type="button" onClick={()=>{
                    const sweep=document.querySelector(".isw");
                    sweep?.scrollIntoView({block:"center"});
                    sweep?.querySelector<HTMLButtonElement>(".isw-node[aria-pressed=true],.isw-toggle[aria-expanded=false]")?.focus({preventScroll:true});
                    setLocated(undefined);
                  }}>{language==="tr"?"Taramaya dön":"Back to sweep"} ↑</button>}
                  {notification.redirectUrl && <Link className="primary-button" to={notification.redirectUrl}
                    aria-label={t("open", { title: text.title })} onClick={() => {
                      if (!notification.isRead) void handleMarkAsRead(notification.id);
                    }}>{ui("common.open")}</Link>}
                  {!notification.isRead && <button type="button" className="secondary-button"
                    aria-label={t("markRead", { title: text.title })}
                    onClick={event => void handleMarkAsRead(notification.id, event.currentTarget)}>{ui("inbox.markRead")}</button>}
                </div>
              </li>
              );
            })}
          </ol>}
          {nextBeforeId !== null && !failure && <button type="button" className="secondary-button"
            disabled={loading || markingAll} onClick={() => void loadPage(nextBeforeId)}>{ui("notification.more")}</button>}
        </section>
      </div>
    </main>
  );
}

export default NotificationsPage;
