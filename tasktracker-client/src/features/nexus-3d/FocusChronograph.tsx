import { useEffect, useRef } from "react";
import * as THREE from "three";

type Props = {
  motion:boolean; running:boolean; progress:number; color:string; bearing?:number; onFail:(available:boolean) => void;
};

// Each vertex lies on one of 88 filaments winding around the countdown.
// The hour hand travels clockwise from the top and energizes nearby strands.
const vertex = /* glsl */`
uniform float elapsed;
uniform float hand;
uniform float dial;
uniform float tuning;
uniform vec2 pointer;
varying float vBrightness;
varying float vHue;
void main() {
  float angle = position.x;
  float seed = position.y;
  float phase = position.z;
  float t = elapsed*.36;
  float ripple = sin(angle*4. + t + seed*2.) * .5 + cos(angle*6.-t*1.6)*.25;
  float twist = angle*3. + t + phase + ripple;
  float tube = .031 + .036*seed;
  float magnet = tuning*pow(max(cos(angle-dial),0.),10.);
  float radius = .741 + .03*sin(angle*5.-t*.7) + tube * cos(twist) - magnet*(.126+seed*.04);
  float height = sin(twist) * tube * 1.5;
  vec3 p = vec3(sin(angle)*radius,cos(angle)*radius,height);
  p.xy += pointer * p.z * .34;
  float pulse = pow(max(cos(angle + hand*6.2831853),0.),14.);
  float flow = pow(max(cos(2.*angle - t*2.5 + phase*.1),0.),10.);
  vBrightness = (.5+.5*cos(phase*17.))*(.15 + .35*flow + .5*pulse) + .07;
  vBrightness *= .52+height*2.6+magnet*.95;
  vHue = .5 + .5*sin(angle + phase*.6 + t);
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p,1.);
}`;
const fragment = /* glsl */`
uniform vec3 tint;
varying float vBrightness;
varying float vHue;
void main() {
  vec3 gradient = mix(vec3(.14,.63,1.), tint, smoothstep(.06,.86,vHue));
  gl_FragColor = vec4(gradient, vBrightness);
}`;

export default function FocusChronograph({motion, running, progress, color, bearing, onFail}: Props) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const params = useRef({motion, running, progress, color, bearing});
  const wake = useRef<() => void>(() => {});
  useEffect(() => {
    params.current = {motion,running,progress,color,bearing};
    wake.current();
  }, [motion,running,progress,color,bearing]);
  useEffect(() => {
    const element = canvas.current!;
    const fail = () => onFail(false);
    let renderer: THREE.WebGLRenderer;
    try {
      renderer = new THREE.WebGLRenderer({canvas:element,alpha:true,antialias:true,powerPreference:"low-power"});
    } catch {fail();return;}
    const camera = new THREE.OrthographicCamera(-1,1,1,-1,.1,6);
    camera.position.z = 2;
    const scene = new THREE.Scene();
    const geometry = new THREE.BufferGeometry();
    const points: number[] = [];
    const lines: number[] = [];
    for (let strand=0;strand<88;strand++) {
      for (let segment=0;segment<=320;segment++) {
        const i = points.length/3;
        points.push(segment*Math.PI/160,strand/88, strand * 2.39996323);
        if (segment) lines.push(i-1,i);
      }
    }
    geometry.setAttribute("position",new THREE.Float32BufferAttribute(points,3));
    geometry.setIndex(lines);
    const uniforms = {
      elapsed:{value:0}, hand:{value:0}, pointer:{value:new THREE.Vector2()},
      tint:{value:new THREE.Color()},
      dial:{value:0},tuning:{value:0},
    };
    const material = new THREE.ShaderMaterial({
      vertexShader:vertex,fragmentShader:fragment,uniforms,transparent:true,depthWrite:false,
      blending:THREE.AdditiveBlending,
    });
    const filaments = new THREE.LineSegments(geometry,material);
    filaments.frustumCulled = false;
    scene.add(filaments);

    const pointer = new THREE.Vector2();
    const parent = element.parentElement!;
    const move = (e:PointerEvent) => {
      const box = parent.getBoundingClientRect();
      pointer.set(2*(e.clientX-box.left)/box.width-1,1-2*(e.clientY-box.top)/box.height);
    };
    const leave = () => pointer.set(0,0);
    let frame = 0, last = 0;
    const render = (time:number) => {
      frame = 0;
      if (document.hidden) return;
      const next = params.current;
      if (next.motion && time-last<32) {frame = requestAnimationFrame(render);return;}
      if (next.motion) {
        uniforms.elapsed.value += Math.min(.08,(time-last)/1000)*(next.running ? 1.7 : .58);
        uniforms.pointer.value.lerp(pointer,.11);
      }
      uniforms.tint.value.set(next.color).convertLinearToSRGB();
      uniforms.hand.value = next.progress;
      uniforms.dial.value = (next.bearing??0)*Math.PI/180;
      uniforms.tuning.value = Number(next.bearing!==undefined);
      last = time;
      try { renderer.render(scene,camera); } catch { fail();return; }
      if (next.motion) frame = requestAnimationFrame(render);
    };
    const refresh = () => { if (!frame) frame = requestAnimationFrame(render); };
    const resize = new ResizeObserver(([entry]) => {
      const size = Math.min(1280,Math.round(entry.contentRect.width * Math.min(2,window.devicePixelRatio || 1)));
      if (size) renderer.setSize(size,size,false);
      refresh();
    });
    wake.current = refresh;
    parent.addEventListener("pointermove",move);
    parent.addEventListener("pointerleave",leave);
    element.addEventListener("webglcontextlost",fail);
    document.addEventListener("visibilitychange",refresh);
    resize.observe(parent);
    return () => {
      wake.current = () => {};
      resize.disconnect();
      cancelAnimationFrame(frame);
      parent.removeEventListener("pointermove",move);
      parent.removeEventListener("pointerleave",leave);
      element.removeEventListener("webglcontextlost",fail);
      document.removeEventListener("visibilitychange",refresh);
      geometry.dispose();
      material.dispose();
      renderer.dispose();
    };
  }, [onFail]);
  return <canvas aria-hidden="true" ref={canvas}/>;
}
