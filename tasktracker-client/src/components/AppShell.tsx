import { useTranslation } from "../i18n/localeContext";
import { useUiText, type UiKey } from "../i18n/uiText";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { Link, NavLink, useLocation, useNavigate } from "react-router-dom";
import { useUnreadCount } from "../hooks/useUnreadCount";
import { useAuth } from "../context/AuthContext";
import ThemeToggle from "./ThemeToggle";

type ShellIconName =
  | "work"
  | "workspace"
  | "inbox"
  | "create"
  | "admin"
  | "profile"
  | "security"
  | "logout"
  | "menu"
  | "close";

function ShellIcon({ name }: { name: ShellIconName }) {
  const paths: Record<ShellIconName, ReactNode> = {
    work: <><path d="M4 7.5h16v11H4z" /><path d="M8 7.5V5h8v2.5M4 12h16M10 12v2h4v-2" /></>,
    workspace: <><path d="M4 5h7v6H4zM13 5h7v6h-7zM4 13h7v6H4zM13 13h7v6h-7z" /></>,
    inbox: <><path d="M4 5h16v14H4z" /><path d="M4 14h4l2 2h4l2-2h4" /></>,
    create: <path d="M12 5v14M5 12h14" />,
    admin: <><path d="M12 3 5 6v5c0 4.6 2.9 8 7 10 4.1-2 7-5.4 7-10V6z" /><path d="m9 12 2 2 4-4" /></>,
    profile: <><circle cx="12" cy="8" r="3" /><path d="M5 20c.6-4 3-6 7-6s6.4 2 7 6" /></>,
    security: <><rect x="5" y="10" width="14" height="10" rx="2" /><path d="M8 10V7a4 4 0 0 1 8 0v3" /></>,
    logout: <><path d="M10 5H5v14h5M14 8l4 4-4 4M9 12h9" /></>,
    menu: <path d="M4 7h16M4 12h16M4 17h16" />,
    close: <path d="m6 6 12 12M18 6 6 18" />,
  };

  return <svg className="navigation-icon" aria-hidden="true" viewBox="0 0 24 24">{paths[name]}</svg>;
}

function UnreadBadge({ count }: { count: number }) {
  if (count <= 0) return null;
  return <span className="app-shell__unread" aria-hidden="true">{count > 99 ? "99+" : count}</span>;
}

function pageTitle(pathname: string, ui: (key: UiKey) => string) {
  if (pathname === "/dashboard") return ui("nav.myWork");
  if (pathname === "/workspaces") return ui("nav.workspaces");
  if (pathname.startsWith("/workspaces/")) return ui("common.workspace");
  if (pathname === "/notifications") return ui("nav.inbox");
  if (pathname === "/tasks/create-task") return ui("common.createTask");
  if (pathname.startsWith("/tasks/task-detail/")) return ui("nav.taskDetails");
  if (pathname.startsWith("/tasks/task-share/")) return ui("nav.shareTask");
  if (pathname.startsWith("/tasks/invitations")) return ui("inbox.invites");
  if (pathname === "/profile") return ui("account.profile");
  if (pathname === "/settings/security") return ui("account.security");
  if (pathname === "/admin-dashboard") return ui("account.admin");
  return "TaskTracker";
}

function ShellNavLink({ to, icon, label, count, end = false, active = false, onClick }: {
  to: string;
  icon: ShellIconName;
  label: string;
  count?: number;
  end?: boolean;
  active?: boolean;
  onClick?: () => void;
}) {
  const t = useTranslation("navigation");
  return <NavLink to={to} end={end} onClick={onClick}
    aria-label={count ? t("unread", { label, count }) : label}
    aria-current={active ? "page" : undefined}
    className={({ isActive }) => `app-shell__nav-link${isActive || active ? " app-shell__nav-link--active" : ""}`}>
    <ShellIcon name={icon} />
    <span>{label}</span>
    {count !== undefined && <UnreadBadge count={count} />}
  </NavLink>;
}

export default function AppShell({ children }: { children: ReactNode }) {
  const ui = useUiText();
  const navigate = useNavigate();
  const location = useLocation();
  const { isAuthenticated, token, user, logout } = useAuth();
  const displayedUnreadCount = useUnreadCount(isAuthenticated ? token : null);
  const [accountOpen, setAccountOpen] = useState(false);
  const [mobileOpen, setMobileOpen] = useState(false);
  const accountButtonRef = useRef<HTMLButtonElement>(null);
  const mobileButtonRef = useRef<HTMLButtonElement>(null);
  const mobileCloseButtonRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!accountOpen && !mobileOpen) return;
    const closeOnEscape = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      if (mobileOpen) {
        setMobileOpen(false);
        mobileButtonRef.current?.focus();
      } else {
        setAccountOpen(false);
        accountButtonRef.current?.focus();
      }
    };
    window.addEventListener("keydown", closeOnEscape);
    return () => window.removeEventListener("keydown", closeOnEscape);
  }, [accountOpen, mobileOpen]);

  const closeNavigation = () => {
    setAccountOpen(false);
    setMobileOpen(false);
  };

  const toggleMobileNavigation = () => {
    if (mobileOpen) {
      setMobileOpen(false);
      return;
    }
    setMobileOpen(true);
    window.requestAnimationFrame(() => mobileCloseButtonRef.current?.focus());
  };

  const handleLogout = () => {
    closeNavigation();
    logout();
    navigate("/login");
  };

  const accountLabel = user?.name ?? user?.email ?? ui("account.signedIn");
  const accountInitial = accountLabel.trim().charAt(0).toUpperCase() || "A";
  const pathname = location.pathname;
  const myWorkActive = pathname === "/dashboard" ||
    pathname === "/tasks/user-tasks" ||
    pathname === "/tasks/assigned-to-me" ||
    pathname === "/tasks/awaiting-review" ||
    pathname === "/tasks/shared-tasks" ||
    pathname.startsWith("/tasks/task-detail/") ||
    pathname.startsWith("/tasks/task-share/");
  const workspacesActive = pathname === "/workspaces" || pathname.startsWith("/workspaces/");
  const inboxActive = pathname === "/notifications" || pathname === "/tasks/invitations" ||
    pathname.startsWith("/tasks/invitations/");

  const accountLinks = <>
    {user?.role === "Admin" && <ShellNavLink to="/admin-dashboard" icon="admin" label={ui("account.admin")} end onClick={closeNavigation} />}
    <ShellNavLink to="/profile" icon="profile" label={ui("account.profile")} end onClick={closeNavigation} />
    <ShellNavLink to="/settings/security" icon="security" label={ui("account.security")} end onClick={closeNavigation} />
    <button type="button" className="app-shell__nav-link app-shell__logout" onClick={handleLogout}>
      <ShellIcon name="logout" /><span>{ui("account.logout")}</span>
    </button>
  </>;

  return <div className={`app-shell${user?.role === "User" ? " app-shell--user" : ""}`}>
    <a className="app-shell__skip-link" href="#main-content">{ui("nav.skip")}</a>
    <aside className="app-shell__sidebar" aria-label={ui("nav.sidebar")}>
      <Link className="app-shell__brand" to={user?.role === "Admin" ? "/admin-dashboard" : "/dashboard"}
        aria-label="TaskTracker">
        <span className="app-shell__brand-mark" aria-hidden="true">T</span>
        <span className="app-shell__brand-copy"><strong>TaskTracker</strong><small>{ui("common.workspace")}</small></span>
        <svg className="app-shell__brand-chevron" aria-hidden="true" viewBox="0 0 24 24"><path d="m9 18 6-6-6-6" /></svg>
      </Link>

      {user?.role === "User" && <Link className="app-shell__create" to="/tasks/create-task" aria-label={ui("common.createTask")}>
        <ShellIcon name="create" /><span>{ui("common.createTask")}</span>
      </Link>}

      <nav className="app-shell__primary-nav" aria-label={ui("nav.primary")}>
        <span className="app-shell__nav-label">{ui("nav.general")}</span>
        {user?.role === "User" && <>
          <ShellNavLink to="/dashboard" icon="work" label={ui("nav.myWork")} end active={myWorkActive} />
          <ShellNavLink to="/workspaces" icon="workspace" label={ui("nav.workspaces")} active={workspacesActive} />
        </>}
        <ShellNavLink to="/notifications" icon="inbox" label={ui("nav.inbox")} count={displayedUnreadCount}
          end active={inboxActive} />
        {user?.role === "Admin" && <ShellNavLink to="/admin-dashboard" icon="admin" label={ui("account.admin")} end />}
      </nav>

      <div className="app-shell__account">
        <ThemeToggle className="app-shell__theme-toggle" />
        <button ref={accountButtonRef} type="button" className="app-shell__account-button"
          aria-expanded={accountOpen} aria-controls="shell-account-navigation"
          aria-label={ui(accountOpen ? "nav.closeAccount" : "nav.openAccount")}
          onClick={() => setAccountOpen((current) => !current)}>
          <span className="app-shell__avatar" aria-hidden="true">{accountInitial}</span>
          <span className="app-shell__account-copy"><strong>{accountLabel}</strong><small>{user?.role ?? "Account"}</small></span>
          <svg className="app-shell__chevron" aria-hidden="true" viewBox="0 0 24 24"><path d="m8 10 4 4 4-4" /></svg>
        </button>
        {accountOpen && <nav id="shell-account-navigation" className="app-shell__account-popover" aria-label={ui("nav.account")}>
          {accountLinks}
        </nav>}
      </div>
    </aside>

    <div className="app-shell__main">
      <header className="app-shell__topbar">
        <button ref={mobileButtonRef} type="button" className="app-shell__mobile-trigger"
          aria-expanded={mobileOpen} aria-controls="shell-mobile-panel"
          aria-label={ui(mobileOpen ? "nav.closeAccount" : "nav.openAccount")}
          onClick={toggleMobileNavigation}>
          <ShellIcon name={mobileOpen ? "close" : "menu"} />
        </button>
        <div><span>TaskTracker</span><strong>{pageTitle(location.pathname, ui)}</strong></div>
        <div className="app-shell__topbar-actions">
          <ThemeToggle compact className="app-shell__topbar-theme" />
          <Link className="app-shell__topbar-inbox" to="/notifications"
            aria-label={`Inbox${displayedUnreadCount > 0 ? ` (${displayedUnreadCount} unread)` : ""}`}>
            <ShellIcon name="inbox" /><UnreadBadge count={displayedUnreadCount} />
          </Link>
        </div>
      </header>

      {mobileOpen && <>
        <button type="button" className="app-shell__scrim" aria-label={ui("nav.closeAccount")}
          onClick={() => {
            setMobileOpen(false);
            mobileButtonRef.current?.focus();
          }} />
        <aside id="shell-mobile-panel" className="app-shell__mobile-panel" aria-label={ui("nav.account")}>
          <header><span className="app-shell__avatar" aria-hidden="true">{accountInitial}</span>
            <div><strong>{accountLabel}</strong><small>{user?.role ?? "Account"}</small></div></header>
          <button ref={mobileCloseButtonRef} type="button" className="app-shell__mobile-panel-close"
            aria-label={ui("nav.closeAccount")} onClick={() => {
              setMobileOpen(false);
              mobileButtonRef.current?.focus();
            }}><ShellIcon name="close" /></button>
          <nav aria-label={ui("nav.administration")}>{accountLinks}</nav>
        </aside>
      </>}

      <div id="main-content" className="app-shell__content" tabIndex={-1}>{children}</div>
    </div>

    {user?.role === "User" && <nav className="app-shell__mobile-nav" aria-label={ui("nav.mobile")}>
      <ShellNavLink to="/dashboard" icon="work" label={ui("nav.myWork")} end active={myWorkActive} />
      <ShellNavLink to="/workspaces" icon="workspace" label={ui("nav.workspaces")} active={workspacesActive} />
      <ShellNavLink to="/tasks/create-task" icon="create" label={ui("nav.create")} end />
      <ShellNavLink to="/notifications" icon="inbox" label={ui("nav.inbox")} count={displayedUnreadCount}
        end active={inboxActive} />
    </nav>}
  </div>;
}
