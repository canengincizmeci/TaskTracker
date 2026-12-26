import { Link, NavLink } from "react-router-dom";
import { useUiText } from "../i18n/uiText";
import BrandMark from "./BrandMark";
import GuestControls from "./GuestControls";

export default function Navbar() {
  const ui = useUiText();
  return (
    <header className="launch-nav">
      <Link to="/" className="launch-brand">
        <BrandMark /> TaskTracker
      </Link>
      <GuestControls/>
      <nav id="primary-navigation" aria-label={ui("nav.primary")}>
        <NavLink to="/login">{ui("auth.signIn")}</NavLink>
        <Link className="launch-register" to="/register">{ui("auth.create")}</Link>
      </nav>
    </header>
  );
}
