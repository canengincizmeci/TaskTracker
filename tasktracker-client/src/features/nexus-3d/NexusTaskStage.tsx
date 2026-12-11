import { Suspense, lazy, useMemo } from "react";
import { useUiText } from "../../i18n/uiText";
import type { SubTask } from "../../types/subTask";
import type { Task } from "../../types/task";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import "../../styles/nexus-3d.css";

const LazyTaskStage = lazy(() => import("./NexusTaskStageCanvas"));

export default function NexusTaskStage({
  status,
  subTasks,
  participants,
  selectedSubTaskId,
  onSelectSubTask,
  onClearSubTaskFocus,
}: {
  status: Task["status"];
  subTasks: SubTask[];
  participants: Array<{ label: string }>;
  selectedSubTaskId: number | null;
  onSelectSubTask: (id: number) => void;
  onClearSubTaskFocus?: () => void;
}) {
  const ui = useUiText();
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);

  const fallback = (
    <div className="nx-task-stage nx-task-stage--fallback" aria-hidden="true">
      <span className="nx-task-stage__label">{ui("nexus.workflowHighway")}</span>
    </div>
  );

  if (!canWebGL) return null;

  return (
    <NexusErrorBoundary fallback={fallback}>
      <Suspense fallback={fallback}>
        <LazyTaskStage
          status={status}
          subTasks={subTasks}
          participants={participants}
          selectedSubTaskId={selectedSubTaskId}
          onSelectSubTask={onSelectSubTask}
          onClearSubTaskFocus={onClearSubTaskFocus}
          reduced={reduced}
        />
      </Suspense>
    </NexusErrorBoundary>
  );
}
