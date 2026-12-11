import { useTranslation } from "../i18n/localeContext";
import { useUiText, type UiKey } from "../i18n/uiText";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { Link, NavLink, useLocation, useNavigate } from "react-router-dom";
import { getMyWorkspaces } from "../api/workspaceService";
import { useUnreadCount } from "../hooks/useUnreadCount";
import { useAuth } from "../context/AuthContext";
import type { WorkspaceListItem } from "../types/workspace";
import NexusAmbientBackdrop from "../features/nexus-3d/NexusAmbientBackdrop";
import BrandMark from "./BrandMark";
import CommandPalette from "./CommandPalette";
import ThemeToggle from "./ThemeToggle";

type ShellIconName =
  | "work"
  | "workspace"
  | "inbox"
  | "create"
  | "admin"
  | "profile"
  | "security"
  | "privacy"
  | "logout"
  | "menu"
  | "close"
  | "search";

function ShellIcon({ name }: { name: ShellIconName }) {
  const paths: Record<ShellIconName, ReactNode> = {
    work: <><path d="M4 7.5h16v11H4z" /><path d="M8 7.5V5h8v2.5M4 12h16M10 12v2h4v-2" /></>,
    workspace: <><path d="M4 5h7v6H4zM13 5h7v6h-7zM4 13h7v6H4zM13 13h7v6h-7z" /></>,
    inbox: <><path d="M4 5h16v14H4z" /><path d="M4 14h4l2 2h4l2-2h4" /></>,
    create: <path d="M12 5v14M5 12h14" />,
    admin: <><path d="M12 3 5 6v5c0 4.6 2.9 8 7 10 4.1-2 7-5.4 7-10V6z" /><path d="m9 12 2 2 4-4" /></>,
    profile: <><circle cx="12" cy="8" r="3" /><path d="M5 20c.6-4 3-6 7-6s6.4 2 7 6" /></>,
    security: <><rect x="5" y="10" width="14" height="10" rx="2" /><path d="M8 10V7a4 4 0 0 1 8 0v3" /></>,
    privacy: <><path d="M12 3 5 6v5c0 4.6 2.9 8 7 10 4.1-2 7-5.4 7-10V6z" /><circle cx="12" cy="11" r="2" /></>,
    logout: <><path d="M10 5H5v14h5M14 8l4 4-4 4M9 12h9" /></>,
    menu: <path d="M4 7h16M4 12h16M4 17h16" />,
    close: <path d="m6 6 12 12M18 6 6 18" />,
    search: <><circle cx="11" cy="11" r="6" /><path d="m16 16 4 4" /></>,
  };

  return <svg className="navigation-icon" aria-hidden="true" viewBox="0 0 24 24">{paths[name]}</svg>;
}

function UnreadBadge({ count }: { count: number }) {
  if (count <= 0) return null;
  return <span className="app-shell__unread" aria-hidden="true">{count > 99 ? "99+" : count}</span>;
}

function pageTitle(pathname: string, ui: (key: UiKey) => string, workspaces: WorkspaceListItem[]) {
  if (pathname === "/dashboard") return ui("nav.myWork");
  if (pathname === "/workspaces") return ui("nav.workspaces");
  if (pathname.startsWith("/workspaces/")) {
    const idPart = Number(pathname.slice("/workspaces/".length).split("/")[0]);
    const match = Number.isSafeInteger(idPart) ? workspaces.find((ws) => ws.id === idPart) : undefined;
    return match ? match.name : ui("common.workspace");
  }
  if (pathname === "/notifications") return ui("nav.inbox");
  if (pathname === "/tasks/create-task") return ui("common.createTask");
  if (pathname.startsWith("/tasks/task-detail/")) return ui("nav.taskDetails");
  if (pathname.startsWith("/tasks/task-share/")) return ui("nav.shareTask");
  if (pathname.startsWith("/tasks/invitations")) return ui("inbox.invites");
  if (pathname === "/profile") return ui("account.profile");
  if (pathname === "/settings/security") return ui("account.security");
  if (pathname === "/settings/privacy") return ui("account.privacy");
  if (pathname === "/admin-dashboard") return ui("account.admin");
  return "TaskTracker";
}

function ShellNavLink({
  to,
  icon,
  label,
  count,
  end = false,
  active = false,
  onClick,
}: {
  to: string;
  icon: ShellIconName;
  label: string;
  count?: number;
  end?: boolean;
  active?: boolean;
  onClick?: () => void;
}) {
  const t = useTranslation("navigation");
  return (
    <NavLink
      to={to}
      end={end}
      onClick={onClick}
      aria-label={count ? t("unread", { label, count }) : label}
      aria-current={active ? "page" : undefined}
      className={({ isActive }) => `app-shell__nav-link${isActive || active ? " app-shell__nav-link--active" : ""}`}
    >
      <ShellIcon name={icon} />
      <span className="app-shell__nav-text">{label}</span>
      {count !== undefined && <UnreadBadge count={count} />}
    </NavLink>
  );
}

export default function AppShell({ children }: { children: ReactNode }) {
  const ui = useUiText();
  const tNav = useTranslation("navigation");
  const navigate = useNavigate();
  const location = useLocation();
  const { isAuthenticated, token, user, logout } = useAuth();
  const displayedUnreadCount = useUnreadCount(isAuthenticated ? token : null);
  const [accountOpen, setAccountOpen] = useState(false);
  const [wsOpen, setWsOpen] = useState(false);
  const [mobileOpen, setMobileOpen] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [workspaces, setWorkspaces] = useState<WorkspaceListItem[]>([]);
  const accountContainerRef = useRef<HTMLDivElement>(null);
  const accountButtonRef = useRef<HTMLButtonElement>(null);
  const wsContainerRef = useRef<HTMLDivElement>(null);
  const mobileButtonRef = useRef<HTMLButtonElement>(null);
  const mobileCloseButtonRef = useRef<HTMLButtonElement>(null);

  const isUserRole = user?.role === "User";
  const pathname = location.pathname;

  useEffect(() => {
    if (!isAuthenticated || !isUserRole) return;
    let cancelled = false;
    getMyWorkspaces()
      .then((list) => {
        if (!cancelled && Array.isArray(list)) setWorkspaces(list);
      })
      .catch(() => {});
    return () => { cancelled = true; };
  }, [isAuthenticated, isUserRole, token, pathname]);

  useEffect(() => {
    const onGlobalKey = (event: KeyboardEvent) => {
      if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "k") {
        event.preventDefault();
        setAccountOpen(false);
        setWsOpen(false);
        setMobileOpen(false);
        setPaletteOpen((prev) => !prev);
      }
    };
    window.addEventListener("keydown", onGlobalKey);
    return () => window.removeEventListener("keydown", onGlobalKey);
  }, []);

  useEffect(() => {
    if (!accountOpen && !mobileOpen && !wsOpen) return;

    const closeOnEscape = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      if (mobileOpen) {
        setMobileOpen(false);
        mobileButtonRef.current?.focus();
      } else if (wsOpen) {
        setWsOpen(false);
      } else {
        setAccountOpen(false);
        accountButtonRef.current?.focus();
      }
    };

    const closeOnOutsidePointer = (event: PointerEvent) => {
      const target = event.target as Node;
      if (accountOpen && accountContainerRef.current && !accountContainerRef.current.contains(target)) {
        setAccountOpen(false);
      }
      if (wsOpen && wsContainerRef.current && !wsContainerRef.current.contains(target)) {
        setWsOpen(false);
      }
    };

    window.addEventListener("keydown", closeOnEscape);
    document.addEventListener("pointerdown", closeOnOutsidePointer);
    return () => {
      window.removeEventListener("keydown", closeOnEscape);
      document.removeEventListener("pointerdown", closeOnOutsidePointer);
    };
  }, [accountOpen, mobileOpen, wsOpen]);

  const closeNavigation = () => {
    setAccountOpen(false);
    setWsOpen(false);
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
  const activeWorkspaces = isAuthenticated && isUserRole ? workspaces : [];
  const currentTitle = pageTitle(pathname, ui, activeWorkspaces);
  const inboxAriaLabel = displayedUnreadCount > 0
    ? tNav("unread", { label: ui("nav.inbox"), count: displayedUnreadCount })
    : ui("nav.inbox");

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

  const routeMood = pathname.startsWith("/tasks/task-detail/") ? 1.2 : pathname.startsWith("/workspaces") ? 0.6 : 0;
  const hasDedicated3DStage =
    pathname === "/dashboard" ||
    pathname === "/tasks/create-task" ||
    pathname.startsWith("/tasks/task-detail/") ||
    pathname.startsWith("/workspaces/");

  const accountLinks = (
    <>
      {user?.role === "Admin" && (
        <ShellNavLink to="/admin-dashboard" icon="admin" label={ui("account.admin")} end onClick={closeNavigation} />
      )}
      <ShellNavLink to="/profile" icon="profile" label={ui("account.profile")} end onClick={closeNavigation} />
      <ShellNavLink to="/settings/security" icon="security" label={ui("account.security")} end onClick={closeNavigation} />
      <ShellNavLink to="/settings/privacy" icon="privacy" label={ui("account.privacy")} end onClick={closeNavigation} />
      <button type="button" className="app-shell__nav-link app-shell__logout" onClick={handleLogout}>
        <ShellIcon name="logout" />
        <span className="app-shell__nav-text">{ui("account.logout")}</span>
      </button>
    </>
  );

  return (
    <div className={`app-shell app-shell--spatial${isUserRole ? " app-shell--user" : ""}`}>
      <NexusAmbientBackdrop mood={routeMood} disableWebGL={hasDedicated3DStage} />
      <a className="app-shell__skip-link" href="#main-content">{ui("nav.skip")}</a>

      {/* Floating Spatial Command Dock */}
      <header className="app-shell__dock">
        <div className="app-shell__dock-left">
          <button
            ref={mobileButtonRef}
            type="button"
            className="app-shell__mobile-trigger"
            aria-expanded={mobileOpen}
            aria-controls="shell-mobile-panel"
            aria-label={ui(mobileOpen ? "nav.closeMenu" : "nav.openMenu")}
            onClick={toggleMobileNavigation}
          >
            <ShellIcon name={mobileOpen ? "close" : "menu"} />
          </button>

          <Link
            className="app-shell__brand"
            to={user?.role === "Admin" ? "/admin-dashboard" : "/dashboard"}
            aria-label="TaskTracker"
          >
            <span className="app-shell__brand-mark" aria-hidden="true">
              <BrandMark />
            </span>
            <span className="app-shell__brand-copy">
              <strong>TaskTracker</strong>
            </span>
          </Link>

          <span className="app-shell__dock-crumb" aria-hidden="true">/</span>
          <span className="app-shell__dock-page">{currentTitle}</span>
        </div>

        {/* Center Spatial Navigation Pills (Desktop) */}
        <nav className="app-shell__dock-nav" aria-label={ui("nav.primary")}>
          {isUserRole && (
            <>
              <ShellNavLink to="/dashboard" icon="work" label={ui("nav.myWork")} end active={myWorkActive} />
              <div className="app-shell__ws-switcher" ref={wsContainerRef}>
                <ShellNavLink to="/workspaces" icon="workspace" label={ui("nav.workspaces")} active={workspacesActive} />
                {activeWorkspaces.length > 0 && (
                  <button
                    type="button"
                    className="app-shell__ws-chevron"
                    aria-expanded={wsOpen}
                    aria-label={ui("nav.yourWorkspaces")}
                    onClick={() => setWsOpen((v) => !v)}
                  >
                    <svg className="app-shell__chevron" aria-hidden="true" viewBox="0 0 24 24">
                      <path d="m8 10 4 4 4-4" />
                    </svg>
                  </button>
                )}
                {wsOpen && (
                  <div className="app-shell__ws-popover" role="region" aria-label={ui("nav.yourWorkspaces")}>
                    <span className="app-shell__nav-label">{ui("nav.yourWorkspaces")}</span>
                    {activeWorkspaces.slice(0, 6).map((ws) => (
                      <NavLink
                        key={ws.id}
                        to={`/workspaces/${ws.id}`}
                        onClick={closeNavigation}
                        className={({ isActive }) =>
                          `app-shell__workspace-link${isActive ? " app-shell__workspace-link--active" : ""}`
                        }
                      >
                        <span className="app-shell__workspace-badge" aria-hidden="true">
                          {ws.name.trim().charAt(0).toUpperCase() || "W"}
                        </span>
                        <span className="app-shell__workspace-name">{ws.name}</span>
                      </NavLink>
                    ))}
                    <Link className="app-shell__workspace-more" to="/workspaces" onClick={closeNavigation}>
                      {ui("nav.allWorkspaces")} →
                    </Link>
                  </div>
                )}
              </div>
            </>
          )}
          <ShellNavLink
            to="/notifications"
            icon="inbox"
            label={ui("nav.inbox")}
            count={displayedUnreadCount}
            end
            active={inboxActive}
          />
          {user?.role === "Admin" && (
            <ShellNavLink to="/admin-dashboard" icon="admin" label={ui("account.admin")} end />
          )}
        </nav>

        {/* Right Spatial Actions */}
        <div className="app-shell__dock-right">
          <button
            type="button"
            className="app-shell__palette-trigger"
            onClick={() => setPaletteOpen(true)}
            aria-label={ui("nexus.commandPalette")}
            title={`${ui("nexus.commandPalette")} (Ctrl+K)`}
          >
            <ShellIcon name="search" />
            <kbd>Ctrl K</kbd>
          </button>

          {isUserRole && (
            <Link className="app-shell__create" to="/tasks/create-task" aria-label={ui("common.createTask")}>
              <ShellIcon name="create" />
              <span>{ui("common.createTask")}</span>
            </Link>
          )}

          <ThemeToggle compact className="app-shell__topbar-theme" />

          <Link className="app-shell__topbar-inbox" to="/notifications" aria-label={inboxAriaLabel}>
            <ShellIcon name="inbox" />
            <UnreadBadge count={displayedUnreadCount} />
          </Link>

          <div className="app-shell__account" ref={accountContainerRef}>
            <button
              ref={accountButtonRef}
              type="button"
              className="app-shell__account-button"
              aria-expanded={accountOpen}
              aria-controls="shell-account-navigation"
              aria-label={ui(accountOpen ? "nav.closeAccount" : "nav.openAccount")}
              onClick={() => setAccountOpen((current) => !current)}
            >
              <span className="app-shell__avatar" aria-hidden="true">{accountInitial}</span>
              <span className="app-shell__account-copy">
                <strong>{accountLabel}</strong>
              </span>
              <svg className="app-shell__chevron" aria-hidden="true" viewBox="0 0 24 24">
                <path d="m8 10 4 4 4-4" />
              </svg>
            </button>
            {accountOpen && (
              <nav id="shell-account-navigation" className="app-shell__account-popover" aria-label={ui("nav.account")}>
                {accountLinks}
              </nav>
            )}
          </div>
        </div>
      </header>

      {/* Mobile Slide-Over Glass Drawer */}
      {mobileOpen && (
        <>
          <button
            type="button"
            className="app-shell__scrim"
            aria-label={ui("nav.closeMenu")}
            onClick={() => {
              setMobileOpen(false);
              mobileButtonRef.current?.focus();
            }}
          />
          <aside id="shell-mobile-panel" className="app-shell__mobile-panel" aria-label={ui("nav.navigation")}>
            <header className="app-shell__mobile-panel-header">
              <span className="app-shell__avatar" aria-hidden="true">{accountInitial}</span>
              <div className="app-shell__mobile-user">
                <strong>{accountLabel}</strong>
                <small>{user?.role ?? "Account"}</small>
              </div>
              <button
                ref={mobileCloseButtonRef}
                type="button"
                className="app-shell__mobile-panel-close"
                aria-label={ui("nav.closeMenu")}
                onClick={() => {
                  setMobileOpen(false);
                  mobileButtonRef.current?.focus();
                }}
              >
                <ShellIcon name="close" />
              </button>
            </header>

            <div className="app-shell__mobile-panel-body">
              {isUserRole && (
                <Link className="app-shell__create" to="/tasks/create-task" onClick={closeNavigation}>
                  <ShellIcon name="create" />
                  <span>{ui("common.createTask")}</span>
                </Link>
              )}

              <nav className="app-shell__mobile-section" aria-label={ui("nav.primary")}>
                <span className="app-shell__nav-label">{ui("nav.general")}</span>
                {isUserRole && (
                  <>
                    <ShellNavLink to="/dashboard" icon="work" label={ui("nav.myWork")} end active={myWorkActive} onClick={closeNavigation} />
                    <ShellNavLink to="/workspaces" icon="workspace" label={ui("nav.workspaces")} active={workspacesActive} onClick={closeNavigation} />
                  </>
                )}
                <ShellNavLink
                  to="/notifications"
                  icon="inbox"
                  label={ui("nav.inbox")}
                  count={displayedUnreadCount}
                  end
                  active={inboxActive}
                  onClick={closeNavigation}
                />
                {user?.role === "Admin" && (
                  <ShellNavLink to="/admin-dashboard" icon="admin" label={ui("account.admin")} end onClick={closeNavigation} />
                )}
              </nav>

              {isUserRole && activeWorkspaces.length > 0 && (
                <nav className="app-shell__mobile-section" aria-label={ui("nav.yourWorkspaces")}>
                  <span className="app-shell__nav-label">{ui("nav.yourWorkspaces")}</span>
                  {activeWorkspaces.slice(0, 6).map((ws) => (
                    <NavLink
                      key={ws.id}
                      to={`/workspaces/${ws.id}`}
                      onClick={closeNavigation}
                      className={({ isActive }) =>
                        `app-shell__workspace-link${isActive ? " app-shell__workspace-link--active" : ""}`
                      }
                    >
                      <span className="app-shell__workspace-badge" aria-hidden="true">
                        {ws.name.trim().charAt(0).toUpperCase() || "W"}
                      </span>
                      <span className="app-shell__workspace-name">{ws.name}</span>
                    </NavLink>
                  ))}
                </nav>
              )}

              <nav className="app-shell__mobile-section" aria-label={ui("nav.administration")}>
                <span className="app-shell__nav-label">{ui("account.settings")}</span>
                {accountLinks}
                <ThemeToggle className="app-shell__theme-toggle" />
              </nav>
            </div>
          </aside>
        </>
      )}

      {/* Main Spatial Viewport */}
      <main id="main-content" className="app-shell__content" tabIndex={-1}>
        {children}
      </main>

      {/* Mobile Floating Bottom Spatial Dock */}
      {isUserRole && (
        <nav className="app-shell__mobile-nav" aria-label={ui("nav.mobile")}>
          <ShellNavLink to="/dashboard" icon="work" label={ui("nav.myWork")} end active={myWorkActive} />
          <ShellNavLink to="/workspaces" icon="workspace" label={ui("nav.workspaces")} active={workspacesActive} />
          <ShellNavLink to="/tasks/create-task" icon="create" label={ui("nav.create")} end />
          <ShellNavLink
            to="/notifications"
            icon="inbox"
            label={ui("nav.inbox")}
            count={displayedUnreadCount}
            end
            active={inboxActive}
          />
        </nav>
      )}

      <CommandPalette
        open={paletteOpen}
        onClose={() => setPaletteOpen(false)}
        isUserRole={isUserRole}
        isAdminRole={user?.role === "Admin"}
        workspaces={activeWorkspaces}
      />
    </div>
  );
}
