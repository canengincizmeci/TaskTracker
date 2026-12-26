import { lazy, Suspense, useState } from "react";
import { Network } from "lucide-react";
import { useBlueprintText } from "./blueprintText";
import { type Step, readSketch } from "../features/nexus-3d/engine/blueprint";
import type { SubTask, SubTaskFields } from "../types/subTask";

const Blueprint=lazy(()=>import("./Blueprint"));

export type BlueprintProps={
  title:string; description:string; dueDate:string|null|undefined;
  items?:SubTask[]; busy:boolean; active?:boolean;
  onApply?:(description:string)=>void;
  onPrepare?:(fields:SubTaskFields)=>void; onOpen?:(id:number)=>void;
};

export default function BlueprintButton(props:BlueprintProps){
  const t=useBlueprintText();
  const [open,show]=useState(false);
  const [memory,keep]=useState<{description:string;steps:Step[]}>();
  const draft=props.description===memory?.description?memory.steps:undefined;
  const count=draft?.length??readSketch(props.description).steps.length;
  return <>
    <button type="button" className={props.items?"tw-control bp-open":"bp-open bp-compose"}
      disabled={props.busy} aria-haspopup="dialog" onClick={()=>show(true)} title={t.hint}>
      <Network size={16}/>{t.title}{count>0?<b>{count}</b>:!props.items&&<span>{t.tagline}</span>}
    </button>
    {open && props.active!==false && <Suspense fallback={null}>
      <Blueprint {...props} initial={draft} close={steps=>{
        if(steps)keep({description:props.description,steps});
        else keep(undefined);
        show(false);
      }}/>
    </Suspense>}
  </>;
}
