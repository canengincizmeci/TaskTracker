import { Link } from "react-router-dom";
import { useUiText } from "../../i18n/uiText";
import { useTaskStatusLabel } from "../../utils/taskDisplay";
import type { WorkTaskStatus } from "../../types/workDashboard";
import type { UniverseNode } from "./types";

const STATUS_ORDER: WorkTaskStatus[] = ["Pending", "InProgress", "InReview", "Completed", "Cancelled"];

export default function TaskUniverseFallback({
  nodes,
  selectedId,
  onSelect,
  showNotice = true,
}: {
  nodes: UniverseNode[];
  selectedId: string | null;
  onSelect: (id: string) => void;
  showNotice?: boolean;
}) {
  const ui = useUiText();
  const statusLabel = useTaskStatusLabel();

  if (nodes.length === 0) {
    return (
      <div className="tu-empty" role="status">
        <p>{ui("universe.empty")}</p>
      </div>
    );
  }

  return (
    <div className="tu-fallback" aria-label={ui("universe.title")}>
      {showNotice && (
        <p className="tu-fallback__notice" role="status">
          {ui("universe.fallbackNotice")}
        </p>
      )}
      <div className="tu-fallback__grid">
        {STATUS_ORDER.map((status) => {
          const group = nodes.filter((node) => node.status === status);
          if (group.length === 0) return null;
          return (
            <section key={status} className="tu-cluster" aria-label={statusLabel(status)}>
              <header className="tu-cluster__header">
                <span className={`tt-status tt-status--${status.toLowerCase().replace("in", "in-")}`}>
                  <span className="tt-status-dot" aria-hidden="true" />
                  {statusLabel(status)}
                </span>
                <span className="tu-cluster__count">{group.length}</span>
              </header>
              <ul className="tu-cluster__list">
                {group.map((node) => {
                  const isSelected = node.id === selectedId;
                  return (
                    <li key={node.id}>
                      <div className={`tu-node-card${isSelected ? " tu-node-card--selected" : ""}`}>
                        <button
                          type="button"
                          className="tu-node-card__select"
                          onClick={() => onSelect(node.id)}
                          aria-pressed={isSelected}
                        >
                          <span className="tu-node-card__folio">
                            #{node.taskId}{node.subTaskId != null ? `.${node.subTaskId}` : ""}
                          </span>
                          <strong>{node.title}</strong>
                          <small>
                            {node.parentTitle ? `${node.parentTitle} · ` : ""}
                            {node.assigneeName}
                          </small>
                        </button>
                        <Link className="tu-node-card__open" to={node.detailPath}>
                          {ui("universe.openTask")} →
                        </Link>
                      </div>
                    </li>
                  );
                })}
              </ul>
            </section>
          );
        })}
      </div>
    </div>
  );
}
