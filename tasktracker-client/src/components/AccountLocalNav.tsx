import { useUiText } from "../i18n/uiText";
import { NavLink } from "react-router-dom";

export default function AccountLocalNav() {
  const ui = useUiText();
  return (
    <nav className="account-local-nav" aria-label={ui("account.settings")}>
      <NavLink
        to="/profile"
        end
        className={({ isActive }) =>
          isActive
            ? "account-local-nav__link account-local-nav__link--active"
            : "account-local-nav__link"
        }
      >
        {ui("account.profile")}
      </NavLink>
      <NavLink
        to="/settings/security"
        end
        className={({ isActive }) =>
          isActive
            ? "account-local-nav__link account-local-nav__link--active"
            : "account-local-nav__link"
        }
      >
        {ui("account.security")}
      </NavLink>
      <NavLink
        to="/settings/privacy"
        end
        className={({ isActive }) =>
          isActive
            ? "account-local-nav__link account-local-nav__link--active"
            : "account-local-nav__link"
        }
      >
        {ui("account.privacy")}
      </NavLink>
    </nav>
  );
}
