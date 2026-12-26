import { Suspense, lazy, useMemo, type ReactNode, type RefObject } from "react";
import { useUiText } from "../../i18n/uiText";
import type { SubTask } from "../../types/subTask";
import type { SubTaskTransitionEvent } from "./SubTaskConstellationCanvas";
import type { AssignmentFocus } from "./engine/AssignmentStar";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";

const LazySubTaskConstellation = lazy(() => import("./SubTaskConstellationCanvas"));

export default function SubTaskConstellation({
  items,
  person,
  clearPerson,
  selectedId,
  panelId,
  materializedId,
  transitionEvent,
  onSelect,
  listRef,
  busy,
  fallback,
}: {
  items: SubTask[];
  person?: AssignmentFocus;
  clearPerson: () => void;
  selectedId: number | null;
  panelId: string;
  materializedId: number | null;
  transitionEvent: SubTaskTransitionEvent | null;
  onSelect: (id: number | null) => void;
  listRef: RefObject<HTMLUListElement | null>;
  busy: boolean;
  fallback: ReactNode;
}) {
  const ui = useUiText();
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);

  if (!canWebGL || items.length === 0) {
    return <>{fallback}</>;
  }

  return (
    <NexusErrorBoundary fallback={fallback}>
      <Suspense fallback={<p className="st-muted" role="status">{ui("subtasks.loading")}</p>}>
        <LazySubTaskConstellation
          items={items}
          person={person}
          clearPerson={clearPerson}
          selectedId={selectedId}
          panelId={panelId}
          materializedId={materializedId}
          transitionEvent={transitionEvent}
          onSelect={onSelect}
          listRef={listRef}
          busy={busy}
          reduced={reduced}
        />
      </Suspense>
    </NexusErrorBoundary>
  );
}
