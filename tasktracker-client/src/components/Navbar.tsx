import { useUiText } from "../i18n/uiText";
import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import ThemeToggle from "./ThemeToggle";

function Navbar() {
  const ui = useUiText();
  const [menuOpen, setMenuOpen] = useState(false);

  useEffect(() => {
    if (!menuOpen) return;
    const closeOnEscape = (event: KeyboardEvent) => {
      if (event.key === "Escape") setMenuOpen(false);
    };
    window.addEventListener("keydown", closeOnEscape);
    return () => window.removeEventListener("keydown", closeOnEscape);
  }, [menuOpen]);

  return (
    <header className="navbar">
      <Link to="/" className="navbar-logo" onClick={() => setMenuOpen(false)}>
        <span className="navbar-logo-mark" aria-hidden="true">T</span><span>TaskTracker</span>
      </Link>

      <button type="button" className="navbar-menu-button" aria-expanded={menuOpen}
        aria-controls="primary-navigation" onClick={() => setMenuOpen((current) => !current)}>
        <svg className="navigation-icon" aria-hidden="true" viewBox="0 0 24 24"><path d="M4 7h16M4 12h16M4 17h16" /></svg>{ui("nav.menu")}      </button>

      <nav id="primary-navigation" className={`navbar-links${menuOpen ? " navbar-links--open" : ""}`}
        aria-label={ui("nav.primary")}>
        <Link to="/" onClick={() => setMenuOpen(false)}>{ui("nav.home")}</Link>
        <Link to="/login" onClick={() => setMenuOpen(false)}>{ui("auth.signIn")}</Link>
        <ThemeToggle compact className="navbar-theme-toggle" />
        <Link className="navbar-register-link" to="/register" onClick={() => setMenuOpen(false)}>{ui("auth.create")}</Link>
      </nav>
    </header>
  );
}

export default Navbar;
