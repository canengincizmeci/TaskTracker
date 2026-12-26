import {useEffect,useRef} from "react";
import * as THREE from "three";
import {globeVertex,globeFragment,ringVertex,ringFragment,coronaVertex,coronaFragment} from "./engine/mapShaders";
import {fieldVS,fieldFS,filamentVS,filamentFS,moteVS,moteFS,transferFS,transferVS} from "./engine/routeShaders";
import {colors,stopX,streamY,transfers,type Stop} from "./engine/routes";
import type {TracePoint} from "./useRouteTrace";

type Props={routes:Stop[][];lane:number;index:number;pins:string[];still:boolean;fail:(value:boolean)=>void;
  trace:TracePoint[];drawing:boolean};

const color=(value:string)=>new THREE.Color(value).convertLinearToSRGB();
function build(){
  const scene=new THREE.Scene();
  const camera=new THREE.OrthographicCamera(0,1,1,0,.1,2600);
  camera.position.z=1250;
  const time={value:0},width={value:1},height={value:1},aspect={value:1};
  const gaze={value:new THREE.Vector2()},pointer=new THREE.Vector2();
  const fieldTint={value:color(colors[0])};
  const background=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    vertexShader:fieldVS,fragmentShader:fieldFS,uniforms:{time,aspect,gaze,tint:fieldTint},depthTest:false,depthWrite:false,
  }));
  background.frustumCulled=false;
  background.renderOrder=-4;
  scene.add(background);
  const materials=new Set<THREE.Material>();
  const geometries=new Set<THREE.BufferGeometry>();
  const orb=new THREE.SphereGeometry(1,52,32);
  const aura=new THREE.PlaneGeometry(4.25,4.25);
  const rings=new THREE.RingGeometry(1.16,2.1,120,1);
  const dust=new THREE.BufferGeometry();
  const count=480;
  const seed=Float32Array.from({length:count*3},(_,i)=>Math.abs(Math.sin(i*17.27+1.6)*2842.384)%1);
  dust.setAttribute("position",new THREE.BufferAttribute(new Float32Array(count*3),3));
  dust.setAttribute("orbit",new THREE.BufferAttribute(seed,3));
  const luminous={transparent:true,depthWrite:false,blending:THREE.AdditiveBlending};
  const detail=220;
  const beam=new THREE.PlaneGeometry(1,1,80,1);
  const bridges=Array.from({length:5},(_,i)=>{
    const vec=()=>({value:new THREE.Vector2()});
    const uniforms={time,width,height,phase:{value:i*.32},manual:{value:0},start:vec(),finish:vec(),a:vec(),b:vec()};
    const mesh=new THREE.Mesh(beam,new THREE.ShaderMaterial({
      ...luminous,uniforms,side:THREE.DoubleSide,vertexShader:transferVS,fragmentShader:transferFS,
    }));
    mesh.frustumCulled=false;
    scene.add(mesh);
    return {mesh,uniforms};
  });
  const tracks=colors.map((paint,i)=>{
    const uniforms={time,width,height,tint:{value:color(paint)},phase:{value:i},strength:{value:0}};
    const strip=new THREE.PlaneGeometry(1,1,detail,1);
    const ribbon=new THREE.Mesh(strip,new THREE.ShaderMaterial({
      ...luminous,uniforms,side:THREE.DoubleSide,vertexShader:filamentVS,fragmentShader:filamentFS,
    }));
    ribbon.position.z=-150;
    ribbon.frustumCulled=false;
    const motes=new THREE.Points(dust,new THREE.ShaderMaterial({
      ...luminous,uniforms,vertexShader:moteVS,fragmentShader:moteFS,
    }));
    motes.frustumCulled=false;
    scene.add(ribbon,motes);
    const bodies=Array.from({length:5},()=>{
      const input={time,tint:{value:color(paint)},kind:{value:0},strength:{value:0}};
      const sphere=new THREE.Mesh(orb,new THREE.ShaderMaterial({
        uniforms:input,vertexShader:globeVertex,fragmentShader:globeFragment,
      }));
      const rim=new THREE.Mesh(aura,new THREE.ShaderMaterial({
        ...luminous,uniforms:input,vertexShader:coronaVertex,fragmentShader:coronaFragment,
      }));
      const ring=new THREE.Mesh(rings,new THREE.ShaderMaterial({
        uniforms:input,vertexShader:ringVertex,fragmentShader:ringFragment,side:THREE.DoubleSide,transparent:true,depthWrite:false,
      }));
      const group=new THREE.Group();
      group.add(sphere,rim,ring);
      group.position.z=100;
      scene.add(group);
      return {group,sphere,ring,input,id:"",seed:0};
    });
    return {strip,bodies,uniforms};
  });
  scene.traverse(el=>{
    if(el instanceof THREE.Mesh||el instanceof THREE.Points){materials.add(el.material);geometries.add(el.geometry);}
  });
  let snap=true;
  return {
    pointer,
    resize(w:number,h:number){
      width.value=w;height.value=h;aspect.value=w/h;camera.right=w;camera.top=h;
      camera.updateProjectionMatrix();
      tracks.forEach(({strip},i)=>{
        const vertices=strip.attributes.position;
        for(let j=0;j<=detail;j++){
          const x=.113+j/detail*.91;
          const y=(1-streamY(i,x))*h;
          const half= Math.min(h*.12,48);
          vertices.setXYZ(j,w*x,y+half,0);
          vertices.setXYZ(j+detail+1,w*x,y-half,0);
        }
        vertices.needsUpdate=true;
      });
      snap=true;
    },
    paint(renderer:THREE.WebGLRenderer,props:Props,dt:number){
      const {routes,lane,index,still,pins,drawing,trace}=props;
      const step=snap||still?1:1-Math.exp(-dt*12);
      time.value+=still?0:dt;
      gaze.value.lerp(pointer,step*.7);
      fieldTint.value.lerp(tracks[lane].uniforms.tint.value,step);
      const w=width.value,h=height.value;
      const id=routes[lane][index].path;
      const links=transfers(routes,id,drawing?trace:undefined);
      bridges.forEach(({mesh,uniforms:u},i)=>{
        mesh.visible=!!links[i];
        if(!links[i])return;
        const {from,to,a,b}=links[i];
        u.start.value.set(from.x,from.y);u.finish.value.set(to.x,to.y);
        u.a.value.set(a.x,a.y);u.b.value.set(b.x,b.y);
        u.manual.value=Number(drawing);
      });
      tracks.forEach(({bodies,uniforms},row)=>{
        const chosen=!drawing&&row===lane;
        uniforms.strength.value+=((chosen?1:.18)-uniforms.strength.value)*step;
        const entries=routes[row];
        bodies.forEach((body,col)=>{
          const entry=entries[col];
          const {group,sphere,ring,input}=body;
          group.visible=!!entry;
          if(!entry)return;
          const x=stopX(col,entries.length);
          const selected=drawing ? trace.some(s=>s.row===row&&s.col===col) : entry.path===id;
          const locked=drawing ? selected : pins.includes(entry.path);
          const size=Math.min(h*.057,w*.205/entries.length,27)*(selected?1.15:chosen?1:.79);
          if(entry.path!==body.id){
            body.id=entry.path;
            body.seed=(entry.task.taskId*97+(entry.task.subTaskId??0)*13+(entry.task.latestSubmissionId??0))%257;
            input.kind.value=body.seed%6;
            group.scale.setScalar(size*.18);
            group.position.x=w*(x-.04);
          }
          ring.visible=locked || selected;
          ring.rotation.order="ZXY";
          ring.rotation.set(1.25,0,.38*Math.cos(body.seed+time.value*.15));
          sphere.rotation.y=time.value*.19+body.seed+gaze.value.x*.32;
          sphere.rotation.x=gaze.value.y*.26;
          input.strength.value+=((selected?1.25:chosen?.61:.16)-input.strength.value)*step;
          input.tint.value.copy(uniforms.tint.value);
          if(locked)input.tint.value.setRGB(1,.83,.28);
          group.position.x+=(x*w-group.position.x)*step;
          group.position.y=h*(1-streamY(row,group.position.x/w));
          group.scale.setScalar(group.scale.x+(size-group.scale.x)*step);
        });
      });
      snap=false;
      renderer.render(scene,camera);
    },
    dispose(){materials.forEach(m=>m.dispose());geometries.forEach(g=>g.dispose());},
  };
}

export default function RouteSky(props:Props){
  const canvas=useRef<HTMLCanvasElement>(null);
  const latest=useRef(props);
  const wake=useRef(()=>{});
  const {fail}=props;
  useEffect(()=>{latest.current=props;wake.current();},[props]);
  useEffect(()=>{
    const el=canvas.current!,pane=el.parentElement!;
    let renderer:THREE.WebGLRenderer;
    try{renderer=new THREE.WebGLRenderer({canvas:el,powerPreference:"low-power",antialias:true});}
    catch{fail(true);return;}
    let disposed=false;
    const abort=()=>{if(!disposed)fail(true);};
    renderer.debug.onShaderError=()=>queueMicrotask(abort);
    const sky=build();
    let frame=0,last=0,visible=false;
    const run=(ts:number)=>{
      frame=0;
      if(!visible||document.hidden||disposed)return;
      if(latest.current.still||ts-last>=32){
        try{sky.paint(renderer,latest.current,Math.min(.085,(ts-last)/1000));}
        catch{abort();return;}
        last=ts;
      }
      if(!latest.current.still)frame=requestAnimationFrame(run);
    };
    const refresh=()=>{if(!disposed&&!frame)frame=requestAnimationFrame(run);};
    wake.current=refresh;
    const resize=new ResizeObserver(([entry])=>{
      const {width,height}=entry.contentRect;if(!width||!height)return;
      renderer.setPixelRatio(Math.min(1.5,window.devicePixelRatio||1));
      renderer.setSize(width,height,false);
      sky.resize(width,height);refresh();
    });
    const watch=new IntersectionObserver(([entry])=>{visible=entry.isIntersecting;if(visible)refresh();});
    const move=(e:PointerEvent)=>{
      if(latest.current.still||e.pointerType!=="mouse")return;
      const box=pane.getBoundingClientRect();
      sky.pointer.set((e.clientX-box.x)/box.width-.5,(e.clientY-box.y)/box.height-.5);
    };
    resize.observe(el);watch.observe(el);
    el.addEventListener("webglcontextlost",abort);
    document.addEventListener("visibilitychange",refresh);
    pane.addEventListener("pointermove",move);
    return ()=>{
      disposed=true;
      cancelAnimationFrame(frame);
      wake.current=()=>{};
      resize.disconnect();watch.disconnect();
      document.removeEventListener("visibilitychange",refresh);
      pane.removeEventListener("pointermove",move);
      el.removeEventListener("webglcontextlost",abort);
      sky.dispose();renderer.dispose();
    };
  },[fail]);
  return <canvas ref={canvas} className="rl-live" aria-hidden="true"/>;
}
