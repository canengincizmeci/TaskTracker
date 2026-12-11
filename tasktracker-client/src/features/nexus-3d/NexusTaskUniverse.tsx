import { Suspense, lazy, useMemo, useState } from "react";
import { useUiText } from "../../i18n/uiText";
import type { WorkTaskListItem, WorkTaskStatus } from "../../types/workDashboard";
import TaskUniverseFallback from "../task-universe/TaskUniverseFallback";
import { toUniverseNodes } from "../task-universe/types";
import type { UniverseLayoutMode, UniverseQuality } from "./NexusTaskUniverseCanvas";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import "../../styles/nexus-3d.css";

const LazyTaskUniverse = lazy(() => import("./NexusTaskUniverseCanvas"));

export default function NexusTaskUniverse({
  tasks,
  materializedTitle,
  activeStatus,
  onStatusFilter,
}: {
  tasks: WorkTaskListItem[];
  materializedTitle?: string;
  activeStatus?: WorkTaskStatus | "";
  onStatusFilter?: (status: WorkTaskStatus | "") => void;
}) {
  const ui = useUiText();
  const nodes = useMemo(() => toUniverseNodes(tasks), [tasks]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [layout, setLayout] = useState<UniverseLayoutMode>("workflow");
  const [quality, setQuality] = useState<UniverseQuality>("high");
  const [resetKey, setResetKey] = useState(0);
  const [listOnly, setListOnly] = useState(false);

  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);

  const materializedNode = useMemo(() => {
    if (!materializedTitle) return null;
    const normalized = materializedTitle.trim().toLowerCase();
    return nodes.find((n) => n.subTaskId == null && n.title.trim().toLowerCase() === normalized) ?? null;
  }, [materializedTitle, nodes]);

  const effectiveSelectedId = selectedId ?? materializedNode?.id ?? nodes[0]?.id ?? null;

  const handleSelect = (id: string) => {
    setResetKey(0);
    setSelectedId(id);
  };

  const fallback = (
    <TaskUniverseFallback
      nodes={nodes}
      selectedId={effectiveSelectedId}
      onSelect={handleSelect}
      showNotice={!canWebGL}
    />
  );

  return (
    <section className="nx-core-shell nx-universe-shell" aria-labelledby="nexus-universe-heading">
      <header className="nx-core-header">
        <div>
          <span className="nx-core-eyebrow">
            <span className="nx-core-pulse" aria-hidden="true" />
            {ui("nexus.spatialCore")}
          </span>
          <h2
            id="nexus-universe-heading"
            style={{ position: "absolute", width: 1, height: 1, overflow: "hidden", clipPath: "inset(50%)" }}
          >
            {ui("universe.title")}
          </h2>
        </div>

        <div className="nx-universe-controls">
          {canWebGL && !listOnly && (
            <>
              <div className="desk-mode-switch" role="group" aria-label={ui("universe.title")}>
                {(
                  [
                    ["workflow", "nexus.layoutWorkflow"],
                    ["constellation", "nexus.layoutConstellation"],
                    ["priority", "nexus.layoutPriority"],
                  ] as const
                ).map(([mode, labelKey]) => (
                  <button
                    key={mode}
                    type="button"
                    className={`desk-mode-btn${layout === mode ? " desk-mode-btn--active" : ""}`}
                    aria-pressed={layout === mode}
                    onClick={() => {
                      setResetKey((k) => k + 1);
                      setLayout(mode);
                    }}
                  >
                    {ui(labelKey)}
                  </button>
                ))}
              </div>

              <button
                type="button"
                className="secondary-button"
                onClick={() => setResetKey((k) => k + 1)}
              >
                {ui("nexus.resetCamera")}
              </button>

              <button
                type="button"
                className="secondary-button"
                aria-pressed={quality === "lite"}
                onClick={() => setQuality((q) => (q === "high" ? "lite" : "high"))}
              >
                {ui(quality === "high" ? "nexus.qualityHigh" : "nexus.qualityLite")}
              </button>
            </>
          )}

          {canWebGL && (
            <button
              type="button"
              className="secondary-button"
              aria-pressed={listOnly}
              onClick={() => setListOnly((v) => !v)}
            >
              {ui(listOnly ? "nexus.show3DSpace" : "nexus.hide3DSpace")}
            </button>
          )}
        </div>
      </header>

      {canWebGL && !listOnly ? (
        <NexusErrorBoundary fallback={fallback}>
          <Suspense fallback={<div className="tu-loading" role="status">{ui("universe.loading")}</div>}>
            <LazyTaskUniverse
              nodes={nodes}
              layout={layout}
              selectedId={effectiveSelectedId}
              materializedId={materializedNode?.id ?? null}
              activeStatus={activeStatus}
              onStatusFilter={onStatusFilter}
              onSelect={handleSelect}
              resetKey={resetKey}
              quality={quality}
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
