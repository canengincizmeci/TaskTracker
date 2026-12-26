import {useEffect,useRef} from "react";
import * as THREE from "three";

type Options={paused:boolean;onFail:()=>void};
export interface Surface<T> {
  resize:(w:number,h:number)=>void;
  draw:(data:T,delta:number,cursor:THREE.Vector2)=>void;
  dispose:()=>void;
}

// Only the canvas holds GPU resources. Controls and state survive a failed
// shader, device loss, or an offscreen / reduced-motion render.
export function useSceneSurface<T extends Options>(options:T,build:(renderer:THREE.WebGLRenderer)=>Surface<T>){
  const ref=useRef<HTMLCanvasElement>(null);
  const live=useRef(options);
  const wake=useRef(()=>{});
  useEffect(()=>{live.current=options;wake.current();},[options]);
  useEffect(()=>{
    const el=ref.current!,parent=el.parentElement!;
    let stopped=false,visible=false,ready=false,frame=0,last=0;
    const fail=()=>{if(!stopped)live.current.onFail();};
    let renderer:THREE.WebGLRenderer|undefined,stage:Surface<T>;
    try{
      renderer=new THREE.WebGLRenderer({canvas:el,antialias:true,powerPreference:"low-power"});
      renderer.debug.onShaderError=()=>queueMicrotask(fail);
      stage=build(renderer);
    }catch{renderer?.dispose();fail();return;}
    const cursor=new THREE.Vector2(),target=new THREE.Vector2();
    const animate=(now:number)=>{
      frame=0;
      if(stopped||!visible||!ready||document.hidden)return;
      const data=live.current;
      if(!last||data.paused||now-last>=32){
        const dt=data.paused?0:Math.min((now-last)*.001,.08);
        last=now;
        cursor.lerp(target,1-Math.exp(-dt*8));
        try{stage.draw(data,dt,cursor);}catch{fail();return;}
      }
      if(!data.paused)frame=requestAnimationFrame(animate);
    };
    const refresh=()=>{if(!frame&&!stopped)frame=requestAnimationFrame(animate);};
    wake.current=refresh;
    const move=(e:PointerEvent)=>{
      if(e.pointerType!=="mouse"||live.current.paused)return;
      const r=el.getBoundingClientRect();
      if(r.width&&r.height)target.set((e.clientX-r.x)/r.width-.5,.5-(e.clientY-r.y)/r.height);
    };
    const leave=()=>target.set(0,0);
    const resize=new ResizeObserver(([entry])=>{
      const {width,height}=entry.contentRect;
      if(!width||!height||stopped)return;
      try{
        renderer.setPixelRatio(Math.min(1.6,window.devicePixelRatio||1,Math.sqrt(2600000/(width*height))));
        renderer.setSize(width,height,false);
        stage.resize(width,height);ready=true;refresh();
      }catch{fail();}
    });
    const watch=new IntersectionObserver(([entry])=>{visible=entry.isIntersecting;if(visible)refresh();});
    watch.observe(el);resize.observe(el);
    document.addEventListener("visibilitychange",refresh);
    parent.addEventListener("pointermove",move);
    parent.addEventListener("pointerleave",leave);
    el.addEventListener("webglcontextlost",fail);
    return ()=>{
      stopped=true;cancelAnimationFrame(frame);wake.current=()=>{};
      watch.disconnect();resize.disconnect();
      el.removeEventListener("webglcontextlost",fail);
      parent.removeEventListener("pointermove",move);
      parent.removeEventListener("pointerleave",leave);
      document.removeEventListener("visibilitychange",refresh);
      stage.dispose();renderer.dispose();
      // Relinquish contexts when a portal or tab unmounts. StrictMode
      // immediately reuses the same connected canvas during its test cycle.
      if(!el.isConnected && !renderer.getContext().isContextLost())renderer.forceContextLoss();
    };
  },[build]);
  return ref;
}

export function release(root:THREE.Object3D){
  const geo=new Set<THREE.BufferGeometry>(),mat=new Set<THREE.Material>();
  root.traverse(o=>{
    if(o instanceof THREE.Mesh||o instanceof THREE.Points||o instanceof THREE.Line){
      geo.add(o.geometry);
      if(Array.isArray(o.material))o.material.forEach(m=>mat.add(m));else mat.add(o.material);
      if(o instanceof THREE.InstancedMesh)o.dispose();
    }
  });
  geo.forEach(g=>g.dispose());
  mat.forEach(m=>m.dispose());
}
export const screenVertex=/*glsl*/`
varying vec2 point;
void main(){ point=uv; gl_Position=vec4(position.xy,0.,1.); }`;
export const starNoise=/*glsl*/`
float hash(vec2 k) {
  vec3 p=fract(vec3(k.xyx)*vec3(.1031,.1030,.0973));
  p+=dot(p,p.yxz+33.33);
  return fract((p.x+p.y)*p.z);
}
float noise(vec2 p){
  vec2 i=floor(p),f=fract(p);
  f=f*f*(3.-2.*f);
  return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+vec2(1)),f.x),f.y);
}
float mist(vec2 p){
  float amp=.51,v=0.;
  for(int i=0;i<5;i++){
    v+=amp*noise(p);
    p=mat2(1.65,-1.26,1.26,1.65)*p+5.5; amp*=.5;
  }
  return v;
}
float stars(vec2 p,float t){
  vec2 u=fract(p)-.5;vec2 i=floor(p);
  float seed=hash(i);
  u+=vec2(hash(i+10.),hash(i-11.))*.68-.34;
  float r=length(u);
  float beam=max(.3-r,0.)*exp(-abs(u.x*u.y)*260.);
  return pow(seed,9.)*(.7+.3*sin(4.e3*seed+t*2.))*(exp(-r*23.)*1.86+beam);
}`;
