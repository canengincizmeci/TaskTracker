import { useEffect, useRef } from "react";
import * as THREE from "three";
import {
  skyVertex, skyFragment, terrainVertex, terrainFragment, sparkFragment,
} from "./engine/horizonShaders";

type Frame = {
  levels: number[];
  critical: number[];
  highlight: number;
  paused: boolean;
};

function buildLandscape(renderer: THREE.WebGLRenderer, canvas: HTMLCanvasElement, frame: Frame) {
  const scene = new THREE.Scene();
  const camera = new THREE.OrthographicCamera(-1,1,.5,-.5,.1,12);
  camera.position.set(0,2,5);
  camera.lookAt(0,0,0);
  const uniforms = {
    time: {value: 0},
    aspect: {value: 1},
    gaze: {value: new THREE.Vector2()},
    heights: {value: [...frame.levels]},
    critical: {value: [...frame.critical]},
    highlighted: {value: frame.highlight},
    pixelRatio: {value: 1},
  };
  const sky = new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    uniforms, vertexShader:skyVertex, fragmentShader:skyFragment, depthWrite:false, depthTest:false,
  }));
  sky.renderOrder=-1;
  const terrain = new THREE.Mesh(new THREE.PlaneGeometry(1,1,260,116),new THREE.ShaderMaterial({
    uniforms, vertexShader:terrainVertex, fragmentShader:terrainFragment, side:THREE.DoubleSide,
  }));
  const points = new THREE.BufferGeometry();
  const coords = new Float32Array(550*2);
  for (let i=0;i<coords.length;i++) coords[i]=(i%2 ? .18 : .08)+((i+1)*.61803399%1)*(i%2 ? .44 : .84);
  // Scatter the depth separately from x to avoid diagonal particle streaks.
  for (let i=1;i<coords.length;i+=2) coords[i]=.16+((i+1)*.41421356%1)*.44;
  points.setAttribute("uv",new THREE.BufferAttribute(coords,2));
  points.setAttribute("position",new THREE.BufferAttribute(new Float32Array(550*3),3));
  const sparks = new THREE.Points(points,new THREE.ShaderMaterial({
    uniforms, defines:{SPARKS:1}, vertexShader:terrainVertex, fragmentShader:sparkFragment,
    transparent:true, blending:THREE.AdditiveBlending, depthWrite:false,
  }));
  for (const mesh of [sky,terrain,sparks]) {
    mesh.frustumCulled=false;
    scene.add(mesh);
  }
  return {
    resize(width:number, height:number) {
      const density = Math.min(devicePixelRatio || 1, 1.6);
      const aspect = width / height;
      uniforms.aspect.value=aspect;
      uniforms.pixelRatio.value=density;
      renderer.setPixelRatio(density);
      renderer.setSize(width,height,false);
      camera.left=-aspect/2;
      camera.right=aspect/2;
      camera.updateProjectionMatrix();
    },
    render(data:Frame, gaze:THREE.Vector2, delta:number) {
      uniforms.time.value+=delta;
      const blend=data.paused ? 1 : 1-Math.exp(-delta*11);
      uniforms.gaze.value.lerp(gaze,blend);
      uniforms.highlighted.value=data.highlight;
      for (let i=0;i<7;i++) {
        uniforms.heights.value[i]+=blend*(data.levels[i]-uniforms.heights.value[i]);
        uniforms.critical.value[i]=data.critical[i];
      }
      if (canvas.width && canvas.height) renderer.render(scene,camera);
    },
    cleanup() {
      for (const mesh of [sky,terrain,sparks]) {
        mesh.geometry.dispose();
        mesh.material.dispose();
      }
    },
  };
}

export default function HorizonCanvas({view,onFail}: {view:Frame;onFail:()=>void}) {
  const ref=useRef<HTMLCanvasElement>(null);
  const input=useRef(view);
  const wake=useRef(()=>{});
  useEffect(()=>{ input.current=view; wake.current(); },[view]);
  useEffect(()=>{
    const canvas=ref.current!, container=canvas.parentElement!;
    let renderer:THREE.WebGLRenderer;
    try {
      renderer = new THREE.WebGLRenderer({canvas,alpha:false,antialias:true,powerPreference:"low-power"});
    } catch {onFail(); return;}
    renderer.debug.onShaderError=()=>queueMicrotask(onFail);
    const scene=buildLandscape(renderer,canvas,input.current);
    const gaze=new THREE.Vector2();
    let visible=false, id=0, last=0;
    const tick=(now:number)=>{
      id=0;
      if (!visible || document.hidden) return;
      const data=input.current;
      if (data.paused || now-last>=32) {
        const dt=data.paused ? 0 : Math.min(.08,(now-last)*.001);
        last=now;
        try { scene.render(data,gaze,dt); }
        catch {onFail();return;}
      }
      if (!data.paused) id=requestAnimationFrame(tick);
    };
    const refresh=()=>{ if (!id) id=requestAnimationFrame(tick); };
    wake.current=refresh;
    const move=(event: PointerEvent)=>{
      if (input.current.paused || event.pointerType!=="mouse") return;
      const box=container.getBoundingClientRect();
      gaze.set((event.clientX-box.x)/box.width-.5,.5-(event.clientY-box.y)/box.height);
    };
    const reset=()=>gaze.set(0,0);
    const resize=new ResizeObserver(([entry])=>{
      const {width,height}=entry.contentRect;
      if (width && height) {scene.resize(width,height);refresh();}
    });
    const observer=new IntersectionObserver(([entry])=>{
      visible=entry.isIntersecting;
      if (visible) refresh();
    });
    observer.observe(canvas);
    resize.observe(canvas);
    container.addEventListener("pointermove",move);
    container.addEventListener("pointerleave",reset);
    canvas.addEventListener("webglcontextlost",onFail);
    document.addEventListener("visibilitychange",refresh);
    return ()=>{
      wake.current=()=>{};
      cancelAnimationFrame(id);
      observer.disconnect();
      resize.disconnect();
      document.removeEventListener("visibilitychange",refresh);
      canvas.removeEventListener("webglcontextlost",onFail);
      container.removeEventListener("pointermove",move);
      container.removeEventListener("pointerleave",reset);
      scene.cleanup();
      renderer.dispose();
    };
  },[onFail]);
  return <canvas ref={ref} aria-hidden="true"/>;
}
