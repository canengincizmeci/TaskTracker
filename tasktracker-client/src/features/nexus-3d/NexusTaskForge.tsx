import { Suspense, lazy, useMemo } from "react";
import { formatDate } from "../../i18n/format";
import { useLocale } from "../../i18n/localeContext";
import { useUiText } from "../../i18n/uiText";
import type { TaskCreationFormValue } from "../../types/taskCreationForm";
import { taskPriorityLabel } from "../../utils/taskDisplay";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import "../../styles/nexus-3d.css";

const LazyTaskForge = lazy(() => import("./NexusTaskForgeCanvas"));

export default function NexusTaskForge({
  draft,
  submitting,
}: {
  draft: TaskCreationFormValue;
  submitting: boolean;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);

  const hasTitle = draft.title.trim().length > 0;
  const hasDesc = draft.description.trim().length > 0;
  const hasCategory = draft.category.trim().length > 0;
  const readinessPct = Math.round(([hasTitle, hasDesc, hasCategory].filter(Boolean).length / 3) * 100);

  const fallback = (
    <div className="nx-forge-stage nx-forge-stage--fallback" aria-label={ui("nexus.forgePreview")}>
      <div className="nx-forge-readout">
        <div className="nx-forge-readout__header">
          <span className="nx-core-eyebrow">{ui("nexus.forgeBlueprint")}</span>
          <span className="nx-forge-readout__pct">{readinessPct}%</span>
        </div>
        <h2 className="nx-forge-readout__title">
          {hasTitle ? draft.title.trim() : ui("nexus.forgeUntitled")}
        </h2>
        <div className="nx-forge-readout__chips">
          <span className="nx-stage-pill nx-stage-pill--current">
            {ui("common.priority")}: {taskPriorityLabel(draft.priority, ui)}
          </span>
          <span className="nx-stage-pill">
            {ui("common.category")}: {hasCategory ? draft.category.trim() : "—"}
          </span>
          <span className="nx-stage-pill">
            {ui("common.due")}: {draft.dueDate ? formatDate(draft.dueDate, { dateStyle: "medium" }, language) : "—"}
          </span>
        </div>
      </div>
    </div>
  );

  if (!canWebGL) return fallback;

  return (
    <NexusErrorBoundary fallback={fallback}>
      <Suspense fallback={fallback}>
        <LazyTaskForge draft={draft} submitting={submitting} reduced={reduced} />
      </Suspense>
    </NexusErrorBoundary>
  );
}
