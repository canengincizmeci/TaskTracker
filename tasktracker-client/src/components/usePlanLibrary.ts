import { useEffect, useRef, useState } from "react";
import { useLocale } from "../i18n/localeContext";
import type { FocusPlan } from "./focusPlan";
import { pausedBlocks, planId, planKey, readPlans, samePlan, writePlan, type SavedPlan } from "./planLibraryStore";

type State = {
  key?:string;
  session:FocusPlan["dispatch"];
  entries:SavedPlan[];
  trackingId?:string;
  issue?:"storage"|"conflict";
};

function load(key: string|undefined, session:State["session"]):State {
  if(key) {
    try {return {key,session,entries:readPlans(key)};}
    catch {return {key,session,entries:[],issue:"storage"};}
  }
  return {session,entries:[]};
}

const errors={
  en:{
    storage:"Couldn’t access saved plans on this device. Check browser storage.",
    conflict:"Saved plans changed in another tab. Automatic saving has stopped. Check your copy before continuing.",
  },
  tr:{
    storage:"Bu cihazdaki planlara erişilemedi. Tarayıcı depolama ayarlarını kontrol edin.",
    conflict:"Kayıtlı planlar başka bir sekmede değişti. Otomatik kayıt durdu. Devam etmeden önce kopyanızı kontrol edin.",
  },
};

export type PlanLibraryController=ReturnType<typeof usePlanLibrary>;

// Called once in the signed-in shell. The opt-in to update one entry is
// intentionally scoped to this session and never loaded from persisted data.
export function usePlanLibrary(userId:number|undefined,{blocks,dispatch}:FocusPlan) {
  const {language}=useLocale();
  const key=planKey(userId);
  const [state,setState]=useState(()=>load(key,dispatch));
  const active=useRef<SavedPlan | undefined>(undefined);
  const current=state.key===key && state.session===dispatch;
  if(!current)setState(load(key,dispatch));
  const entries=current ? state.entries : [];
  const tracking=entries.find(p=>p.id===state.trackingId);
  const trackingId=tracking?.id;
  const issue=current?state.issue:undefined;

  useEffect(()=>{
    if(!key)return;
    const refresh=(e:StorageEvent)=>{
      if(e.key && e.key!==key)return;
      const latest=load(key,dispatch);
      if(active.current) {
        const copy=latest.entries.find(p=>p.id===active.current?.id);
        if(samePlan(active.current,copy))latest.trackingId=active.current.id;
        else {active.current=undefined;latest.issue??="conflict";}
      }
      setState(latest);
    };
    window.addEventListener("storage",refresh);
    return ()=>{
      active.current=undefined;
      window.removeEventListener("storage",refresh);
    };
  },[key,dispatch]);

  useEffect(()=>{
    if(!key || !trackingId)return;
    const checkpoint=()=>{
      // Event handlers detach the old target synchronously before swapping plans.
      const old=active.current;
      if(!old || old.id!==trackingId)return;
      if(!blocks.length) {
        active.current=undefined;
        setState(s=>({...s,trackingId:undefined}));
        return;
      }
      const savedAt=Date.now();
      const clocks=pausedBlocks(blocks,savedAt);
      if(JSON.stringify(old.blocks)===JSON.stringify(clocks))return;
      const next={...old,savedAt,blocks:clocks};
      const result=writePlan(key,old,next);
      active.current=result.error ? undefined : next;
      setState(s=>({...s,entries:"entries" in result?result.entries:s.entries,
        trackingId:result.error?undefined:old.id,issue:result.error}));
    };
    const timer=window.setTimeout(checkpoint,0);
    const pulse=blocks[0]?.deadline ? window.setInterval(checkpoint,5000) : undefined;
    window.addEventListener("pagehide",checkpoint);
    document.addEventListener("visibilitychange",checkpoint);
    return ()=>{
      window.removeEventListener("pagehide",checkpoint);
      document.removeEventListener("visibilitychange",checkpoint);
      window.clearTimeout(timer);
      window.clearInterval(pulse);
    };
  },[key,trackingId,blocks]);

  function follow(entry?:SavedPlan) {
    active.current=entry;
    setState(s=>({...s,trackingId:entry?.id}));
  }

  function commit(previous?:SavedPlan, replacement?:SavedPlan, track=false) {
    if(!key || !current)return false;
    const result=writePlan(key,previous,replacement);
    if(result.error || active.current?.id===previous?.id)active.current=undefined;
    if(!result.error && track)active.current=replacement;
    setState({...state,entries:"entries" in result?result.entries:entries,
      trackingId:active.current?.id,issue:result.error});
    return !result.error;
  }

  function save(name:string,track:boolean,previous?:SavedPlan) {
    if(!blocks.length)return false;
    const savedAt=Date.now();
    const copy={name:name.trim(),savedAt,id:previous?.id ?? planId(),blocks:pausedBlocks(blocks,savedAt)};
    return commit(previous,copy,track);
  }

  return {
    entries,count:entries.length,enabled:!!key,tracking:tracking?.name,trackingId:tracking?.id,
    error:issue?errors[language][issue]:undefined,
    save,follow,remove:(entry:SavedPlan)=>commit(entry),
    retry:()=>{active.current=undefined;setState(load(key,dispatch));},
  };
}
