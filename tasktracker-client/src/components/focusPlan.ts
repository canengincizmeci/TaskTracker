import { useCallback, useState } from "react";
import { focusPlanLimit, type FocusTarget } from "./focusSession";

export type Clock = { minutes: number; seconds: number; deadline?: number };
export type FocusBlock = FocusTarget & Clock;
type Plan = { blocks: FocusBlock[]; solo: Clock; open: boolean; full: boolean; library?: boolean };
type Action =
  | { type: "open" | "library" | "close" | "toggle" | "reset" | "extend" }
  | { type: "length"; index: number; minutes: number }
  | { type: "remove"; index: number }
  | { type: "move"; from: number; to: number }
  | { type: "append"; items: readonly FocusTarget[]; minutes?: number }
  | { type: "restore"; blocks: readonly FocusBlock[]; resume: boolean }
  | { type: "merge"; blocks: readonly FocusBlock[] }
  | { type: "choose" | "toggleItem"; item: FocusTarget; minutes?: number }
  | { type: "access"; taskId: number; children?: readonly {id: number}[] };

function clock(request = 25): Clock {
  const minutes = Number.isFinite(request) ? Math.max(1, Math.min(90, Math.round(request))) : 25;
  return {minutes, seconds: minutes * 60};
}

export function emptyPlan(): Plan {
  return {blocks: [], solo: clock(), open: false, full: false};
}

export function secondsLeft(block: Clock, now: number) {
  return block.deadline === undefined ? block.seconds
    : Math.min(block.seconds, Math.max(0, Math.ceil((block.deadline - now) / 1000)));
}

export function editPlan(state: Plan, action: Action, now: number): Plan {
  const {blocks, solo} = state;
  const current = blocks[0] ?? solo;
  // Changing the lead task pauses the outgoing clock at its own remaining time.
  function rearrange(next: FocusBlock[]): Plan {
    if (blocks.length && next[0]?.path !== blocks[0].path) {
      next = next.map(block => block.deadline === undefined ? block : {
        ...block, seconds: secondsLeft(block, now), deadline: undefined,
      });
    }
    return {...state, blocks: next, full: false, solo: blocks.length && !next.length ? clock(solo.minutes) : solo};
  }

  switch (action.type) {
    case "library":
    case "open": return {...state, open: true, library:action.type==="library"};
    case "close": return {...state, open: false, full: false, library:false};
    case "toggle":
    case "reset":
    case "extend":
    case "length": {
      const index = action.type === "length" ? action.index : 0;
      const block = blocks[index] ?? current;
      const seconds = secondsLeft(block, now);
      let next: Clock;
      if (action.type === "length" || action.type === "extend") {
        next = clock(action.type === "length" ? action.minutes : block.minutes+5);
        const delta = (next.minutes-block.minutes)*60;
        // Editing a time box keeps its elapsed work, including paused blocks.
        if (seconds || action.type === "extend") next.seconds = Math.max(0,seconds+delta);
        if (block.deadline && seconds && next.seconds) next.deadline = block.deadline+delta*1000;
      } else if (action.type === "reset") next = clock(block.minutes);
      else if (block.deadline && seconds) next = {minutes:block.minutes, seconds};
      else {
        const left = seconds || block.minutes*60;
        next = {minutes:block.minutes, seconds:left, deadline:now + left*1000};
      }
      if (!blocks.length) return {...state, solo:next};
      return {...state, blocks: blocks.map((block,i) => i === index
        ? {...block, ...next, deadline:next.deadline} : block)};
    }
    case "move": {
      const {from, to} = action;
      if (!blocks[from] || !blocks[to] || from === to) return state;
      const next = blocks.slice();
      next.splice(to, 0, ...next.splice(from, 1));
      return rearrange(next);
    }
    case "remove": return rearrange(blocks.filter((_, i) => i !== action.index));
    case "merge":
    case "restore": {
      // Only freshly resolved blocks enter here. A stored wall-clock deadline
      // must never consume time while a plan is on the shelf.
      const next = action.type === "merge" ? blocks.slice() : [];
      let full = false;
      for (const {path,title,minutes,seconds} of action.blocks) {
        if (next.some(block => block.path === path)) continue;
        if (next.length === focusPlanLimit) { full=true; break; }
        const duration=clock(minutes);
        next.push({path,title,minutes:duration.minutes,
          seconds:Number.isFinite(seconds) ? Math.min(duration.seconds,Math.max(0,Math.ceil(seconds))) : duration.seconds});
      }
      if (!next.length) return state;
      // Restoring supersedes any solo clock, merging retains the live lead.
      const soloClock=solo.deadline===undefined ? solo : {...solo,seconds:secondsLeft(solo,now),deadline:undefined};
      if (action.type==="restore" && action.resume && next[0].seconds) {
        next[0].deadline=now+next[0].seconds*1000;
      }
      return {...state,blocks:next,solo:soloClock,full};
    }
    case "choose":
    case "toggleItem":
    case "append": {
      const next = blocks.slice();
      const items = action.type === "append" ? action.items : [action.item];
      for (const {path, title} of items) {
        const index = next.findIndex(b => b.path === path);
        if (index >= 0) {
          if (action.type === "toggleItem") next.splice(index,1);
          else if (action.type === "choose") next.unshift({...next.splice(index,1)[0], title});
          continue;
        }
        if (next.length >= focusPlanLimit) return {...rearrange(next), full:true, open:true};
        const carry = !next.length && action.minutes === undefined && secondsLeft(solo, now) > 0;
        const block = {path, title, ...(carry ? solo : clock(action.minutes ?? solo.minutes))};
        if (action.type === "choose") next.unshift(block);
        else next.push(block);
      }
      return rearrange(next);
    }
    case "access": {
      const next = blocks.filter(block => {
        const [path, query] = block.path.split("?");
        if (path !== `/tasks/task-detail/${action.taskId}`) return true;
        if (!action.children) return false;
        const id = new URLSearchParams(query).get("subtask");
        return !id || action.children.some(child => child.id === Number(id));
      });
      return next.length === blocks.length ? state : rearrange(next);
    }
  }
}

export type FocusPlan = ReturnType<typeof useFocusPlan>;

// Live plans are session-only. Saved copies are managed by usePlanLibrary.
export function useFocusPlan(token: string | null) {
  const [session, setSession] = useState(() => ({token, value:emptyPlan()}));
  if (session.token !== token) setSession({token, value:emptyPlan()});
  const dispatch = useCallback((action: Action) => {
    const now = Date.now();
    setSession(previous => {
      if (previous.token !== token) return previous;
      const value = editPlan(previous.value, action, now);
      return value === previous.value ? previous : {token,value};
    });
  }, [token]);
  const clearUnavailable = useCallback((taskId: number, children?: readonly {id:number}[]) =>
    dispatch({type:"access", taskId, children}), [dispatch]);
  return {...session.value, dispatch, clearUnavailable};
}
