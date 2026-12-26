import { secondsLeft, type FocusBlock } from "./focusPlan";
import { focusPlanLimit } from "./focusSession";
import { isPlanPath, type SavedBlock } from "./resolvePlan";

export type SavedPlan = { id:string; name:string; savedAt:number; blocks:SavedBlock[] };
export const maxPlanName = 48;
export const libraryLimit = 36;

export function planKey(userId: number | undefined) {
  return Number.isSafeInteger(userId) && userId! > 0 ? "tasktracker.plans.v1."+userId : undefined;
}

export function validPlanName(value: unknown): value is string {
  return typeof value === "string" && !!value.trim() && value.length<=maxPlanName
    && !/[\p{Cc}\p{Cs}\p{Zl}\p{Zp}\p{Bidi_Control}]/u.test(value);
}

function validBlock(value: unknown): value is SavedBlock {
  if (!value || typeof value !== "object") return false;
  const {path,minutes,seconds} = value as SavedBlock;
  return isPlanPath(path) && Number.isInteger(minutes) && minutes>=1 && minutes<=90
    && Number.isInteger(seconds) && seconds>=0 && seconds<=minutes*60;
}

// Save identifiers and paused clocks only. Never copy a FocusBlock wholesale:
// a title, live deadline or detail payload doesn't belong in local storage.
export function pausedBlocks(blocks: readonly FocusBlock[], now:number): SavedBlock[] {
  return blocks.map(block=>({path:block.path,minutes:block.minutes,seconds:secondsLeft(block,now)}));
}

function sanitize(value: unknown): SavedPlan | undefined {
  if (!value || typeof value !== "object") return;
  const {id,name,savedAt,blocks}=value as SavedPlan;
  if (typeof id!=="string" || !/^[0-9a-f]{32}$/.test(id) || !validPlanName(name)
    || !Number.isSafeInteger(savedAt) || savedAt<=0 || savedAt>8.64e15
    || !Array.isArray(blocks) || !blocks.length || blocks.length>focusPlanLimit
    || !blocks.every(validBlock) || new Set(blocks.map(b=>b.path)).size!==blocks.length) return;
  return {id,name:name.trim(),savedAt,blocks:blocks.map(({path,minutes,seconds})=>({path,minutes,seconds}))};
}

export function planId() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,"0")).join("");
}

export function readPlans(key: string): SavedPlan[] {
  const payload:unknown=JSON.parse(localStorage.getItem(key) ?? "[]");
  if(!Array.isArray(payload) || payload.length>libraryLimit)throw new Error("Invalid plan library");
  const entries = payload.map(sanitize).filter((p):p is SavedPlan=>!!p);
  if(new Set(entries.map(p=>p.id)).size!==entries.length)throw new Error("Duplicate plan ID");
  return entries.sort((a,b)=>b.savedAt-a.savedAt);
}

export function samePlan(a:SavedPlan|undefined,b:SavedPlan|undefined) {
  return a===b || !!a && !!b && a.id===b.id && a.name===b.name && a.savedAt===b.savedAt
    && a.blocks.length===b.blocks.length && a.blocks.every(({path,minutes,seconds},i)=>
      b.blocks[i].path===path && b.blocks[i].minutes===minutes && b.blocks[i].seconds===seconds);
}

export type PlanWrite = {entries:SavedPlan[]; error?:"conflict"} | {error:"storage"};

// Re-read on mutation so another tab's changes to other plans survive. Never
// resurrect a deleted plan or let an old tab overwrite a newer checkpoint.
export function writePlan(key:string, old:SavedPlan | undefined, replacement:SavedPlan | undefined):PlanWrite {
  try {
    const entries = readPlans(key);
    const id = old?.id ?? replacement?.id;
    if(!id || !samePlan(entries.find(p=>p.id===id),old))return {entries,error:"conflict"};
    const next = entries.filter(p=>p.id!==id);
    if(replacement) {
      const safe = sanitize(replacement);
      if(!safe || safe.id!==id || next.length>=libraryLimit || next.some(p=>p.name===safe.name))return {entries,error:"conflict"};
      next.unshift(safe);
    }
    if(!next.length)localStorage.removeItem(key);
    else localStorage.setItem(key,JSON.stringify(next));
    return {entries:next};
  } catch {
    return {error:"storage"};
  }
}
