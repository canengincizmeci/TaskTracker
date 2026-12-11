import { Component, Suspense, lazy, useMemo, useState, type ReactNode } from "react";
import { useUiText } from "../../i18n/uiText";
import type { WorkTaskListItem } from "../../types/workDashboard";
import TaskUniverseFallback from "./TaskUniverseFallback";
import { toUniverseNodes } from "./types";
import "../../styles/task-universe.css";

const LazyTaskUniverseCanvas = lazy(() => import("./TaskUniverseCanvas"));

function detectWebGLSupport(): boolean {
  if (typeof window === "undefined" || typeof document === "undefined") return false;
  try {
    const canvas = document.createElement("canvas");
    return Boolean(canvas.getContext("webgl2") || canvas.getContext("webgl"));
  } catch {
    return false;
  }
}

function prefersReducedMotion(): boolean {
  if (typeof window === "undefined" || typeof window.matchMedia !== "function") return false;
  try {
    return window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  } catch {
    return false;
  }
}

class UniverseErrorBoundary extends Component<
  { fallback: ReactNode; children: ReactNode },
  { hasError: boolean }
> {
  state = { hasError: false };

  static getDerivedStateFromError() {
    return { hasError: true };
  }

  render() {
    if (this.state.hasError) return this.props.fallback;
    return this.props.children;
  }
}

export default function TaskUniverseBoundary({ tasks }: { tasks: WorkTaskListItem[] }) {
  const ui = useUiText();
  const nodes = useMemo(() => toUniverseNodes(tasks), [tasks]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const canUse3D = useMemo(() => detectWebGLSupport() && !prefersReducedMotion(), []);

  const fallback = (
    <TaskUniverseFallback
      nodes={nodes}
      selectedId={selectedId ?? nodes[0]?.id ?? null}
      onSelect={setSelectedId}
    />
  );

  return (
    <section className="tu-shell" aria-labelledby="task-universe-heading">
      <header className="tu-header">
        <div>
          <h2 id="task-universe-heading">{ui("universe.title")}</h2>
          <p>{ui("universe.subtitle")}</p>
        </div>
      </header>

      {canUse3D ? (
        <UniverseErrorBoundary fallback={fallback}>
          <Suspense fallback={<div className="tu-loading" role="status">{ui("universe.loading")}</div>}>
            <LazyTaskUniverseCanvas
              nodes={nodes}
              selectedId={selectedId ?? nodes[0]?.id ?? null}
              onSelect={setSelectedId}
            />
          </Suspense>
        </UniverseErrorBoundary>
      ) : (
        fallback
      )}
    </section>
  );
}
