import { useState, type CSSProperties } from "react";
import { ArrowUpRight, ChevronLeft, ChevronRight, LayoutGrid, List, Search } from "lucide-react";
import { Link } from "react-router-dom";
import { formatDate } from "../i18n/format";
import { useLocale } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import type { WorkspaceListItem, WorkspaceRole } from "../types/workspace";
import OrbitAtlas from "../features/nexus-3d/OrbitAtlas";

// Keep each planet aligned with the corresponding orb in the app rail.
const colors = ["#a58dff", "#5dccec", "#fea66c", "#94dd8c"];
const pageSize = 6;
const roles: WorkspaceRole[] = ["Owner", "Admin", "Member"];

export default function WorkspaceAtlas({ workspaces }: { workspaces: WorkspaceListItem[] }) {
  const { language } = useLocale();
  const ui = useUiText();
  const [active, setActive] = useState<number>();
  const [compact, setCompact] = useState(false);
  const [search, setSearch] = useState("");
  const [filter, setFilter] = useState<WorkspaceRole>();
  const [page, setPage] = useState(0);
  const query = search.trim().toLocaleLowerCase(language);
  const filtered = workspaces.filter(workspace => (!filter || workspace.role === filter) &&
    workspace.name.toLocaleLowerCase(language).includes(query));
  const lastPage = Math.max(0, Math.ceil(filtered.length / pageSize) - 1);
  const current = Math.min(page, lastPage);
  const visible = filtered.slice(current * pageSize, (current + 1) * pageSize);
  const bodies = visible.map(item => ({
    id: item.id,
    color: colors[workspaces.indexOf(item) % colors.length],
    active: item.id === active,
  }));

  return (
    <>
      <div className="workspace-atlas-tools">
        <div className="ws-segment">
          <button type="button" aria-pressed={!filter} onClick={() => { setFilter(undefined); setPage(0); }}>
            {ui("work.scopeAll")}<b>{workspaces.length}</b>
          </button>
          {roles.filter(role => workspaces.some(item => item.role === role)).map(role => (
            <button key={role} type="button" aria-pressed={filter === role} onClick={() => {
              setFilter(filter === role ? undefined : role);
              setPage(0);
            }}>{ui(`workspaceFeedback.role${role}`)}</button>
          ))}
        </div>
        <label className="ws-search">
          <Search size={16} />
          <input type="search" aria-label={ui("common.search")} placeholder={ui("common.search")} value={search}
            onChange={event => { setSearch(event.target.value); setPage(0); }} />
        </label>
        <div className="ws-segment">
          <button type="button" aria-pressed={!compact} aria-label={ui("workspaces.overview")}
            onClick={() => setCompact(false)}><LayoutGrid size={16} /></button>
          <button type="button" aria-pressed={compact} aria-label={ui("subtasks.viewList")}
            onClick={() => setCompact(true)}><List size={16} /></button>
        </div>
      </div>

      {visible.length === 0 ? (
        <div className="workspace-empty-row">
          <strong>{ui("dashboard.noViewMatch")}</strong>
          <button type="button" className="secondary-button" onClick={() => {
            setFilter(undefined);
            setSearch("");
          }}>{ui("dashboard.clearFilters")}</button>
        </div>
      ) : (
        <div className={compact ? "workspace-grid workspace-grid--compact" : "workspace-grid"}>
          {visible.map((workspace, i) => (
            <Link className="workspace-card" key={workspace.id} to={`/workspaces/${workspace.id}`}
              style={{ "--planet": bodies[i].color } as CSSProperties}
              onPointerEnter={() => setActive(workspace.id)} onPointerLeave={() => setActive(undefined)}
              onFocus={() => setActive(workspace.id)} onBlur={() => setActive(undefined)}>
              {!compact && <div className="workspace-card__sky" aria-hidden="true">
                <div className="orbit-body" data-orbit={workspace.id} />
              </div>}
              <div className="workspace-card__top">
                <span className="workspace-role">{ui(`workspaceFeedback.role${workspace.role}`)}</span>
                <ArrowUpRight size={19} />
              </div>
              <h3>{workspace.name}</h3>
              <p>{ui("common.created")} {formatDate(workspace.createdAt, { dateStyle: "medium" }, language)}</p>
            </Link>
          ))}
          {!compact && <OrbitAtlas bodies={bodies} />}
        </div>
      )}

      {lastPage > 0 && (
        <nav className="workspace-paging" aria-label={ui("nav.workspaces")}>
          <button type="button" className="secondary-button" disabled={!current}
            onClick={() => setPage(current - 1)}><ChevronLeft size={16} />{ui("dashboard.previous")}</button>
          <span>{current + 1} / {lastPage + 1}</span>
          <button type="button" className="secondary-button" disabled={current >= lastPage}
            onClick={() => setPage(current + 1)}>{ui("dashboard.next")}<ChevronRight size={16} /></button>
        </nav>
      )}
    </>
  );
}
