import { useRef, useState } from "react";
import { Link } from "react-router-dom";
import {
  ArrowLeft, ArrowRight, ChevronRight, CircleCheck, CircleDashed, CircleGauge,
  GitFork, Layers, Pause, Play, RotateCcw, UsersRound,
} from "lucide-react";
import { useUiText } from "../i18n/uiText";
import { useLocale } from "../i18n/localeContext";
import BrandMark from "../components/BrandMark";
import NexusLandingHero3D, { type SampleTrack } from "../features/nexus-3d/NexusLandingHero3D";

const copy = {
  en: {
    title: "Your work", accent: "in orbit.",
    intro: "Plan tasks, track subtasks, and move projects from kickoff to approval in one shared workspace.",
    start: "Get started", demo: "Try the demo", preview: "Interactive demo", reset: "Restart demo",
    pause: "Pause animation", resume: "Resume animation",
    asAssignee: "You’re the assignee. Finish the subtasks and submit your work for review.",
    asOwner: "You’re the owner. Review the finished work and approve it when it’s ready.",
    done: "The owner approved this task. Select another task to keep exploring.",
    tasks: [
      { title: "Project brief", steps: ["Define the audience", "Set milestones", "Confirm scope"] },
      { title: "Design prototype", steps: ["Map user flows", "Build screens", "Connect interactions"] },
      { title: "Launch copy", steps: ["Write the headlines", "Draft the announcement", "Check the links"] },
    ],
    features: [
      ["Task planning", "Set priorities and due dates. See what needs attention first."],
      ["Connected subtasks", "Break work into steps and track progress on each one."],
      ["Team collaboration", "Assign tasks, share files, and review work together."],
    ],
  },
  tr: {
    title: "İşleriniz", accent: "yörüngede.",
    intro: "Görevleri planlayın, alt görevleri takip edin ve projeleri başlangıçtan onaya kadar ortak bir çalışma alanında yönetin.",
    start: "Hemen başla", demo: "Demoyu dene", preview: "Etkileşimli demo", reset: "Demoyu yeniden başlat",
    pause: "Animasyonu duraklat", resume: "Animasyonu sürdür",
    asAssignee: "Görev size atandı. Alt görevleri tamamlayıp çalışmanızı incelemeye gönderin.",
    asOwner: "Görev sahibi sizsiniz. Tamamlanan işi inceleyip hazır olduğunda onaylayın.",
    done: "Görev sahibi bu görevi onayladı. Keşfetmeye devam etmek için başka bir görev seçin.",
    tasks: [
      { title: "Proje özeti", steps: ["Hedef kitleyi belirle", "Aşamaları planla", "Kapsamı onayla"] },
      { title: "Prototip tasarımı", steps: ["Kullanıcı akışını çiz", "Ekranları tasarla", "Etkileşimleri bağla"] },
      { title: "Lansman metni", steps: ["Başlıkları yaz", "Duyuruyu hazırla", "Bağlantıları kontrol et"] },
    ],
    features: [
      ["Görev planlama", "Öncelikleri ve son tarihleri belirleyin. Hangi işin daha acil olduğunu görün."],
      ["Bağlı alt görevler", "İşleri adımlara ayırıp her adımın ilerlemesini takip edin."],
      ["Ekip çalışması", "Görev atayın, dosya paylaşın ve çalışmaları birlikte inceleyin."],
    ],
  },
};

const featureIcons = [Layers, GitFork, UsersRound];
const statuses = {
  complete: { icon: CircleCheck, label: "common.completed" },
  active: { icon: CircleDashed, label: "common.inProgress" },
  review: { icon: CircleGauge, label: "home.previewInReview" },
} as const;

// A guest can play both roles using a self-contained example. No requests,
// storage, or application task records are involved in the preview.
const samples: SampleTrack[] = [
  { state: "complete", checks: [true, true, true] },
  { state: "active", checks: [true, true, false] },
  { state: "review", checks: [true, true, true] },
];

function HomePage() {
  const ui = useUiText();
  const { language } = useLocale();
  const text = copy[language];
  const [items, setItems] = useState(samples);
  const [selected, select] = useState<number | null>(null);
  const [hovered, hover] = useState<number | null>(null);
  const [paused, pause] = useState(false);
  const hero = useRef<HTMLElement>(null);
  const demo = useRef<HTMLDivElement>(null);
  const original = useRef<HTMLButtonElement | null>(null);
  const item = items[selected ?? 1];
  const ready = item.checks.every(Boolean);
  const update = (next: SampleTrack) => {
    setItems(items.map((current, index) => index === selected ? next : current));
    if (next.state === "complete") demo.current?.focus({ preventScroll: true });
  };

  function openDemo(index: number, opener?: HTMLButtonElement) {
    if (selected === null) original.current = opener ?? null;
    select(index);
    requestAnimationFrame(() => {
      demo.current?.focus({ preventScroll: true });
      hero.current?.scrollIntoView({ block: "start" });
    });
  }

  function closeDemo() {
    select(null);
    requestAnimationFrame(() => {
      const button = original.current;
      (button?.isConnected ? button : document.getElementById("open-preview"))?.focus();
    });
  }

  return (
    <main className="home-landing-page">
      <section
        className="launch-hero"
        ref={hero}
        aria-labelledby="landing-title"
        onKeyDown={(event) => { if (event.key === "Escape" && selected !== null) closeDemo(); }}
      >
        {selected === null ? (
          <div className="launch-copy">
            <p className="launch-kicker">{ui("home.heroLabel")}</p>
            <h1 id="landing-title">{text.title}<br/><em>{text.accent}</em></h1>
            <p className="launch-intro">{text.intro}</p>
            <div className="launch-actions">
              <Link className="launch-button" to="/register">
                {text.start}<ArrowRight aria-hidden="true" size={19}/>
              </Link>
              <button id="open-preview" onClick={() => openDemo(1)} type="button" className="launch-button launch-play">
                <Play aria-hidden="true" size={15} fill="currentColor"/>{text.demo}
              </button>
            </div>
          </div>
        ) : (
          <div className="launch-copy launch-demo" ref={demo} role="group" aria-label={text.preview} tabIndex={-1}>
            <header>
              <button type="button" onClick={closeDemo}><ArrowLeft aria-hidden="true" size={16}/>{ui("common.back")}</button>
              <button type="button" onClick={() => { setItems(samples); select(1); }}>
                <RotateCcw aria-hidden="true" size={14}/>{text.reset}
              </button>
            </header>
            <p className="launch-kicker">{text.preview} · {ui("home.productLaunch")}</p>
            <h1 id="landing-title">{text.tasks[selected].title}</h1>
            <p aria-live="polite" className="launch-intro">
              {item.state === "complete" ? text.done : item.state === "review" ? text.asOwner : text.asAssignee}
            </p>
            <div className="launch-progress" aria-hidden="true">
              {item.checks.map((checked, i) => <span key={i} data-checked={checked} />)}
            </div>
            <ul>
              {text.tasks[selected].steps.map((title, index) => (
                <li key={title}>
                  <label>
                    <input type="checkbox" checked={item.checks[index]} disabled={item.state !== "active"}
                      onChange={() => update({ ...item, checks: item.checks.map((checked, i) => index === i ? !checked : checked) })} />
                    {title}
                  </label>
                </li>
              ))}
            </ul>
            <div className="launch-actions">
              {item.state === "complete" ?
                <Link className="launch-button" to="/register">{text.start}<ArrowRight aria-hidden="true" size={17}/></Link>
                : <button type="button" className="launch-button" disabled={!ready}
                    onClick={() => update({ ...item, state: item.state === "review" ? "complete" : "review" })}>
                    {item.state === "review" ? ui("deliveryFeedback.approveComplete") : ui("deliveryFeedback.submit")}
                    <ArrowRight aria-hidden="true" size={17}/>
                  </button>}
              <button type="button" className="launch-button launch-play" onClick={() => openDemo((selected + 1) % items.length)}>
                {ui("dashboard.next")}<ChevronRight aria-hidden="true" size={16}/>
              </button>
            </div>
          </div>
        )}

        <div className="launch-scene" role="group" aria-label={ui("home.productPreview")}>
          <NexusLandingHero3D active={hovered ?? selected ?? -1} paused={paused} tracks={items}>
            {text.tasks.map((task, index) => {
              const { state } = items[index];
              const { icon: Icon, label } = statuses[state];
              return (
                <button
                  type="button"
                  key={task.title}
                  className={`orbit-card orbit-card--${index} orbit-card--${state}`}
                  onClick={(event) => openDemo(index, event.currentTarget)}
                  onMouseEnter={() => hover(index)} onMouseLeave={() => hover(null)}
                  onFocus={() => hover(index)} onBlur={() => hover(null)}
                  aria-pressed={selected === index}
                >
                  <Icon aria-hidden="true" size={19}/>
                  <strong>{task.title}</strong><span>{ui(label)}</span>
                </button>
              );
            })}
          </NexusLandingHero3D>
          <button type="button" className="launch-pause" onClick={() => pause(!paused)}
            title={paused ? text.resume : text.pause} aria-label={paused ? text.resume : text.pause}>
            {paused ? <Play aria-hidden="true" size={14}/> : <Pause aria-hidden="true" size={14}/>}
          </button>
        </div>
      </section>
      <section className="launch-features" id="features" aria-label={ui("home.capabilities")}>
        {text.features.map(([title, caption], index) => {
          const Icon = featureIcons[index];
          return (
            <article key={title}>
              <Icon aria-hidden="true" size={25} strokeWidth={1.6}/>
              <div><h2>{title}</h2><p>{caption}</p></div>
            </article>
          );
        })}
      </section>
      <footer className="launch-footer">
        <Link to="/" className="launch-footer-brand"><BrandMark/>TaskTracker</Link>
        <nav aria-label={ui("home.footerNav")}>
          <Link to="/login">{ui("auth.signIn")}</Link>
          <Link to="/register">{ui("auth.create")}</Link>
        </nav>
      </footer>
    </main>
  );
}

export default HomePage;
