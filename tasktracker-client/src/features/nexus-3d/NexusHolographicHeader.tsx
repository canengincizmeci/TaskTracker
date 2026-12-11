import { Suspense, lazy, useMemo } from "react";
import type { Task } from "../../types/task";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import "../../styles/nexus-3d.css";

const LazyHoloHeader = lazy(() => import("./NexusHolographicHeaderCanvas"));

export default function NexusHolographicHeader({
  status,
  completedSubtasks = 0,
  totalSubtasks = 0,
}: {
  status: Task["status"];
  completedSubtasks?: number;
  totalSubtasks?: number;
}) {
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);
  const progress =
    status === "Completed"
      ? 1
      : totalSubtasks > 0
        ? Math.max(0.15, completedSubtasks / totalSubtasks)
        : status === "InReview"
          ? 0.78
          : status === "InProgress"
            ? 0.45
            : 0.2;

  const fallback = <div className="nx-holo-fallback" />;

  return (
    <div className="nx-holo-header" aria-hidden="true">
      {canWebGL ? (
        <NexusErrorBoundary fallback={fallback}>
          <Suspense fallback={fallback}>
            <LazyHoloHeader status={status} progress={progress} reduced={reduced} />
          </Suspense>
        </NexusErrorBoundary>
      ) : (
        fallback
      )}
    </div>
  );
}
