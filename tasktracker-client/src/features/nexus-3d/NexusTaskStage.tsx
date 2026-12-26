import { lazy, Suspense, useMemo, useRef, useState, type KeyboardEvent } from "react";
import { Activity, Folder, ListChecks, MessagesSquare } from "lucide-react";
import { useUiText } from "../../i18n/uiText";
import { tabs, type View } from "../../utils/taskWorkspaceViews";
import { useTaskAttachments } from "../../hooks/useTaskAttachments";
import { useTaskConversation } from "../../hooks/useTaskConversation";
import { NexusErrorBoundary, detectWebGLSupport } from "./webglSupport";

const LazyTaskStage = lazy(() => import("./NexusTaskStageCanvas"));
const icons = { work: ListChecks, discussion: MessagesSquare, files: Folder, activity: Activity };

export default function NexusTaskStage({ view, collaborative, workCount, onSelect }: {
  view: View;
  collaborative: boolean;
  workCount: number;
  onSelect: (tab: View) => void;
}) {
  const ui = useUiText();
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const [hovered, setHovered] = useState<View | null>(null);
  const tabList = useRef<HTMLDivElement>(null);
  const { files } = useTaskAttachments();
  const { messages, activities } = useTaskConversation();
  const availableTabs: readonly View[] = collaborative ? tabs : ["work"];
  const totals = { work: workCount, discussion: messages.length, files: files.length, activity: activities.length };
  const counts = availableTabs.map(tab => totals[tab]);

  function tabKey(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    const count = availableTabs.length;
    const target = event.key === "ArrowRight" ? (index + 1) % count : event.key === "ArrowLeft" ?
      (index - 1 + count) % count : event.key === "Home" ? 0 : event.key === "End" ? count - 1 : -1;
    if (target < 0) return;
    event.preventDefault();
    onSelect(availableTabs[target]);
    tabList.current?.querySelectorAll<HTMLButtonElement>('[role="tab"]')[target]?.focus();
  }

  return (
    <div className="tw-route" data-single={!collaborative}>
      <div className="tw-route__art" aria-hidden="true">
        {canWebGL && (
          <NexusErrorBoundary fallback={null}>
            <Suspense fallback={null}>
              <LazyTaskStage
                active={availableTabs.indexOf(view)}
                highlighted={hovered == null ? -1 : availableTabs.indexOf(hovered)}
                counts={counts}
              />
            </Suspense>
          </NexusErrorBoundary>
        )}
      </div>
      <div className="tw-tabbar" role="tablist" aria-label={ui("tasks.views")} ref={tabList}>
        {availableTabs.map((tab, index) => {
          const Icon = icons[tab];
          const count = counts[index];
          const amount = count === 100 && (tab === "discussion" || tab === "activity") ? "100+" : count;
          return (
            <button key={tab} type="button" role="tab" id={`tab-${tab}`}
              aria-controls={`view-${tab}`} aria-selected={tab === view} tabIndex={tab === view ? 0 : -1}
              onKeyDown={event => tabKey(event, index)} onClick={() => onSelect(tab)}
              onPointerEnter={() => setHovered(tab)} onPointerLeave={() => setHovered(null)}
              onFocus={() => setHovered(tab)} onBlur={() => setHovered(null)}>
              <span className="tw-route__label">
                <Icon size={15} aria-hidden="true" />
                {ui(`workspaceTab.${tab}`)}
                {count > 0 && <span className="tw-route__count">
                  {tab === "work" && <span className="tw-route__sr">{ui("subtasks.items")}</span>}
                  {amount}
                </span>}
              </span>
            </button>
          );
        })}
      </div>
    </div>
  );
}
