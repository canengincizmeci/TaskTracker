import { useTranslation } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import { validationContract } from "../validation/contract.generated";
import { useId, useRef, useState, type KeyboardEvent } from "react";

export type AssigneeCandidate = { userId: number; userName: string };

export default function SubTaskAssigneePicker({ candidates, selected, onChange, ownerId, workspace, retry, limit = validationContract.assignmentLimit }: {
  candidates?: AssigneeCandidate[] | null;
  selected: AssigneeCandidate[];
  onChange: (people: AssigneeCandidate[]) => void;
  ownerId: number;
  workspace: boolean;
  retry: () => void;
  limit?: number;
}) {
  const ui = useUiText();
  const t = useTranslation("subtasks");
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState<number>();
  const ownerSelected = selected.some(person => person.userId === ownerId);
  const matches = candidates?.filter(person => !selected.some(choice => choice.userId === person.userId) &&
    person.userName.toLocaleLowerCase().includes(query.trim().toLocaleLowerCase())) ?? [];
  const visible = matches.slice(0, 6);
  const canAdd = (person: AssigneeCandidate) => selected.length < limit &&
    (selected.length === 0 || (!ownerSelected && person.userId !== ownerId));
  const highlighted = visible.find(person => person.userId === active && canAdd(person));
  const expanded = open && Boolean(candidates);

  function add(person: AssigneeCandidate) {
    if (!canAdd(person) || selected.some(choice => choice.userId === person.userId)) return;
    onChange([...selected, person]);
    setQuery("");
    setActive(undefined);
    setOpen(false);
  }

  function keyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === "Escape" && expanded) {
      event.preventDefault();
      event.stopPropagation();
      setOpen(false);
      return;
    }
    if (event.key === "Enter" && expanded && !event.nativeEvent.isComposing) {
      event.preventDefault();
      if (highlighted) add(highlighted);
      return;
    }
    if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
    event.preventDefault();
    setOpen(true);
    const choices = visible.filter(canAdd);
    if (!choices.length) return;
    const direction = event.key === "ArrowDown" ? 1 : -1;
    const index = expanded ? choices.findIndex(person => person.userId === highlighted?.userId) : -1;
    const next = index < 0 ? (direction === 1 ? 0 : choices.length - 1) : (index + direction + choices.length) % choices.length;
    setActive(choices[next].userId);
  }

  return <div className="st-assignee-picker" onBlur={event => {
    if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false);
  }}>
    <div className="st-assignee-heading">
      <label htmlFor={id}>{ui("subtasks.assignees")}</label>
      <span role="status" aria-atomic="true">{t("selected", { count: selected.length })}</span>
    </div>
    {selected.length > 0 && <ul className="st-assignee-chips" aria-label={ui("subtasks.selectedAssignees")}>
      {selected.map(person => <li key={person.userId} className="st-assignee-chip">
        <span title={person.userName}>{person.userName}</span>
        <button type="button" className="tw-control" aria-label={t("remove", { name: person.userName })}
          onClick={() => {
            input.current?.focus();
            setOpen(false);
            onChange(selected.filter(choice => choice.userId !== person.userId));
          }}><span aria-hidden="true">×</span></button>
      </li>)}
    </ul>}
    <input ref={input} id={id} type="search" role="combobox" autoComplete="off" value={query}
      placeholder={ui("subtasks.search")} aria-expanded={expanded} aria-autocomplete="list"
      aria-controls={expanded ? id + "-options" : undefined}
      aria-activedescendant={expanded && highlighted ? id + "-" + highlighted.userId : undefined}
      aria-describedby={id + "-help"} disabled={!candidates}
      onFocus={() => setOpen(true)} onClick={() => setOpen(true)} onKeyDown={keyDown}
      onChange={event => { setQuery(event.target.value); setOpen(true); setActive(undefined); }} />
    {expanded && <div className="st-assignee-results">
      <ul id={id + "-options"} role="listbox" aria-label={ui("subtasks.eligible")}>
        {visible.map(person => <li key={person.userId} id={id + "-" + person.userId} role="option"
          aria-selected={false} aria-disabled={!canAdd(person)}
          className={highlighted === person ? "st-assignee-highlight" : undefined}
          onMouseDown={event => event.preventDefault()} onClick={() => add(person)}>{person.userName}</li>)}
      </ul>
      {!visible.length && <p role="status">{query.trim() ? ui("subtasks.noneFound") : ui("subtasks.noOthers")}</p>}
      {matches.length > visible.length && <p role="status">{ui("subtasks.refine")}</p>}
    </div>}
    <p id={id + "-help"} className="st-muted">
      {workspace ? ui("subtasks.workspaceRule") :
        ui("subtasks.taskRule")}
      {limit > 1 && " " + ui("subtasks.ownerOnly")}
      {selected.length >= limit && (" " + ui(limit === 1 ? "subtasks.removeBeforeAdd" : "subtasks.selectionLimit"))}
    </p>
    {candidates === undefined && <p role="status" className="st-muted">{ui("subtasks.loadingPeople")}</p>}
    {candidates === null && <p role="alert" className="st-muted">{ui("subtasks.loadPeopleError")}{" "}
      <button type="button" className="tw-inline-action" onClick={retry}>{ui("common.retry")}</button></p>}
  </div>;
}

