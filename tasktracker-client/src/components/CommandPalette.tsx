import { useEffect, useMemo, useRef, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useUiText } from "../i18n/uiText";
import type { WorkspaceListItem } from "../types/workspace";

type CommandItem = {
  id: string;
  label: string;
  group: string;
  to: string;
};

export default function CommandPalette({
  open,
  onClose,
  isUserRole,
  isAdminRole,
  workspaces,
}: {
  open: boolean;
  onClose: () => void;
  isUserRole: boolean;
  isAdminRole: boolean;
  workspaces: WorkspaceListItem[];
}) {
  const ui = useUiText();
  const navigate = useNavigate();
  const [query, setQuery] = useState("");
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (!open) return;
    if (typeof window.requestAnimationFrame === "function") {
      window.requestAnimationFrame(() => inputRef.current?.focus());
    } else {
      window.setTimeout(() => inputRef.current?.focus(), 0);
    }
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        e.preventDefault();
        onClose();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  const commands = useMemo<CommandItem[]>(() => {
    const items: CommandItem[] = [];
    if (isUserRole) {
      items.push(
        { id: "create-task", label: ui("common.createTask"), group: ui("nav.general"), to: "/tasks/create-task" },
        { id: "my-work", label: ui("nav.myWork"), group: ui("nav.general"), to: "/dashboard" },
        { id: "workspaces", label: ui("nav.workspaces"), group: ui("nav.general"), to: "/workspaces" },
      );
    }
    if (isAdminRole) {
      items.push({ id: "admin", label: ui("account.admin"), group: ui("nav.general"), to: "/admin-dashboard" });
    }
    items.push(
      { id: "inbox", label: ui("nav.inbox"), group: ui("nav.general"), to: "/notifications" },
      { id: "invitations", label: ui("inbox.invites"), group: ui("nav.inbox"), to: "/tasks/invitations" },
      { id: "profile", label: ui("account.profile"), group: ui("account.settings"), to: "/profile" },
      { id: "security", label: ui("account.security"), group: ui("account.settings"), to: "/settings/security" },
      { id: "privacy", label: ui("account.privacy"), group: ui("account.settings"), to: "/settings/privacy" },
    );
    for (const ws of workspaces) {
      items.push({
        id: `ws-${ws.id}`,
        label: ws.name,
        group: ui("nav.yourWorkspaces"),
        to: `/workspaces/${ws.id}`,
      });
    }
    return items;
  }, [isUserRole, isAdminRole, workspaces, ui]);

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return commands;
    return commands.filter(
      (item) => item.label.toLowerCase().includes(q) || item.group.toLowerCase().includes(q)
    );
  }, [commands, query]);

  if (!open) return null;

  return (
    <div
      className="nx-palette-backdrop"
      role="presentation"
      onClick={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div
        className="nx-palette"
        role="dialog"
        aria-modal="true"
        aria-label={ui("nexus.commandPalette")}
      >
        <div className="nx-palette__head">
          <input
            ref={inputRef}
            type="search"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder={ui("nexus.commandPlaceholder")}
            aria-label={ui("nexus.commandPlaceholder")}
          />
          <button type="button" className="nx-palette__esc" onClick={onClose}>
            Esc
          </button>
        </div>
        <ul className="nx-palette__list">
          {filtered.length === 0 ? (
            <li className="nx-palette__empty">{ui("nexus.commandEmpty")}</li>
          ) : (
            filtered.map((item) => (
              <li key={item.id}>
                <button
                  type="button"
                  className="nx-palette__item"
                  onClick={() => {
                    onClose();
                    setQuery("");
                    navigate(item.to);
                  }}
                >
                  <span>{item.label}</span>
                  <small>{item.group}</small>
                </button>
              </li>
            ))
          )}
        </ul>
      </div>
    </div>
  );
}
