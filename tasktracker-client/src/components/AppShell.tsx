import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { Link, NavLink, useLocation, useNavigate } from "react-router-dom";
import {
  Bell, ChevronsUpDown, ChevronDown, CircleUserRound, Inbox, Layers, LayoutDashboard,
  LockKeyhole, LogOut, MailPlus, Menu, PanelLeftClose, PanelLeftOpen, Plus, Search,
  Shield, ShieldCheck, Sun, Moon, X, type LucideIcon,
} from "lucide-react";
import { useTranslation } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import { getMyWorkspaces } from "../api/workspaceService";
import { useUnreadCount } from "../hooks/useUnreadCount";
import { useAuth } from "../context/AuthContext";
import { useTheme } from "../utils/theme";
import type { WorkspaceListItem } from "../types/workspace";
import BrandMark from "./BrandMark";
import CommandPalette from "./CommandPalette";
import FocusTimer from "./FocusTimer";
import { FocusContext } from "./focusSession";
import { useFocusPlan } from "./focusPlan";
import { decodeJwt } from "../utils/jwtHelper";

function planOwner(token:string|null) {
  const claims=token ? decodeJwt(token) : null;
  const id=claims?.["http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier"] ?? claims?.sub;
  if ((typeof id==="number" || typeof id==="string") && /^[1-9]\d*$/.test(String(id)) && Number.isSafeInteger(Number(id))) return Number(id);
}

function ShellLink({ to, label, icon: Icon, count = 0, active, onClick }: {
  to: string; label: string; icon: LucideIcon; count?: number; active?: boolean; onClick?: () => void;
}) {
  const t = useTranslation("navigation");
  return (
    <NavLink className={({isActive}) => "rail-item" + ((active ?? isActive) ? " is-current" : "")}
      to={to} onClick={onClick} title={label}
      aria-label={count ? t("unread", {label, count}) : label}>
      <Icon size={18}/><span>{label}</span>
      {count > 0 && <b aria-hidden="true">{count > 99 ? "99+" : count}</b>}
    </NavLink>
  );
}

export default function AppShell({ children }: { children: ReactNode }) {
  const ui = useUiText();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const { isAuthenticated, token, user, logout } = useAuth();
  const { theme, toggleTheme } = useTheme();
  const themeLabel = ui(theme === "dark" ? "theme.switchLight" : "theme.switchDark");
  const ThemeIcon = theme === "dark" ? Sun : Moon;
  const count = useUnreadCount(isAuthenticated ? token : null);
  const [accountOpen, setAccountOpen] = useState(false);
  const [wsOpen, setWsOpen] = useState(false);
  const [mobileOpen, setMobileOpen] = useState(false);
  const [collapsed, setCollapsed] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [spaces, setSpaces] = useState<{ token: typeof token; list: WorkspaceListItem[] }>();
  const accountRef = useRef<HTMLDivElement>(null);
  const accountButton = useRef<HTMLButtonElement>(null);
  const drawerTrigger = useRef<HTMLButtonElement>(null);
  const drawerClose = useRef<HTMLButtonElement>(null);
  const isUser = isAuthenticated && user?.role === "User";
  const admin = user?.role === "Admin";
  const workspaces = isUser && spaces?.token === token ? spaces.list : [];
  const plan = useFocusPlan(isUser ? token : null);

  useEffect(() => {
    if (!isUser) return;
    let cancelled = false;
    getMyWorkspaces().then((list) => {
      if (!cancelled && Array.isArray(list)) setSpaces({ token, list });
    }).catch(() => {});
    return () => { cancelled = true; };
  }, [isUser, token, pathname]);

  const close = useCallback(() => {
    setAccountOpen(false);
    setMobileOpen(false);
  }, []);

  useEffect(() => {
    const keyboard = (event: KeyboardEvent) => {
      if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "k" && !document.querySelector("dialog[open]")) {
        event.preventDefault();
        close();
        setPaletteOpen(open => !open);
      }
      if (event.key === "Escape") {
        if (accountOpen) {
          setAccountOpen(false);
          accountButton.current?.focus();
        } else if (mobileOpen) {
          close();
          drawerTrigger.current?.focus();
        }
      }
    };
    const outside = (event: PointerEvent) => {
      if (accountOpen && !accountRef.current?.contains(event.target as Node)) setAccountOpen(false);
    };
    window.addEventListener("keydown", keyboard);
    document.addEventListener("pointerdown", outside);
    return () => {
      window.removeEventListener("keydown", keyboard);
      document.removeEventListener("pointerdown", outside);
    };
  }, [accountOpen, close, mobileOpen]);

  useEffect(() => {
    if (!mobileOpen) return;
    drawerClose.current?.focus();
    const desktop = window.matchMedia("(min-width: 1025px)");
    desktop.addEventListener("change", close);
    return () => desktop.removeEventListener("change", close);
  }, [mobileOpen, close]);

  const name = user?.name || user?.email || ui("account.signedIn");
  const initials = name.trim().split(/\s+/).slice(0, 2).map(word => Array.from(word)[0]).join("").toUpperCase();
  const search = () => { close(); setPaletteOpen(true); };
  const brand = <Link to={admin ? "/admin-dashboard" : "/dashboard"} onClick={close}
    className="rail-brand" aria-label="TaskTracker"><BrandMark/><strong>TaskTracker</strong></Link>;
  const myWork = <ShellLink to="/dashboard" label={ui("nav.myWork")} icon={LayoutDashboard}
    active={pathname === "/dashboard" || pathname.startsWith("/tasks/task-")} onClick={close}/>;
  const inbox = <ShellLink to="/notifications" label={ui("nav.inbox")} icon={Inbox} count={count} onClick={close}/>;
  const workspaceLink = <ShellLink to="/workspaces" label={ui("nav.workspaces")} icon={Layers} onClick={close}/>;
  const create = <ShellLink to="/tasks/create-task" label={ui("nav.quickCreate")} icon={Plus} onClick={close}/>;
  const themeButton = <button type="button" className="rail-icon" title={themeLabel} aria-label={themeLabel} onClick={toggleTheme}><ThemeIcon size={18}/></button>;

  return (
    <div className="app-shell" data-mini={collapsed} data-drawer={mobileOpen}>
      <a className="app-shell__skip-link" href="#main-content">{ui("nav.skip")}</a>
      <header className="rail-mobile-header" inert={mobileOpen || paletteOpen}>
        <button type="button" className="rail-icon" aria-label={ui("nav.openMenu")} aria-expanded={mobileOpen}
          aria-controls="rail" ref={drawerTrigger} onClick={() => setMobileOpen(true)}><Menu size={20}/></button>
        {brand}
        <button type="button" className="rail-icon" aria-label={ui("atlas.search")} onClick={search}><Search size={19}/></button>
        {themeButton}
        {!isUser && <Link to="/notifications" className="rail-icon" aria-label={ui("nav.inbox")}><Bell size={18}/></Link>}
      </header>
      {mobileOpen && <button className="rail-scrim" tabIndex={-1} aria-label={ui("nav.closeMenu")} onClick={close}/>}
      <aside className="rail" id="rail" aria-label={ui("nav.sidebar")} inert={paletteOpen}>
        <div className="rail-head">
          {brand}
          <button className="rail-icon rail-collapse" type="button" onClick={() => setCollapsed(!collapsed)}
            aria-label={ui(collapsed ? "nav.expandSidebar" : "nav.collapseSidebar")}>
            {collapsed ? <PanelLeftOpen size={16}/> : <PanelLeftClose size={16}/>}
          </button>
          <button className="rail-icon rail-close" ref={drawerClose} type="button" onClick={close}
            aria-label={ui("nav.closeMenu")}><X size={18}/></button>
        </div>
        <div className="rail-scroll">
          <button type="button" className="rail-item app-shell__palette-trigger" onClick={search}
            aria-label={ui("nexus.commandPalette")} title={ui("atlas.search") + " (Ctrl+K)"}>
            <Search size={16}/><span>{ui("atlas.search")}</span><kbd>Ctrl K</kbd>
          </button>
          <nav aria-label={ui("nav.primary")}>
            {isUser && myWork}
            {admin && <ShellLink to="/admin-dashboard" icon={ShieldCheck} label={ui("account.admin")} onClick={close}/>}
            {inbox}
            <ShellLink to="/tasks/invitations" icon={MailPlus} label={ui("inbox.invites")} onClick={close}/>
            {isUser && workspaceLink}
            {isUser && pathname !== "/dashboard" && create}
          </nav>
          {workspaces.length > 0 && (
            <nav className="rail-workspaces" aria-label={ui("nav.yourWorkspaces")}>
              <button type="button" className="app-shell__ws-chevron" aria-expanded={wsOpen}
                aria-label={ui("nav.yourWorkspaces")} onClick={() => setWsOpen(!wsOpen)}>
                {ui("nav.workspaces")}<ChevronDown size={15}/>
              </button>
              <div className="app-shell__ws-popover">
                {workspaces.slice(0, wsOpen ? undefined : 4).map(ws =>
                  <NavLink key={ws.id} title={ws.name} to={`/workspaces/${ws.id}`} onClick={close}
                    className={({isActive}) => "rail-item" + (isActive ? " is-current" : "")}>
                    <i aria-hidden="true"/><span>{ws.name}</span>
                  </NavLink>
                )}
                {(wsOpen || workspaces.length > 4) && <Link className="rail-more" to="/workspaces" onClick={close}>{ui("nav.allWorkspaces")} ↗</Link>}
              </div>
            </nav>
          )}
          {isUser && <FocusTimer key={token} userId={planOwner(token)} plan={plan} onNavigate={close}/>}
        </div>
        <div className="rail-foot" ref={accountRef}>
          <button type="button" className="app-shell__account-button" aria-expanded={accountOpen} ref={accountButton}
            aria-label={ui(accountOpen ? "nav.closeAccount" : "nav.openAccount")} onClick={() => setAccountOpen(open => !open)}>
            <b>{initials}</b><span>{name}</span><ChevronsUpDown size={15}/>
          </button>
          {themeButton}
          {accountOpen && (
            <nav id="shell-account-navigation" aria-label={ui("nav.account")}>
              <ShellLink to="/profile" icon={CircleUserRound} label={ui("account.profile")} onClick={close}/>
              <ShellLink to="/settings/security" icon={LockKeyhole} label={ui("account.security")} onClick={close}/>
              <ShellLink to="/settings/privacy" icon={Shield} label={ui("account.privacy")} onClick={close}/>
              <button className="rail-item" type="button" onClick={() => {close(); logout(); navigate("/login");}}>
                <LogOut size={17}/><span>{ui("account.logout")}</span>
              </button>
            </nav>
          )}
        </div>
      </aside>
      <div id="main-content" className="app-shell__content" tabIndex={-1} inert={mobileOpen || paletteOpen}>
        <FocusContext.Provider value={isUser ? {
          target: plan.blocks[0],
          covered: plan.open || paletteOpen || mobileOpen,
          clearUnavailable: plan.clearUnavailable,
          plan: plan.blocks,
          openPlan: () => plan.dispatch({type:"open"}),
          togglePlan: (item, minutes) => plan.dispatch({type:"toggleItem", item, minutes}),
          addToPlan: (items, minutes) => plan.dispatch({type:"append", items, minutes}),
          choose: item => {
            plan.dispatch({type:"choose", item});
            setCollapsed(false);
            if (window.matchMedia("(max-width: 1024px)").matches) setMobileOpen(true);
          },
        } : null}>{children}</FocusContext.Provider>
      </div>
      {isUser && <nav className="rail-mobile-nav" aria-label={ui("nav.mobile")} inert={mobileOpen || paletteOpen}>
        {myWork}{workspaceLink}{create}{inbox}
      </nav>}
      <CommandPalette open={paletteOpen} onClose={() => setPaletteOpen(false)}
        plan={isUser ? plan : undefined}
        isUserRole={isUser} isAdminRole={admin} workspaces={workspaces} />
    </div>
  );
}
