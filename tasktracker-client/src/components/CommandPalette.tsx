import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from "react";
import { useNavigate } from "react-router-dom";
import {
  ArrowDown, ArrowUp, ChevronRight, CircleCheck, CircleDashed, CircleDot,
  CircleSlash, CircleUserRound, ClockAlert, CornerDownLeft, CornerDownRight,
  Eye, Inbox, Layers, LayoutDashboard, LoaderCircle, LockKeyhole, MailPlus,
  Orbit, Plus, Search, Shield, ShieldCheck, Timer, type LucideIcon,
} from "lucide-react";
import { getWorkDashboardTasks } from "../api/workDashboardService";
import { trackSearchResults } from "../analytics/productAnalytics";
import { useAuth } from "../context/AuthContext";
import { toUniverseNodes } from "../features/task-universe/types";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import type { WorkspaceListItem } from "../types/workspace";
import type { PagedWorkTasks, WorkTaskStatus } from "../types/workDashboard";
import { useTaskStatusLabel } from "../utils/taskDisplay";
import { validationContract } from "../validation/contract.generated";
import { normalizeText, textCapacityIssue } from "../validation/text";
import type { FocusPlan } from "./focusPlan";
import { focusPlanLimit } from "./focusSession";
import "../styles/commands.css";

type Props = {
  open: boolean;
  onClose: () => void;
  isUserRole: boolean;
  isAdminRole: boolean;
  workspaces: WorkspaceListItem[];
  plan?: Pick<FocusPlan,"blocks"|"dispatch">;
};

type Command = {
  to: string;
  title: string;
  group: string;
  icon: LucideIcon;
  status?: WorkTaskStatus;
  parent?: string | null;
};

const statusIcons = {
  Pending: CircleDashed,
  InProgress: CircleDot,
  InReview: Eye,
  Completed: CircleCheck,
  Cancelled: CircleSlash,
};

// Discard private results and the query whenever the palette closes or the account changes.
export default function CommandPalette(props: Props) {
  const {token} = useAuth();
  const opener = useRef<HTMLElement | null>(null);
  useLayoutEffect(() => {
    if (!props.open) {
      // The shell sets inert on the current page before the dialog mounts.
      const remember = (e: FocusEvent) => {
        if (e.target instanceof HTMLElement) opener.current = e.target;
      };
      document.addEventListener("focusin", remember);
      return () => document.removeEventListener("focusin", remember);
    }
    const prior = opener.current;
    return () => {
      queueMicrotask(() => {
        if (prior?.isConnected && document.activeElement === document.body) {
          prior.focus({preventScroll: true});
        }
      });
    };
  }, [props.open]);
  return props.open ? <CommandDialog key={token} {...props} /> : null;
}

function CommandDialog({onClose, isUserRole, isAdminRole, workspaces, plan}: Props) {
  const ui = useUiText();
  const {language} = useLocale();
  const validation = useTranslation("validation");
  const statusLabel = useTaskStatusLabel();
  const navigate = useNavigate();
  const [draft, setDraft] = useState("");
  const [reviews,setReviews] = useState(false);
  const [selected, setSelected] = useState<string>();
  const [result, setResult] = useState<{term: string; page?: PagedWorkTasks}>();
  const input = useRef<HTMLInputElement>(null);
  const reviewButton = useRef<HTMLButtonElement>(null);
  const closeButton = useRef<HTMLButtonElement>(null);
  const query = normalizeText(draft);
  const issue = textCapacityIssue(query, "search");
  const term = isUserRole && !issue ? query : "";
  const browseReviews = isUserRole && reviews;
  const requested = !issue && (browseReviews || !!term);
  const searching = requested && result?.term !== term;
  const page = requested && result?.term === term ? result.page : undefined;

  useLayoutEffect(() => {
    const focus = () => input.current?.focus({preventScroll: true});
    if (typeof window.requestAnimationFrame === "function") focus();
    else {
      const timer = window.setTimeout(focus, 0);
      return () => window.clearTimeout(timer);
    }
  }, []);

  useEffect(() => {
    if (!requested) return;
    let current = true;
    const timer = window.setTimeout(() => {
      // The review-age feed expands a shared subtask into individual submissions.
      const filters = browseReviews ? {scope:"owned",sort:"reviewAge",status:"InReview"} as const
        : {scope:"all",sort:"recent"} as const;
      getWorkDashboardTasks({ ...filters, search: term || undefined, due: "all", page: 1, pageSize: 6 })
        .then(page => { if (current) setResult({term, page}); })
        .catch(() => { if (current) setResult({term}); });
    }, 300);
    return () => { current = false; window.clearTimeout(timer); };
  }, [term,requested,browseReviews]);

  const commands: Command[] = [];
  const general = ui("nav.general");
  if (isUserRole) {
    commands.push(
      { to: "/tasks/create-task", title: ui("common.createTask"), group: general, icon: Plus },
      { to: "/dashboard", title: ui("nav.myWork"), group: general, icon: LayoutDashboard },
      { to: "/workspaces", title: ui("nav.workspaces"), group: general, icon: Layers },
    );
    if(plan) commands.push({to:"#focus",title:ui("trail.plan"),group:general,icon:Timer});
  }
  if (isAdminRole) {
    commands.push({ to: "/admin-dashboard", title: ui("account.admin"), group: general, icon: ShieldCheck });
  }
  commands.push(
    { to: "/notifications", title: ui("nav.inbox"), group: general, icon: Inbox },
    { to: "/tasks/invitations", title: ui("inbox.invites"), group: general, icon: MailPlus },
  );
  if (isUserRole) {
    for (const ws of workspaces) {
      commands.push({ to: `/workspaces/${ws.id}`, title: ws.name, group: ui("nav.yourWorkspaces"), icon: Orbit });
    }
    commands.push(
      { to: "/dashboard?scope=assigned", title: ui("dashboard.assigned"), group: ui("nav.myWork"), icon: CircleUserRound },
      { to: "/dashboard?scope=owned&status=InReview&sort=reviewAge", title: ui("dashboard.awaitingMine"), group: ui("nav.myWork"), icon: Eye },
      { to: "/dashboard?due=overdue", title: ui("dashboard.overdue"), group: ui("nav.myWork"), icon: ClockAlert },
    );
  }
  const settings = ui("account.settings");
  commands.push(
    { to: "/profile", title: ui("account.profile"), group: settings, icon: CircleUserRound },
    { to: "/settings/security", title: ui("account.security"), group: settings, icon: LockKeyhole },
    { to: "/settings/privacy", title: ui("account.privacy"), group: settings, icon: Shield },
  );
  const needle = query.toLocaleLowerCase(language);
  const options = browseReviews ? [] : commands.filter(item =>
    item.title.toLocaleLowerCase(language).includes(needle) || item.group.toLocaleLowerCase(language).includes(needle)
  );
  if (page) {
    const items = browseReviews ? page.items.filter(task=>task.nextAction==="Review") : page.items;
    for (const node of toUniverseNodes(items.slice(0, 6))) {
      options.push({
        to: node.detailPath, title: node.focusTitle, parent: node.parentTitle, status: node.status,
        group: statusLabel(node.status), icon: node.subTaskId == null ? statusIcons[node.status] : CornerDownRight,
      });
    }
  }
  if (browseReviews && !issue && !searching) {
    const to="/dashboard?scope=owned&status=InReview&sort=reviewAge"+(term ? "&search="+encodeURIComponent(term) : "");
    options.push({to,title:ui("dashboard.awaitingMine"),group:ui("nav.myWork"),icon:Eye});
  } else if (term && !browseReviews) {
    options.push({to: `/dashboard?search=${encodeURIComponent(term)}`, title: ui("atlas.results"),
      group: page ? `${ui("common.tasks")} · ${page.totalCount}` : ui("nav.myWork"), icon: Search});
  }

  const index = Math.max(0, options.findIndex(item => item.to === selected));
  const active = options[index];
  const queueable = active?.status && plan && isUserRole;
  const queued = queueable && plan.blocks.some(block=>block.path===active.to);
  const shortcut = queueable ? ui(queued ? "horizon.remove":"horizon.add") : "";
  useLayoutEffect(() => {
    document.getElementById("jump-" + index)?.scrollIntoView?.({block:"nearest"});
  }, [index, query]);

  function go(item: Command) {
    // Dashboard searches are recorded by DashboardPage. Only record a direct task jump here.
    if (item.status && term && page) trackSearchResults("tasks", page.totalCount);
    onClose();
    if(item.to==="#focus")plan?.dispatch({type:"open"});
    else navigate(item.to);
  }

  function keyDown(event: KeyboardEvent<HTMLDivElement>) {
    if (event.nativeEvent.isComposing) return;
    if (event.key === "Escape") {
      event.preventDefault();
      onClose();
    } else if (event.key === "Tab") {
      event.preventDefault();
      const targets = [input.current,reviewButton.current,closeButton.current].filter(el=>el!=null);
      const index=targets.findIndex(el=>el===event.target);
      targets[(index+(event.shiftKey?-1:1)+targets.length)%targets.length]?.focus();
    } else if (event.target === input.current && active) {
      if (event.key === "ArrowDown" || event.key === "ArrowUp") {
        event.preventDefault();
        const offset = event.key === "ArrowDown" ? 1 : -1;
        setSelected(options[(index + offset + options.length) % options.length].to);
      } else if (event.key === "Enter") {
        event.preventDefault();
        if(event.shiftKey && plan && isUserRole) {
          // During debounce the selected option may still be a navigation shortcut.
          if(event.repeat || !queueable)return;
          if(!queued && plan.blocks.length>=focusPlanLimit)onClose();
          plan.dispatch({type:"toggleItem",item:{path:active.to,title:active.title}});
          input.current?.select();
          return;
        }
        go(active);
      }
    }
  }

  const placeholder = browseReviews ? ui("dashboard.awaitingMine") : isUserRole
    ? language === "tr" ? "Görev, çalışma alanı veya sayfa ara…" : "Find tasks, workspaces, or pages…"
    : ui("nexus.commandPlaceholder");
  const message = issue ? validation(issue, {max: validationContract.fields.search.max})
    : searching ? ui("dashboard.workLoading")
    : requested && !page ? ui("dashboard.workLoadFailed")
    : requested && !options.some(item=>item.status) ? ui("dashboard.noSearchMatch")
    : !options.length ? ui("nexus.commandEmpty") : "";

  return (
    <div className="nx-palette-backdrop" onClick={event => {if (event.target === event.currentTarget) onClose();}}>
      <div className="nx-palette" role="dialog" aria-modal="true" aria-label={ui("nexus.commandPalette")} onKeyDown={keyDown}>
        <div className="nx-palette__head">
          {searching ? <LoaderCircle size={20} className="is-spinning"/> : <Search size={20}/>}
          <input
            ref={input} type="text" role="combobox" autoComplete="off" value={draft}
            aria-autocomplete="list" aria-expanded="true" aria-controls="jump-list"
            aria-activedescendant={active && "jump-" + index} aria-describedby="jump-info"
            aria-invalid={!!issue} placeholder={placeholder} aria-label={ui("atlas.search")}
            onChange={event => {
              if (normalizeText(event.target.value) !== query) setResult(undefined);
              setDraft(event.target.value);
              setSelected(undefined);
            }}
          />
          {isUserRole && <button type="button" ref={reviewButton} className="jump-reviews"
            aria-label={ui("dashboard.awaitingMine")} title={ui("dashboard.awaitingMine")} aria-pressed={reviews}
            onClick={()=>{
              setReviews(!reviews);setSelected(undefined);setResult(undefined);
              input.current?.focus();input.current?.select();
            }}>
            <Eye size={15}/><span>{language==="tr" ? "İncelemeler" : "Reviews"}</span>
          </button>}
          <button ref={closeButton} type="button" className="nx-palette__esc" aria-label={ui("common.closeDialog")} onClick={onClose}>
            Esc
          </button>
        </div>
        <ul id="jump-list" role="listbox" className="nx-palette__list" aria-label={ui("atlas.search")}>
          {options.map((item, position) => (
            <li key={item.to} id={"jump-" + position} role="option" aria-selected={position === index}
              data-status={item.status} className="nx-palette__item" title={item.title}
              onMouseDown={event => event.preventDefault()}
              onMouseMove={() => setSelected(item.to)} onClick={() => go(item)}>
              <item.icon size={17}/>
              <span>{item.title}{item.parent && <small>{item.parent}</small>}</span>
              <small>{item.status && plan?.blocks.some(block=>block.path===item.to) &&
                <b className="jump-planned">{ui("trail.plan")} · </b>}{item.group}</small>
              {position === index ? <CornerDownLeft size={15}/> : <ChevronRight size={15}/>}
            </li>
          ))}
        </ul>
        <div id="jump-info" role="status">{message}</div>
        <footer>
          <ArrowUp size={13}/><ArrowDown size={13}/>{ui("nav.navigation")}
          <CornerDownLeft size={14}/>{ui("atlas.open")}
          {queueable && <span className="jump-shift" role="status"><kbd>Shift ↵</kbd>{shortcut}</span>}
        </footer>
      </div>
    </div>
  );
}
