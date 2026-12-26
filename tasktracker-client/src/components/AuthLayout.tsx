import { useUiText } from "../i18n/uiText";
import type { ReactNode } from "react";
import { Link } from "react-router-dom";
import { LockKeyhole } from "lucide-react";
import BrandMark from "./BrandMark";
import GuestControls from "./GuestControls";
import NexusLandingHero3D from "../features/nexus-3d/NexusLandingHero3D";

type AuthLayoutProps = {
  eyebrow: string;
  title: string;
  description: string;
  children: ReactNode;
  footer?: ReactNode;
};

export default function AuthLayout({ eyebrow, title, description, children, footer }: AuthLayoutProps) {
  const ui = useUiText();
  const logo = <><BrandMark/><strong>TaskTracker</strong></>;
  return <main className="public-auth-page">
    <section className="public-auth-shell">
      <aside className="public-auth-brand" aria-label={ui("auth.about")}>
        <Link className="public-auth-logo" to="/" aria-label={ui("auth.home")}>{logo}</Link>
        <div className="public-auth-art" aria-hidden="true"><NexusLandingHero3D paused /></div>
        <div className="public-auth-brand__message">
          <h2>{ui("auth.brandOwnership")}<br /><span>{ui("auth.brandProgress")}</span></h2>
          <p>{ui("auth.brandSummary")}</p>
        </div>
      </aside>

      <div className="public-auth-workspace">
        <div className="public-auth-utility">
          <Link className="public-auth-mobile-brand" to="/" aria-label={ui("auth.home")}>{logo}</Link>
          <GuestControls/>
        </div>
        <section className="public-auth-panel" aria-labelledby="auth-page-title">
          <header className="public-auth-panel__header">
            <p className="public-auth-eyebrow">{eyebrow}</p>
            <h1 id="auth-page-title">{title}</h1>
            <p>{description}</p>
          </header>
          {children}
          {footer && <footer className="public-auth-panel__footer">{footer}</footer>}
        </section>
        <p className="public-auth-legal"><LockKeyhole size={13} aria-hidden="true"/>{ui("auth.secure")}</p>
      </div>
    </section>
  </main>;
}
