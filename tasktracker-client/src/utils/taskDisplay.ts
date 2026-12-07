import { useUiText, type UiKey } from "../i18n/uiText";

const statusKeys: Readonly<Partial<Record<string, UiKey>>> = {
  Pending: "work.statusPending",
  InProgress: "work.statusInProgress",
  InReview: "work.statusInReview",
  Completed: "work.statusCompleted",
  Cancelled: "work.statusCancelled",
};

export function useTaskStatusLabel() {
  const ui = useUiText();
  return (status: string) => {
    const key = Object.hasOwn(statusKeys, status) ? statusKeys[status] : undefined;
    return key ? ui(key) : status;
  };
}

export function taskPriorityLabel(priority: string, ui: (key: UiKey) => string): string {
  switch (priority) {
    case "Low":
    case "Medium":
    case "High":
    case "Critical":
      return ui(`priority.${priority}`);
    default:
      return priority;
  }
}
