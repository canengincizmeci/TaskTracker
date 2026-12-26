import { useState, type CSSProperties } from "react";
import { CalendarDays, CheckCircle2, ChevronLeft, ChevronRight, Circle, X } from "lucide-react";
import { formatDate } from "../../i18n/format";
import { useLocale } from "../../i18n/localeContext";
import { useUiText } from "../../i18n/uiText";
import type { TaskCreationFormValue } from "../../types/taskCreationForm";
import { localCalendarDate } from "../../utils/localCalendarDate";
import { validationContract } from "../../validation/contract.generated";
import { validText } from "../../validation/text";
import { pigments } from "./engine/workMap";
import OrbitAtlas from "./OrbitAtlas";

// Dates represent calendar days. UTC arithmetic avoids offsets on DST boundaries.
function offsetDate(start: string, days: number) {
  return new Date(Date.parse(start) + days * 86_400_000).toISOString().slice(0, 10);
}

export default function NexusTaskForge({
  draft, submitting, idPrefix, onPick,
}: {
  draft: TaskCreationFormValue;
  submitting: boolean;
  idPrefix?: string;
  onPick?: (date: string | null) => void;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const today = localCalendarDate();
  const last = validationContract.lastTaskDueDate;
  const selected = draft.dueDate?.length === 10 && draft.dueDate >= today && draft.dueDate <= last ? draft.dueDate : null;
  const weekOf = (date: string) => Math.floor((Date.parse(date) - Date.parse(today)) / 604_800_000);
  const [navigation, setNavigation] = useState({ date: selected, week: weekOf(selected ?? today) });
  const week = navigation.date === selected ? navigation.week : weekOf(selected ?? today);
  const start = offsetDate(today, week * 7);
  const days = Array.from({ length: 7 }, (_, index) => offsetDate(start, index));
  const compact = (date: string) => formatDate(date, { month: "short", day: "numeric" }, language);
  const color = pigments[draft.priority];
  const index = selected ? days.indexOf(selected) : -1;
  const fields = [
    { name: "title", label: ui("common.title"), valid: validText(draft.title, "taskTitle") },
    { name: "description", label: ui("common.description"), valid: validText(draft.description, "taskDescription") },
    { name: "category", label: ui("common.category"), valid: validText(draft.category, "taskCategory") },
  ];
  const readiness = Math.round(100 * fields.filter(field => field.valid).length / fields.length);
  const weekEnd = week >= weekOf(last) ? last : days[6];
  const range = compact(start) + " – " + compact(weekEnd);

  return (
    <aside className="orbit-planner" aria-label={ui("tasks.plan")} style={{ "--planet": color } as CSSProperties}>
      <div className="orbit-planner__sky">
        <header>
          <span><CalendarDays size={16} />{ui("common.date")}</span>
          <button type="button" onClick={() => {
            setNavigation({ date: today, week: 0 });
            onPick?.(today);
          }} disabled={submitting || !onPick}>{ui("work.dateToday")}</button>
        </header>
        <div className="orbit-planner__calendar" role="group" aria-label={range}>
          <div className="orbit-planner__track" aria-hidden="true" />
          <div className="orbit-body nx-forge-stage--fallback" data-orbit="1" aria-hidden="true" />
          <OrbitAtlas bodies={[{ id: 1, color, active: submitting || index >= 0, day: index >= 0 ? index : undefined }]} />
          {days.map((date, i) => {
            const angle = i * Math.PI * 2 / 7;
            if ((i > 0 && date < start) || date > last) return null;
            const fullDate = formatDate(date, {dateStyle: "full"}, language);
            return (
              <button key={i} type="button" className="orbit-planner__day"
                style={{ left: `${50 + Math.sin(angle) * 40}%`, top: `${50 - Math.cos(angle) * 40}%` }}
                title={fullDate} aria-label={fullDate} aria-pressed={date === selected}
                aria-current={date === today ? "date" : undefined}
                disabled={submitting || !onPick} onClick={() => {
                  const next = selected === date ? null : date;
                  setNavigation({ date: next, week });
                  onPick?.(next);
                }}>
                <span>{formatDate(date, { weekday: "short" }, language)}</span>
                <strong>{formatDate(date, { day: "numeric" }, language)}</strong>
              </button>
            );
          })}
        </div>
        <div className="orbit-planner__week">
          <button type="button" disabled={submitting || !week} aria-label={ui("dashboard.previous")}
            onClick={() => setNavigation({ date: selected, week: week - 1 })}><ChevronLeft size={18} /></button>
          <b aria-live="polite">{range}</b>
          <button type="button" disabled={submitting || week >= weekOf(last)} aria-label={ui("dashboard.next")}
            onClick={() => setNavigation({ date: selected, week: week + 1 })}><ChevronRight size={18} /></button>
        </div>
      </div>
      <div className="orbit-planner__summary">
        <div className="orbit-planner__deadline">
          <span>{selected ? formatDate(selected, { dateStyle: "long" }, language) : ui("tasks.noDeadline")}</span>
          {selected && <button type="button" disabled={submitting || !onPick} aria-label={ui("tasks.noDeadline")}
            onClick={() => onPick?.(null)}><X size={15} /></button>}
        </div>
        <div className="orbit-planner__preview">
          <strong>{draft.title.trim() || ui("common.newTask")}</strong><b>{readiness}%</b>
        </div>
        <div className="orbit-planner__checklist">
          {fields.map(({ name, label, valid }) => (
            <button type="button" key={name} disabled={submitting || !idPrefix} data-valid={valid}
              aria-label={valid ? `${label} · ${ui("common.done")}` : label}
              onClick={() => document.getElementById(`${idPrefix}-${name}`)?.focus()}>
              {valid ? <CheckCircle2 size={15} /> : <Circle size={15} />}{label}
            </button>
          ))}
        </div>
      </div>
    </aside>
  );
}
