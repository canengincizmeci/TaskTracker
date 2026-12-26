import { createContext, useContext } from "react";

export type FocusTarget = { title: string; path: string };
export const focusPlanLimit = 12;
export const FocusContext = createContext<{
  target?: FocusTarget;
  covered: boolean;
  choose: (target: FocusTarget) => void;
  plan: readonly FocusTarget[];
  togglePlan: (target: FocusTarget, minutes?: number) => void;
  addToPlan: (targets: readonly FocusTarget[], minutes?: number) => void;
  openPlan: () => void;
  // Omitting the list means the parent itself is no longer accessible.
  clearUnavailable: (taskId: number, visibleChildren?: readonly { id: number }[]) => void;
} | null>(null);

export function useTaskFocus() {
  return useContext(FocusContext);
}
