import { useEffect, useRef } from "react";
import * as THREE from "three";
import { arc, type FlightPath } from "../../components/schedule";
import { focusPlanLimit } from "../../components/focusSession";
import { coronaVertex, coronaFragment, globeVertex, globeFragment, ringFragment, ringVertex } from "./engine/mapShaders";
import { skyFragment, skyVertex, routeVertex, routeFragment } from "./engine/scheduleSky";

type Props={flight:FlightPath;motion:boolean;active:number;onFail:()=>void};
const display=(color:string)=>new THREE.Color(color).convertLinearToSRGB();
const positions=(t:number)=>.055+.89*t;

function createSky(renderer:THREE.WebGLRenderer) {
  const scene=new THREE.Scene();
  const camera=new THREE.OrthographicCamera(0,1,1,0,.1,2400);
  camera.position.z=1200;
  const time={value:0}, limit={value:1};
  const sky={
    time,limit,over:{value:0},aspect:{value:1},drift:{value:new THREE.Vector2()},
  };
  const backdrop=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    uniforms:sky,vertexShader:skyVertex,fragmentShader:skyFragment,depthWrite:false,depthTest:false,
  }));
  backdrop.frustumCulled=false;
  backdrop.renderOrder=-2;
  scene.add(backdrop);
  const segments=176;
  const strip=new THREE.PlaneGeometry(1,1,segments,1);
  const path=new THREE.Mesh(strip,new THREE.ShaderMaterial({
    uniforms:{time,limit},vertexShader:routeVertex,fragmentShader:routeFragment,
    transparent:true,depthWrite:false,blending:THREE.AdditiveBlending,side:THREE.DoubleSide,
  }));
  path.frustumCulled=false;
  path.position.z=-116;
  scene.add(path);
  const sphere=new THREE.SphereGeometry(1,62,36);
  const glow=new THREE.PlaneGeometry(4.4,4.4);
  const ring=new THREE.RingGeometry(1.19,2.09,110,1);
  const planets=Array.from({length:focusPlanLimit},(_,i)=>{
    const uniforms={time,tint:{value:display("#78deff")},strength:{value:.1},kind:{value:[3,1,2,0,5,1][i%6]}};
    const globe=new THREE.Mesh(sphere,new THREE.ShaderMaterial({
      uniforms,vertexShader:globeVertex,fragmentShader:globeFragment,
    }));
    const corona=new THREE.Mesh(glow,new THREE.ShaderMaterial({
      uniforms,vertexShader:coronaVertex,fragmentShader:coronaFragment,
      transparent:true,depthWrite:false,blending:THREE.AdditiveBlending,
    }));
    const rings=new THREE.Mesh(ring,new THREE.ShaderMaterial({
      uniforms,vertexShader:ringVertex,fragmentShader:ringFragment,
      transparent:true,depthWrite:false,side:THREE.DoubleSide,
    }));
    rings.rotation.order="ZXY";
    rings.rotation.set(1.31,0,i%2 ? .29 : -.29);
    rings.visible=i%3===1;
    globe.rotation.order="ZXY";
    globe.rotation.z=i%2 ? .31 : -.18;
    const system=new THREE.Group();
    system.add(globe,corona,rings);
    scene.add(system);
    return {globe,system,uniforms};
  });
  let w=0,h=0;
  let first=true;
  const mouse=new THREE.Vector2();
  return {
    mouse,
    resize(width:number,height:number) {
      w=width;h=height;
      sky.aspect.value=w/h;
      camera.right=w;camera.top=h;
      camera.updateProjectionMatrix();
      renderer.setPixelRatio(Math.min(1.6,window.devicePixelRatio||1));
      renderer.setSize(w,h,false);
      const attr=strip.attributes.position;
      for(let i=0;i<=segments;i++){
        const t=i/segments;
        const x=t*w,y=h*(1-arc((t-.055)/.89));
        attr.setXYZ(i,x,y+14,0);
        attr.setXYZ(i+segments+1,x,y-14,0);
      }
      attr.needsUpdate=true;
      first=true;
    },
    render({flight,active,motion}:Props,dt:number) {
      if(!w||!h)return;
      const ease=!motion||first ? 1 : 1-Math.exp(-dt*13);
      time.value+=motion?dt:0;
      sky.drift.value.lerp(mouse,ease);
      limit.value+=(positions(flight.cutoff)-limit.value)*ease;
      sky.over.value=flight.cutoff<1 ? 1 : 0;
      planets.forEach(({globe,system,uniforms},i)=>{
        const slot=flight.nodes[i];
        if(!slot){system.visible=false;return;}
        const lit=slot.index===active;
        const size=Math.min(23+Math.sqrt(slot.minutes)*3.65,w*slot.width*.28,h*.153)*(lit?1.08:1);
        const target=w*positions(slot.center);
        const amount=system.visible?ease:1;
        system.visible=true;
        system.position.x+=(target-system.position.x)*amount;
        system.position.y=h*(1-arc((system.position.x/w-.055)/.89));
        system.scale.setScalar(system.scale.x+(size-system.scale.x)*amount);
        uniforms.strength.value=lit?1.1:.35;
        uniforms.tint.value.set(slot.color).convertLinearToSRGB();
        globe.rotation.y=1.96*i+time.value*.096+sky.drift.value.x*.24;
        globe.rotation.x=sky.drift.value.y*.3;
      });
      first=false;
      renderer.render(scene,camera);
    },
    dispose() {
      scene.traverse(obj=>{if(obj instanceof THREE.Mesh)obj.material.dispose();});
      [sphere,ring,glow,strip,backdrop.geometry].forEach(geometry=>geometry.dispose());
      renderer.dispose();
    },
  };
}

export default function ScheduleSky(props:Props) {
  const {onFail}=props;
  const canvas=useRef<HTMLCanvasElement>(null);
  const input=useRef(props),wake=useRef(()=>{});
  useEffect(()=>{input.current=props;wake.current();},[props]);
  useEffect(()=>{
    const element=canvas.current!;
    const container=element.parentElement!;
    let renderer:THREE.WebGLRenderer;
    try {
      renderer=new THREE.WebGLRenderer({canvas:element,antialias:true,powerPreference:"low-power"});
    } catch {onFail();return;}
    renderer.debug.onShaderError=()=>queueMicrotask(onFail);
    const scene=createSky(renderer);
    let frame=0,last=0,visible=false;
    const paint=(now:number)=>{
      frame=0;
      if(!visible||document.hidden)return;
      if(!input.current.motion||now-last>=32){
        try{scene.render(input.current,Math.min(.08,(now-last)*.001));}
        catch{onFail();return;}
        last=now;
      }
      if(input.current.motion)frame=requestAnimationFrame(paint);
    };
    const refresh=()=>{if(!frame)frame=requestAnimationFrame(paint);};
    wake.current=refresh;
    const resize=new ResizeObserver(([{contentRect:{width,height}}])=>{
      if(width&&height){scene.resize(width,height);refresh();}
    });
    const observe=new IntersectionObserver(([entry])=>{
      visible=entry.isIntersecting;
      if(visible)refresh();
    });
    const move=(e:PointerEvent)=>{
      if(e.pointerType!=="mouse"||!input.current.motion)return;
      const rect=element.getBoundingClientRect();
      scene.mouse.set((e.clientX-rect.x)/rect.width-.5,(e.clientY-rect.y)/rect.height-.5);
    };
    resize.observe(element);
    observe.observe(element);
    container.addEventListener("pointermove",move);
    element.addEventListener("webglcontextlost",onFail);
    document.addEventListener("visibilitychange",refresh);
    return ()=>{
      wake.current=()=>{};
      cancelAnimationFrame(frame);
      observe.disconnect();
      resize.disconnect();
      container.removeEventListener("pointermove",move);
      element.removeEventListener("webglcontextlost",onFail);
      document.removeEventListener("visibilitychange",refresh);
      scene.dispose();
    };
  },[onFail]);
  return <canvas aria-hidden="true" ref={canvas}/>;
}
