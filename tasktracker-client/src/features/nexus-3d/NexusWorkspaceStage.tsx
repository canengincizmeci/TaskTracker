import { Suspense, lazy, useMemo, useState } from "react";
import { useUiText } from "../../i18n/uiText";
import type { Task } from "../../types/task";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import "../../styles/nexus-3d.css";

const LazyWorkspaceStage = lazy(() => import("./NexusWorkspaceStageCanvas"));

export default function NexusWorkspaceStage({
  workspaceId,
  tasks,
  workspaceName,
  memberCount,
}: {
  workspaceId: number;
  tasks: Task[];
  workspaceName: string;
  memberCount: number;
}) {
  const ui = useUiText();
  const [selectedId, setSelectedId] = useState<number | null>(null);
  const [show3D, setShow3D] = useState(true);
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);

  if (!canWebGL || tasks.length === 0) return null;

  return (
    <section className="nx-core-shell" aria-label={ui("nexus.workspaceHub")}>
      <header className="nx-core-header">
        <span className="nx-core-eyebrow">
          <span className="nx-core-pulse" aria-hidden="true" />
          {ui("nexus.workspaceHub")} · {workspaceName} ({memberCount})
        </span>
        <button
          type="button"
          className="secondary-button"
          aria-pressed={!show3D}
          onClick={() => setShow3D((v) => !v)}
        >
          {ui(show3D ? "nexus.hide3DSpace" : "nexus.show3DSpace")}
        </button>
      </header>

      {show3D && (
        <NexusErrorBoundary fallback={null}>
          <Suspense fallback={<div className="tu-loading" role="status">{ui("universe.loading")}</div>}>
            <LazyWorkspaceStage
              workspaceId={workspaceId}
              tasks={tasks}
              memberCount={memberCount}
              selectedId={selectedId ?? tasks[0]?.id ?? null}
              onSelect={setSelectedId}
              reduced={reduced}
            />
          </Suspense>
        </NexusErrorBoundary>
      )}
    </section>
  );
}
