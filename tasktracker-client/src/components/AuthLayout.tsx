import { useUiText } from "../i18n/uiText";
import LanguageSelect from "./LanguageSelect";
import { useLocale } from "../i18n/localeContext";
import type { ReactNode } from "react";
import { Link } from "react-router-dom";
import ThemeToggle from "./ThemeToggle";

type AuthLayoutProps = {
  eyebrow: string;
  title: string;
  description: string;
  children: ReactNode;
  footer?: ReactNode;
};

export default function AuthLayout({ eyebrow, title, description, children, footer }: AuthLayoutProps) {
  const ui = useUiText();
  const { language, setGuestLanguage } = useLocale();
  return <main className="public-auth-page">
    <section className="public-auth-shell">
      <aside className="public-auth-brand" aria-label={ui("auth.about")}>
        <Link className="public-auth-logo" to="/" aria-label={ui("auth.home")}>
          <span aria-hidden="true">T</span><strong>TaskTracker</strong>
        </Link>
        <div className="public-auth-brand__message">
          <p className="public-auth-brand__kicker">{ui("auth.brandKicker")}</p>
          <h2>{ui("auth.brandOwnership")}<br />{ui("auth.brandProgress")}</h2>
          <p>{ui("auth.brandSummary")}</p>
        </div>
        <div className="public-auth-signals" aria-label={ui("auth.capabilities")}>
          <div><span aria-hidden="true" /><strong>{ui("auth.focus")}</strong><small>{ui("auth.focusDetail")}</small></div>
          <div><span aria-hidden="true" /><strong>{ui("auth.ownership")}</strong><small>{ui("auth.ownershipDetail")}</small></div>
          <div><span aria-hidden="true" /><strong>{ui("auth.context")}</strong><small>{ui("auth.contextDetail")}</small></div>
        </div>
      </aside>

      <div className="public-auth-workspace">
        <div className="public-auth-utility">
          <Link className="public-auth-mobile-brand" to="/" aria-label={ui("auth.home")}>
            <span>T</span><strong>TaskTracker</strong>
          </Link>
          <LanguageSelect language={language} onChange={setGuestLanguage} />
          <ThemeToggle compact className="public-auth-theme-toggle" />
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
        <p className="public-auth-legal">{ui("auth.secure")}</p>
      </div>
    </section>
  </main>;
}
