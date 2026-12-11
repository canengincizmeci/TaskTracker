import { useUiText } from "../i18n/uiText";
import { Link } from "react-router-dom";
import BrandMark from "../components/BrandMark";
import NexusAmbientBackdrop from "../features/nexus-3d/NexusAmbientBackdrop";
import NexusLandingHero3D from "../features/nexus-3d/NexusLandingHero3D";

function HomePage() {
  const ui = useUiText();
  return (
    <main className="home-landing-page">
      <NexusAmbientBackdrop mood={0.3} disableWebGL />

      <div className="nx-landing-inner">
        <section className="landing-hero" aria-labelledby="landing-title">
          <div className="landing-hero__copy">
            <p className="landing-kicker">
              <span aria-hidden="true" /> {ui("nexus.landingTag")} · {ui("home.heroLabel")}
            </p>
            <h1 id="landing-title">{ui("home.hero")}</h1>
            <p>{ui("home.heroIntro")}</p>
            <div className="landing-actions">
              <Link className="landing-button landing-button--primary" to="/register">
                {ui("auth.create")} <span aria-hidden="true">→</span>
              </Link>
              <Link className="landing-button landing-button--secondary" to="/login">
                {ui("auth.signIn")}
              </Link>
            </div>
            <div className="landing-hero__capabilities" aria-label={ui("home.capabilities")}>
              <span>{ui("home.personal")}</span>
              <span>{ui("home.shared")}</span>
              <span>{ui("home.responsibility")}</span>
            </div>
          </div>

          <NexusLandingHero3D />
        </section>

        <section className="landing-value" aria-labelledby="landing-value-title">
          <div className="landing-value__intro">
            <p className="landing-section-kicker">{ui("home.aroundWork")}</p>
            <h2 id="landing-value-title">{ui("home.forward")}</h2>
            <p>{ui("home.nextAction")}</p>
          </div>
          <div className="landing-value__list">
            <article><span>01</span><div><h3>{ui("home.focusDay")}</h3><p>{ui("home.daily")}</p></div></article>
            <article><span>02</span><div><h3>{ui("home.lifecycle")}</h3><p>{ui("home.roleActions")}</p></div></article>
            <article><span>03</span><div><h3>{ui("home.context")}</h3><p>{ui("home.contextHint")}</p></div></article>
          </div>
        </section>

        <section className="landing-ownership" aria-labelledby="landing-ownership-title">
          <div className="landing-ownership__copy">
            <p className="landing-section-kicker">{ui("home.collaboration")}</p>
            <h2 id="landing-ownership-title">{ui("home.clearResponsibility")}</h2>
            <p>{ui("home.workspacesExplain")}</p>
            <Link to="/register">{ui("home.createWorkspace")} <span aria-hidden="true">→</span></Link>
          </div>
          <div className="landing-responsibility" aria-label={ui("home.responsibilityPreview")}>
            <header>
              <small>{ui("home.responsibilityCaps")}</small>
              <strong>{ui("home.releaseNotes")}</strong>
              <span>{ui("common.inProgress")}</span>
            </header>
            <div><span className="landing-avatar" aria-hidden="true">OW</span><p><small>{ui("common.owner")}</small><strong>{ui("home.ownerDoes")}</strong></p></div>
            <div><span className="landing-avatar landing-avatar--accent" aria-hidden="true">AS</span><p><small>{ui("common.assignee")}</small><strong>{ui("home.assigneeDoes")}</strong></p></div>
            <div><span className="landing-avatar landing-avatar--soft" aria-hidden="true">CO</span><p><small>{ui("home.collaborator")}</small><strong>{ui("home.collaboratorDoes")}</strong></p></div>
            <footer><span>{ui("home.highPriority")}</span><span>{ui("home.friday")}</span><span>{ui("home.history")}</span></footer>
          </div>
        </section>

        <section className="landing-final" aria-labelledby="landing-final-title">
          <div>
            <p className="landing-section-kicker">{ui("home.startNext")}</p>
            <h2 id="landing-final-title">{ui("home.focusWork")}</h2>
          </div>
          <div>
            <p>{ui("home.signupHint")}</p>
            <Link className="landing-button landing-button--primary" to="/register">
              {ui("auth.create")} <span aria-hidden="true">→</span>
            </Link>
          </div>
        </section>

        <footer className="landing-footer">
          <Link to="/" className="landing-footer__brand">
            <span className="navbar-logo-mark" aria-hidden="true"><BrandMark /></span>
            <strong>TaskTracker</strong>
          </Link>
          <p>{ui("home.signature")}</p>
          <nav aria-label={ui("home.footerNav")}>
            <Link to="/">{ui("nav.home")}</Link>
            <Link to="/login">{ui("auth.signIn")}</Link>
            <Link to="/register">{ui("auth.create")}</Link>
          </nav>
        </footer>
      </div>
    </main>
  );
}

export default HomePage;
