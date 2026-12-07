import { useUiText } from "../i18n/uiText";
import { Link } from "react-router-dom";

const previewTasks = [
  { title: "home.previewLaunch", meta: "home.previewLaunchMeta", status: "work.statusInProgress", tone: "active", action: "home.previewOpen" },
  { title: "home.previewReview", meta: "home.previewReviewMeta", status: "home.previewInReview", tone: "review", action: "home.previewReviewAction" },
  { title: "home.previewAccess", meta: "home.previewAccessMeta", status: "work.statusPending", tone: "pending", action: "home.previewStart" },
] as const;

function ProductPreview() {
  const ui = useUiText();
  return <div className="landing-preview" aria-label={ui("home.productPreview")}>
    <header className="landing-preview__topbar">
      <div><span className="landing-preview__mark">T</span><strong>TaskTracker</strong></div>
      <span className="landing-preview__label">{ui("home.productView")}</span>
    </header>
    <div className="landing-preview__body">
      <section className="landing-preview__work" aria-label={ui("home.exampleTaskList")}>
        <header><div><small>{ui("home.previewWork")}</small><h2>{ui("home.attention")}</h2></div><span>{ui("home.newTask")}</span></header>
        <div className="landing-preview__scopes"><strong>{ui("home.allWork")}</strong><span>{ui("work.scopeOwned")}</span><span>{ui("collaboration.assigned")}</span><span>{ui("work.scopeShared")}</span></div>
        <div className="landing-preview__group-heading"><span>{ui("dashboard.attention")}</span><strong>3</strong></div>
        <div className="landing-preview__tasks">
          {previewTasks.map((task) => <article className="landing-preview-task" key={ui(task.title)}>
            <span className={`landing-preview-task__signal landing-preview-task__signal--${task.tone}`} aria-hidden="true" />
            <div><h3>{ui(task.title)}</h3><p>{ui(task.meta)}</p></div>
            <span className={`landing-preview-task__status landing-preview-task__status--${task.tone}`}>{ui(task.status)}</span>
            <strong>{ui(task.action)} <span aria-hidden="true">→</span></strong>
          </article>)}
        </div>
      </section>
      <aside className="landing-preview__pulse" aria-label={ui("home.workSummary")}>
        <header><div><small>{ui("home.workSignals")}</small><h2>{ui("dashboard.pulse")}</h2></div><span aria-hidden="true">↻</span></header>
        <div className="landing-pulse-row"><span /><div><strong>2</strong><small>{ui("dashboard.assigned")}</small></div></div>
        <div className="landing-pulse-row landing-pulse-row--warm"><span /><div><strong>1</strong><small>{ui("home.previewAwaiting")}</small></div></div>
        <div className="landing-pulse-row landing-pulse-row--clear"><span /><div><strong>0</strong><small>{ui("dashboard.overdue")}</small></div></div>
        <div className="landing-preview__workspace"><small>{ui("home.workspaceCaps")}</small><strong>{ui("home.productLaunch")}</strong><span>{ui("home.sharedSpace")}</span></div>
      </aside>
    </div>
  </div>;
}

function HomePage() {
  const ui = useUiText();
  return <main className="home-landing-page">
    <section className="landing-hero" aria-labelledby="landing-title">
      <div className="landing-hero__copy">
        <p className="landing-kicker"><span aria-hidden="true" /> {ui("home.heroLabel")}</p>
        <h1 id="landing-title">{ui("home.hero")}</h1>
        <p>{ui("home.heroIntro")}</p>
        <div className="landing-actions">
          <Link className="landing-button landing-button--primary" to="/register">{ui("auth.create")} <span aria-hidden="true">→</span></Link>
          <Link className="landing-button landing-button--secondary" to="/login">{ui("auth.signIn")}</Link>
        </div>
        <div className="landing-hero__capabilities" aria-label={ui("home.capabilities")}>
          <span>{ui("home.personal")}</span><span>{ui("home.shared")}</span><span>{ui("home.responsibility")}</span>
        </div>
      </div>
      <ProductPreview />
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
        <header><small>{ui("home.responsibilityCaps")}</small><strong>{ui("home.releaseNotes")}</strong><span>{ui("common.inProgress")}</span></header>
        <div><span className="landing-avatar" aria-hidden="true">OW</span><p><small>{ui("common.owner")}</small><strong>{ui("home.ownerDoes")}</strong></p></div>
        <div><span className="landing-avatar landing-avatar--accent" aria-hidden="true">AS</span><p><small>{ui("common.assignee")}</small><strong>{ui("home.assigneeDoes")}</strong></p></div>
        <div><span className="landing-avatar landing-avatar--soft" aria-hidden="true">CO</span><p><small>{ui("home.collaborator")}</small><strong>{ui("home.collaboratorDoes")}</strong></p></div>
        <footer><span>{ui("home.highPriority")}</span><span>{ui("home.friday")}</span><span>{ui("home.history")}</span></footer>
      </div>
    </section>

    <section className="landing-final" aria-labelledby="landing-final-title">
      <div><p className="landing-section-kicker">{ui("home.startNext")}</p><h2 id="landing-final-title">{ui("home.focusWork")}</h2></div>
      <div><p>{ui("home.signupHint")}</p>
        <Link className="landing-button landing-button--light" to="/register">{ui("auth.create")} <span aria-hidden="true">→</span></Link></div>
    </section>

    <footer className="landing-footer">
      <Link to="/" className="landing-footer__brand"><span aria-hidden="true">T</span><strong>TaskTracker</strong></Link>
      <p>{ui("home.signature")}</p>
      <nav aria-label={ui("home.footerNav")}><Link to="/">{ui("nav.home")}</Link><Link to="/login">{ui("auth.signIn")}</Link><Link to="/register">{ui("auth.create")}</Link></nav>
    </footer>
  </main>;
}

export default HomePage;
