import CharacterCount from "./CharacterCount";
import { normalizeText, validText } from "../validation/text";
import { formatDate } from "../i18n/format";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useEffectEvent, useLayoutEffect, useRef, useState, type FormEvent, type RefObject } from "react";
import { isAxiosError } from "axios";
import { deliverTaskMessage, getDiscussionAttachmentSettings } from "../api/taskCollaborationService";
import { errorMessage } from "../api/errorMessage";
import { useTaskConversation } from "../hooks/useTaskConversation";
import { useTaskAttachments } from "../hooks/useTaskAttachments";
import type { DiscussionAttachmentSettings } from "../types/taskCollaboration";
import { AttachmentChips, CollaborationIcon, DiscussionFilePicker, type SelectedDiscussionFile } from "./TaskFileControls";
import { Bookmark, BookmarkCheck, Radio } from "lucide-react";
import SignalMap from "./SignalMap";
import { useSignalText } from "./useSignalText";

function newDeliveryId() {
  if (typeof crypto.randomUUID === "function") return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const id = Array.from(bytes, value => value.toString(16).padStart(2, "0")).join("");
  return `${id.slice(0, 8)}-${id.slice(8, 12)}-${id.slice(12, 16)}-${id.slice(16, 20)}-${id.slice(20)}`;
}

export default function TaskDiscussion({ active = true, jumpRequest: jumpRequestRef }: {
  active?: boolean;
  jumpRequest?: RefObject<number | null>;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const feedback = useTranslation("workflowFeedback");
  const { taskId, messages, messageError, liveError, loading, addMessage, reload, onAccessRevoked } = useTaskConversation();
  const { files, error: fileError, refresh, refreshFresh } = useTaskAttachments();
  const [content, setContent] = useState("");
  const [selected, setSelected] = useState<SelectedDiscussionFile[]>([]);
  const [settings, setSettings] = useState<DiscussionAttachmentSettings>();
  const [settingsError, setSettingsError] = useState("");
  const [settingsRevision, setSettingsRevision] = useState(0);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState<number>();
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [retryId, setRetryId] = useState<string>();
  const sending = useRef<AbortController | null>(null);
  const composer = useRef<HTMLTextAreaElement>(null);
  const feed = useRef<HTMLOListElement>(null);
  const signal = useSignalText();
  const [mapOpen,openMap] = useState(false);
  const [collected,collect] = useState<Set<number>>(()=>new Set());
  const [anchor,highlight] = useState<number>();
  const visibleCount = messages.filter(message=>collected.has(message.id)).length;
  const following = useRef(true);
  const newest = messages.at(-1)?.id;
  function jump(id:number) {
    following.current=false;
    highlight(id);
    openMap(false);
    requestAnimationFrame(()=>{
      const row=feed.current?.querySelector<HTMLElement>(`#discussion-message-${id}`);
      row?.focus({preventScroll:true});
      row?.scrollIntoView?.({block:"center",inline:"nearest"});
    });
  }
  function insert(text:string) {
    if(!active || sending.current || retryId || !validText(text,"discussion",true))return;
    setContent(text);setNotice("");setError("");collect(new Set());openMap(false);
    requestAnimationFrame(()=>{
      composer.current?.focus();
      composer.current?.setSelectionRange(text.length,text.length);
    });
  }

  const openRequestedMessage=useEffectEvent((id:number)=>{
    if(messages.some(message=>message.id===id))jump(id);
    else document.getElementById("tab-discussion")?.focus();
  });
  useLayoutEffect(()=>{
    if(!active||jumpRequestRef?.current==null)return;
    const frame=requestAnimationFrame(()=>{
      const id=jumpRequestRef.current;
      jumpRequestRef.current=null;
      if(id!=null)openRequestedMessage(id);
    });
    return ()=>cancelAnimationFrame(frame);
  },[active,jumpRequestRef]);

  useLayoutEffect(() => {
    const list = feed.current;
    if (!list || !active) return;
    const follow = () => {
      if (following.current && list.clientHeight) list.scrollTop = list.scrollHeight;
    };
    follow();
    if (typeof ResizeObserver !== "function") return;
    const observer = new ResizeObserver(follow);
    observer.observe(list);
    return () => observer.disconnect();
  }, [active, newest]);

  useEffect(() => {
    if (!active) return;
    const request = new AbortController();
    getDiscussionAttachmentSettings(taskId, request.signal).then(value => {
      if (!request.signal.aborted) { setSettings(value); setSettingsError(""); }
    }).catch(reason => {
      if (request.signal.aborted) return;
      setSettingsError(uiText("deliveryFeedback.scanAvailability"));
      if (isAxiosError(reason) && reason.response?.status === 403) onAccessRevoked();
    });
    return () => request.abort();
  }, [active, onAccessRevoked, settingsRevision, taskId]);

  useEffect(() => () => sending.current?.abort(), []);

  const canSend = validText(content, "discussion", selected.length === 0) &&
    (!selected.length || Boolean(settings?.uploadsEnabled) || Boolean(retryId));
  async function send(event: FormEvent) {
    event.preventDefault();
    if (!active || sending.current || !canSend) return;
    const id = retryId ?? newDeliveryId();
    const request = new AbortController();
    sending.current = request;
    setBusy(true); setProgress(undefined); setError(""); setNotice("");
    try {
      const message = await deliverTaskMessage(taskId, id, normalizeText(content), selected.map(item => item.file), request.signal, percent => {
        if (!request.signal.aborted) setProgress(percent);
      });
      if (request.signal.aborted) return;
      following.current = true;
      addMessage(message); setContent(""); setSelected([]); setRetryId(undefined);
      setNotice(selected.length ? uiText("feedback.messageWithFiles") : uiText("feedback.messageSent"));
      if (selected.length) void refreshFresh().catch(() => undefined);
    } catch (reason) {
      if (request.signal.aborted) return;
      const response = isAxiosError<{ code?: string }>(reason) ? reason.response : undefined;
      if (response?.status === 403) {
        onAccessRevoked();
        return;
      }
      const knownUnavailable = response?.data?.code === "discussion_upload_unavailable" ||
        response?.data?.code === "file_scan_unavailable";
      if (!response || (response.status >= 500 && !knownUnavailable)) {
        setRetryId(id);
        setError(uiText("feedback.messageUncertain"));
      } else {
        const message = errorMessage(reason, response.status === 413 ? uiText("feedback.filesTooLarge") : uiText("feedback.messageFailed"));
        setError(retryId ? feedback("retryOriginal", { detail: message }) : message);
      }
    } finally {
      if (sending.current === request) sending.current = null;
      if (!request.signal.aborted) setBusy(false);
    }
  }

  const messageFiles = new Map<number, typeof files>();
  for (const file of files) {
    if (file.kind !== "Message" || file.taskMessageId == null) continue;
    const bucket = messageFiles.get(file.taskMessageId);
    if (bucket) bucket.push(file); else messageFiles.set(file.taskMessageId, [file]);
  }

  return <section className="tc-discussion" aria-label={ui("collaboration.discussionName")}>
    <div className="tc-view-head"><div><h2>{ui("collaboration.discussion")}</h2><p>{ui("collaboration.discussionHint")}</p></div>
      {messages.length>0 && <button className="signal-open" type="button" onClick={()=>openMap(true)}>
        <Radio size={16}/>{signal.title}{!!visibleCount&&<b>{visibleCount}</b>}
      </button>}
      <button className="tc-link" type="button" disabled={busy || !!retryId}
        onClick={() => composer.current?.focus()}>{ui("collaboration.write")}</button>
      <button className="tc-icon-button" type="button" aria-label={ui("collaboration.refresh")} title={ui("collaboration.refresh")} disabled={loading}
        onClick={() => { void reload(); void refresh().catch(() => undefined); setSettingsRevision(value => value + 1); }}>
        <CollaborationIcon name="refresh" /></button>
    </div>
    {active && mapOpen && messages.length>0 && <SignalMap messages={messages} files={files} initial={anchor}
      picked={collected} update={collect} draft={content} locked={busy||!!retryId} close={()=>openMap(false)}
      jump={jump} insert={insert}/>}
    {liveError && <p className="tc-status" role="status">{liveError}</p>}
    {messageError && <p className="tc-error" role="alert">{messageError}</p>}
    {fileError && <p className="tc-error" role="alert">{fileError} <button type="button" className="tc-link"
      onClick={() => void refresh().catch(() => undefined)}>{ui("collaboration.retryAttachments")}</button></p>}
    {loading && !messages.length && <p className="tc-muted" role="status">{ui("collaboration.loading")}</p>}
    {!loading && !messageError && !messages.length && <div className="tc-empty">
      <CollaborationIcon name="discussion" /><div><h3>{ui("collaboration.start")}</h3><p>{ui("collaboration.firstMessage")}</p></div>
    </div>}
    {messages.length > 0 && <ol ref={feed} className="tc-messages" aria-label={ui("collaboration.latest")} tabIndex={0}
      onScroll={(event) => {
        const list = event.currentTarget;
        following.current = list.scrollHeight - list.scrollTop - list.clientHeight < 40;
      }}>
      {messages.map((item) => <li key={item.id} className="tc-message" id={`discussion-message-${item.id}`}
        tabIndex={-1} data-highlight={anchor===item.id}>
        <span aria-hidden="true" className="tc-avatar">{[...item.senderUserName.trim()][0]?.toUpperCase() || "·"}</span>
        <article><header><span className="signal-name"><strong>{item.senderUserName}</strong>
          <button type="button" className="signal-save" aria-pressed={collected.has(item.id)}
            title={(collected.has(item.id)?signal.remove:signal.choose)+" · "+signal.title}
            aria-label={(collected.has(item.id)?signal.remove:signal.choose)+" · "+item.senderUserName}
            onClick={()=>{
              const next=new Set(messages.filter(m=>collected.has(m.id)).map(m=>m.id));
              if(next.has(item.id))next.delete(item.id);else next.add(item.id);
              collect(next);
            }}>{collected.has(item.id)?<BookmarkCheck size={14}/>:<Bookmark size={14}/>}</button></span>
          <time dateTime={item.createdAt}>{formatDate(item.createdAt, { dateStyle: "medium", timeStyle: "short" }, language)}</time>
        </header>{item.content && <p>{item.content}</p>}
          <AttachmentChips files={messageFiles.get(item.id) ?? []} previewImages={active} />
          {(item.deliveryFileCount ?? 0) > (messageFiles.get(item.id)?.length ?? 0) &&
            <p className="tc-muted">{fileError ? uiText("feedback.filesUnavailable") : uiText("feedback.filesLoading")}</p>}
        </article>
      </li>)}
    </ol>}
    <form className="tc-composer" onSubmit={send}>
      <label htmlFor="workspace-message">{ui("common.message")}</label>
      <CharacterCount field="discussion" value={content}><textarea ref={composer} id="workspace-message" rows={3} value={content}
        disabled={busy || !!retryId} placeholder={ui("collaboration.compose")}
        onChange={(event) => { setContent(event.target.value); setNotice(""); setError(""); }} /></CharacterCount>
      <div className="tc-composer-tools">
        <div className="tc-discussion-picker">
          {settings && (settings.uploadsEnabled || selected.length > 0) && <DiscussionFilePicker files={selected} settings={settings}
            disabled={busy || !!retryId} onChange={value => { setSelected(value); setError(""); setNotice(""); }} />}
          {settings && !settings.uploadsEnabled && <p className="tc-muted">{ui("collaboration.noUploads")}</p>}
          {settingsError && <p className="tc-error" role="alert">{settingsError} <button type="button" className="tc-link"
            onClick={() => setSettingsRevision(value => value + 1)}>{ui("collaboration.retryCheck")}</button></p>}
        </div>
        <button className="tc-action tc-action--primary" type="submit" disabled={busy || !canSend}>
          <CollaborationIcon name="send" />{busy ? uiText("deliveryFeedback.sending") : retryId ? uiText("deliveryFeedback.retryDelivery") : uiText("deliveryFeedback.send")}
        </button>
      </div>
      {busy && selected.length > 0 && <div className="tc-upload-progress">
        <progress value={progress} max={100} aria-label={ui("files.uploadProgress")} />
        <span role="status">{progress === 100 ? uiText("deliveryFeedback.scanMessage") :
          progress == null ? "Uploading attachments…" : feedback("uploadProgress", { progress })}</span>
      </div>}
    </form>
    {error && <p role="alert" className="tc-error">{error}</p>}
    {notice && <p role="status" className="tc-notice">{notice}</p>}
  </section>;
}
