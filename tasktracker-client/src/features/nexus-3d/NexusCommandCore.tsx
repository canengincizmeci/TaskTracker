import { Suspense, lazy, useMemo, useState } from "react";
import { useUiText } from "../../i18n/uiText";
import type { WorkTaskListItem } from "../../types/workDashboard";
import TaskUniverseFallback from "../task-universe/TaskUniverseFallback";
import { toUniverseNodes } from "../task-universe/types";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import "../../styles/nexus-3d.css";

const LazyCommandCore = lazy(() => import("./NexusCommandCoreCanvas"));

export default function NexusCommandCore({ tasks }: { tasks: WorkTaskListItem[] }) {
  const ui = useUiText();
  const nodes = useMemo(() => toUniverseNodes(tasks), [tasks]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [expanded, setExpanded] = useState(false);
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);

  const fallback = (
    <TaskUniverseFallback
      nodes={nodes}
      selectedId={selectedId ?? nodes[0]?.id ?? null}
      onSelect={setSelectedId}
      showNotice={false}
    />
  );

  return (
    <section className="nx-core-shell" aria-labelledby="nexus-core-heading">
      <header className="nx-core-header">
        <div>
          <span className="nx-core-eyebrow">
            <span className="nx-core-pulse" aria-hidden="true" />
            {ui("nexus.spatialCore")}
          </span>
          <h2 id="nexus-core-heading" className="sr-only" style={{ position: "absolute", width: 1, height: 1, overflow: "hidden", clipPath: "inset(50%)" }}>
            {ui("universe.title")}
          </h2>
        </div>
        {canWebGL && (
          <button
            type="button"
            className="secondary-button"
            aria-expanded={expanded}
            onClick={() => setExpanded((prev) => !prev)}
          >
            {ui(expanded ? "nexus.compactSpace" : "nexus.expandSpace")}
          </button>
        )}
      </header>

      {canWebGL ? (
        <NexusErrorBoundary fallback={fallback}>
          <Suspense fallback={<div className="tu-loading" role="status">{ui("universe.loading")}</div>}>
            <LazyCommandCore
              nodes={nodes}
              selectedId={selectedId ?? nodes[0]?.id ?? null}
              onSelect={setSelectedId}
              expanded={expanded}
              reduced={reduced}
            />
          </Suspense>
        </NexusErrorBoundary>
      ) : (
        fallback
      )}
    </section>
  );
}
