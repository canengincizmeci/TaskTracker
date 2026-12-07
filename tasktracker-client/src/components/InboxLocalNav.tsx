import { useUiText } from "../i18n/uiText";
import { NavLink } from "react-router-dom";

export default function InboxLocalNav() {
  const ui = useUiText();
  return (
    <nav className="inbox-local-nav" aria-label={ui("inbox.tabs")}>
      <NavLink to="/notifications" end className={({ isActive }) => isActive ? "inbox-local-nav__link inbox-local-nav__link--active" : "inbox-local-nav__link"}>{ui("inbox.notifications")}      </NavLink>
      <NavLink to="/tasks/invitations" className={({ isActive }) => isActive ? "inbox-local-nav__link inbox-local-nav__link--active" : "inbox-local-nav__link"}>{ui("inbox.invites")}      </NavLink>
    </nav>
  );
}
