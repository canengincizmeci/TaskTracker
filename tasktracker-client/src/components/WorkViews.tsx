import { startTransition, useContext, useId, useLayoutEffect, useRef, useState, type FormEvent, type RefObject } from "react";
import { createPortal } from "react-dom";
import {
  Bookmark, BookmarkPlus, CalendarDays, Check, CheckCheck, ClockAlert, Eye,
  Pencil, RotateCcw, Trash2, X,
} from "lucide-react";
import { AuthContext, type AuthContextType } from "../context/authContextValue";
import { useLocale } from "../i18n/localeContext";
import { useUiText, type UiKey } from "../i18n/uiText";
import type { WorkTaskQuery } from "../types/workDashboard";
import { textCapacityIssue } from "../validation/text";
import {
  defaultFilters, filtersFromQuery, loadViews, matches, saveViews, viewKey,
  type Filters, type View,
} from "./workViewStore";
import "../styles/work-views.css";

const copy = {
  en: {
    title:"Saved views", views:"My views", add:"Save current view", name:"View name",
    overdue:"My overdue work", review:"Awaiting my review", soon:"Due soon", recent:"Recently completed",
    reset:"All work", edit:"Rename", remove:"Delete view", save:"Save", confirm:"Delete",
    device:"The name and filters are saved on this device.", tab:"Kept in this tab until reload or sign-out.",
    temporary:"This tab only", duplicate:"Choose a different name.", failed:"Couldn’t save changes on this device.",
    removeHint:"Your tasks will stay unchanged.", current:"Current filters",
  },
  tr: {
    title:"Kayıtlı görünümler", views:"Görünümlerim", add:"Bu görünümü kaydet", name:"Görünüm adı",
    overdue:"Geciken işlerim", review:"İncelememi bekleyenler", soon:"Teslimi yaklaşanlar", recent:"Son tamamlananlar",
    reset:"Tüm işler", edit:"Adını değiştir", remove:"Görünümü sil", save:"Kaydet", confirm:"Sil",
    device:"Ad ve filtreler bu cihaza kaydedilir.", tab:"Sayfa yenilenene veya oturum kapanana kadar bu sekmede kalır.",
    temporary:"Sadece bu sekmede", duplicate:"Farklı bir ad seçin.", failed:"Değişiklikler bu cihaza kaydedilemedi.",
    removeHint:"Görevleriniz değişmeden kalacak.", current:"Geçerli filtreler",
  },
};

const presets = [
  ["overdue", ClockAlert, {scope:"assigned", due:"overdue"}],
  ["soon", CalendarDays, {due:"soon", sort:"priority"}],
  ["review", Eye, {scope:"owned", status:"InReview", sort:"reviewAge"}],
  ["recent", CheckCheck, {status:"Completed", sort:"recent"}],
] as const;

const scopeKeys = {all:"work.scopeAll", owned:"work.scopeOwned", shared:"work.scopeShared", assigned:"work.scopeAssigned"} as const;
const dueKeys = {all:"work.dateAll", none:"work.dateNone", today:"work.dateToday", soon:"work.dateSoon", overdue:"work.dateOverdue"} as const;
const sortKeys = {due:"work.sortDue", priority:"work.sortPriority", recent:"work.sortRecent", reviewAge:"work.sortReviewAge"} as const;

function description(filters: Filters, ui: (key:UiKey) => string) {
  const {scope,search,status,priority,due,sort} = filters;
  return [ui(scopeKeys[scope]),status && ui(`work.status${status}`),priority && ui(`priority.${priority}`),
    due !== "all" && ui(dueKeys[due]), ui(sortKeys[sort]),search && "“"+search+"”"].filter(Boolean).join(" · ");
}

type Props = {query: WorkTaskQuery; apply: (filters: Filters & {page: number}) => void};

export default function WorkViews(props: Props) {
  const auth = useContext(AuthContext);
  if (!auth?.token) return null;
  return <PersonalViews key={auth.token} auth={auth} {...props}/>;
}

function PersonalViews({auth,query,apply}: Props & {auth:AuthContextType}) {
  const {language} = useLocale();
  const t = copy[language];
  const [{views,persistent},setViews] = useState(() => loadViews(auth));
  const [open,setOpen] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const active = views.find(view => matches(filtersFromQuery(query),view.filters));
  useLayoutEffect(() => {
    const refresh = (event: StorageEvent) => {
      if (event.key == null || event.key === viewKey(auth)) setViews(loadViews(auth));
    };
    window.addEventListener("storage",refresh);
    return () => window.removeEventListener("storage",refresh);
  },[auth]);
  return <>
    <button type="button" className="work-views-trigger" ref={trigger}
      title={active?.name ?? t.title} aria-label={t.title} aria-haspopup="dialog"
      data-active={Boolean(active)} aria-expanded={open} onClick={() => setOpen(true)}>
      <Bookmark size={16} fill={active ? "currentColor" : "none"}/>
    </button>
    {open && createPortal(<ViewPicker current={filtersFromQuery(query)} trigger={trigger}
      views={views} persistent={persistent} change={updated => {
        if (!saveViews(auth,updated,persistent)) return false;
        setViews({views:updated,persistent});
        return true;
      }} close={() => setOpen(false)} choose={filters => startTransition(() => {
        // Commit the router's query transition and dismissal together so that an
        // immediate reopen can't save the previous set of filters.
        setOpen(false);
        apply({...filters,page:1});
      })}/>, document.body)}
  </>;
}

type Editor = {mode:"add"} | {mode:"rename" | "remove"; view: View};

function ViewPicker({trigger,views,current,persistent,choose,change,close}: {
  trigger: RefObject<HTMLButtonElement | null>; views: View[]; current: Filters; persistent: boolean;
  choose:(filters: Filters) => void; change:(views: View[]) => boolean; close:() => void;
}) {
  const {language} = useLocale();
  const ui = useUiText();
  const t = copy[language];
  const heading = useId();
  const panel = useRef<HTMLDialogElement>(null);
  const [editor,setEditor] = useState<Editor>();
  const [name,setName] = useState("");
  const [failed,setFailed] = useState(false);
  const existing = editor && editor.mode !== "add" ? editor.view : undefined;
  const editing = existing?.filters ?? current;
  const removing = editor?.mode === "remove";
  const clean = name.trim();
  const duplicate = !removing && views.some(view => view !== existing &&
    view.name.toLocaleLowerCase(language)===clean.toLocaleLowerCase(language));
  const selected = views.find(view => matches(current,view.filters));
  const summary = description(current,ui);
  const input = useRef<HTMLInputElement>(null);
  const reset = useRef<HTMLButtonElement>(null);

  useLayoutEffect(() => {
    const element = panel.current!;
    element.showModal();
    const position = () => {
      const button = trigger.current?.getBoundingClientRect();
      if (!button) return;
      const above = button.top > window.innerHeight - button.bottom;
      const room = above ? button.top : window.innerHeight - button.bottom;
      const style = element.style;
      style.setProperty("--views-left",Math.max(12,Math.min(button.right-280,window.innerWidth-398))+"px");
      style.setProperty("--views-top",above ? "auto" : (button.bottom+8)+"px");
      style.setProperty("--views-bottom",above ? (window.innerHeight-button.top+8)+"px" : "auto");
      style.setProperty("--views-height", (room-20)+"px");
    };
    position();
    window.addEventListener("resize",position);
    return () => {
      window.removeEventListener("resize",position);
      element.close();
    };
  },[trigger]);

  useLayoutEffect(() => {
    if (editor && !removing) input.current?.select();
    else reset.current?.focus();
  },[editor,removing]);

  function edit(next?: Editor) {
    setFailed(false);
    setName(next && next.mode !== "add" ? next.view.name : "");
    setEditor(next);
  }
  function submit(e: FormEvent) {
    e.preventDefault();
    e.stopPropagation();
    if (!clean || duplicate || !editor) return;
    if (existing && !views.includes(existing)) { setFailed(true); return; }
    const updated = existing ? removing ? views.filter(view => view !== existing)
      : views.map(view => view === existing ? {...view, name:clean} : view)
      : [{name:clean,filters:current},...views];
    if (change(updated)) edit();
    else setFailed(true);
  }
  return <dialog ref={panel} className="work-views" aria-labelledby={heading}
    onCancel={e => {e.preventDefault(); if (editor) edit(); else close();}}
    onKeyDown={event => { if (event.key === "/") event.stopPropagation(); }}
    onClick={e => { if (e.target === e.currentTarget) close(); }}>
    <div>
      <header><h2 id={heading}><Bookmark size={17}/>{!editor ? t.title : removing ? t.remove : existing ? t.edit : t.add}</h2>
        <button type="button" title={ui("common.closeDialog")} aria-label={ui("common.closeDialog")} onClick={close}><X size={17}/></button>
      </header>
      {editor ? <form onSubmit={submit}>
        {removing ? <strong>{existing?.name}</strong> : <label>{t.name}
          <input autoComplete="off" aria-invalid={duplicate} ref={input} maxLength={40}
            value={name} onChange={e => setName(e.target.value)}/>
        </label>}
        <p>{description(editing,ui)}</p>
        <small>{removing ? t.removeHint : persistent && !editing.search ? t.device : t.tab}</small>
        {(duplicate || failed) && <p role="alert">{duplicate ? t.duplicate : t.failed}</p>}
        <footer><button ref={reset} type="button" onClick={() => edit()}>{ui("common.cancel")}</button>
          <button type="submit" className={removing ? "views-remove" : "views-save"} disabled={!clean || duplicate}>
            {removing ? t.confirm : t.save}
          </button>
        </footer>
      </form> : <>
        <div className="views-presets">
          {presets.map(([key,Icon,filters]) => {
            const selection = {...defaultFilters,...filters};
            return <button key={key} type="button" data-view={key} aria-pressed={matches(current,selection)}
              title={description(selection,ui)} onClick={() => choose(selection)}>
              <Icon size={17}/>{t[key]}
            </button>;
          })}
        </div>
        <div className="views-subhead">
          <h3>{t.views} <small>{views.length}</small></h3>
          <button type="button" ref={reset} onClick={() => choose(defaultFilters)}><RotateCcw size={13}/>{t.reset}</button>
        </div>
        <div className="views-list">
          {views.map(view => {
            const text = description(view.filters,ui);
            return <div key={view.name} data-active={view === selected}>
              <button type="button" onClick={() => choose(view.filters)} aria-pressed={view === selected} title={text}>
                {view === selected ? <Check size={16}/> : <Bookmark size={15}/>}
                <span><strong>{view.name}</strong>
                  <small>{(!persistent || view.filters.search) && t.temporary+" · "}{text}</small>
                </span>
              </button>
              <button type="button" title={t.edit} aria-label={t.edit+" · "+view.name} onClick={() => edit({mode:"rename",view})}><Pencil size={14}/></button>
              <button type="button" title={t.remove} aria-label={t.remove+" · "+view.name} onClick={() => edit({mode:"remove",view})}><Trash2 size={15}/></button>
            </div>;
          })}
        </div>
        {!selected && !textCapacityIssue(current.search,"search") && <button className="views-add" type="button"
          title={t.current+" · "+summary} onClick={() => edit({mode:"add"})}>
          <BookmarkPlus size={18}/><span><strong>{t.add}</strong><small>{summary}</small></span>
        </button>}
      </>}
    </div>
  </dialog>;
}
