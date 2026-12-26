import { useEffect, useRef } from "react";
import * as THREE from "three";
import type { MapGroup, Point, WorkMap } from "./engine/workMap";
import { mapAngle, orbitPoint, pigments, routeControls } from "./engine/workMap";
import { stepColor } from "./engine/tracePlan";
import {
  coronaVertex, coronaFragment, ribbonVertex, ribbonFragment,
  globeFragment, globeVertex, pathFragment, pathVertex,
  ringFragment, ringVertex, starFragment, starVertex,
} from "./engine/mapShaders";

type Animation = (time: number, id: string, progress: number) => void;
const color = (hex: string) => new THREE.Color(hex).convertLinearToSRGB();
const TAU = Math.PI * 2;
// Surface, axial tilt and rotation follow the group through layout changes.
const surfaces: Record<MapGroup, number> = {
  Pending: 0, InProgress: 1, InReview: 2, Completed: 3, Cancelled: 4,
  Low: 1, Medium: 2, High: 0, Critical: 5,
};

function drawMap(renderer: THREE.WebGLRenderer, map: WorkMap, angles: Map<MapGroup,number>, previous?: WorkMap) {
  const {width, height} = map;
  const scene = new THREE.Scene();
  const camera = new THREE.OrthographicCamera(0, width, height, 0, .1, 3000);
  camera.position.z = 1500;
  const animate: Animation[] = [];
  const time = { value: 0 };
  const pointer = new THREE.Vector2();
  const field = renderer.domElement.parentElement!;
  const move = (event: PointerEvent) => {
    if (event.pointerType !== "mouse") return;
    const rect = field.getBoundingClientRect();
    pointer.set((event.clientX-rect.left)/width-.5,(event.clientY-rect.top)/height-.5);
  };
  const reset = () => { pointer.set(0,0); };
  field.addEventListener("pointermove",move);
  field.addEventListener("pointerleave",reset);
  const ratio = Math.min(window.devicePixelRatio || 1, 1.75);
  renderer.setPixelRatio(ratio);
  renderer.setSize(width, height, false);
  const point = (p: Point, z: number) => new THREE.Vector3(p.x, height - p.y, z);

  // A repeatable distribution keeps the star field stable during filtering.
  let seed = 8901;
  const random = () => {
    seed = Math.imul(seed, 16807) >>> 0;
    return seed / 4294967296;
  };
  const stars: number[] = [], sizes: number[] = [], phases: number[] = [];
  for (let i=0; i < Math.min(3000, width * height / 184); i++) {
    const x = random() * width;
    const y = random() * height;
    stars.push(x,y, -280 - random()*40);
    sizes.push(.65 + 2.8 * random() ** 6);
    phases.push(random()*TAU);
  }
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(stars,3));
  geometry.setAttribute("size", new THREE.Float32BufferAttribute(sizes,1));
  geometry.setAttribute("phase", new THREE.Float32BufferAttribute(phases,1));
  const starField = new THREE.Points(geometry, new THREE.ShaderMaterial({
    vertexShader:starVertex, fragmentShader:starFragment,
    uniforms:{time, pixelRatio:{value:ratio}}, transparent:true, depthWrite:false,
  }));
  scene.add(starField);
  animate.push(() => {
    starField.position.x += (-pointer.x*19-starField.position.x)*.085;
    starField.position.y += (pointer.y*13-starField.position.y)*.085;
  });

  function thread(points: THREE.Vector3[], hex: string, alpha: number, speed: number) {
    const line = new THREE.BufferGeometry().setFromPoints(points);
    line.setAttribute("along", new THREE.Float32BufferAttribute(points.map((_, i) => i/(points.length-1)),1));
    const opacity = {value:alpha};
    scene.add(new THREE.Line(line, new THREE.ShaderMaterial({
      uniforms:{time, opacity, tint:{value:color(hex)}, speed:{value:speed}},
      vertexShader:pathVertex, fragmentShader:pathFragment,
      blending:THREE.AdditiveBlending, transparent:true, depthWrite:false,
    })));
    return opacity;
  }

  function filament(curve: THREE.CubicBezierCurve3, hex: string, index: number, related?: string[], step?:number) {
    const segments = 68;
    const strip = new THREE.PlaneGeometry(1,1,segments,1);
    const {position} = strip.attributes;
    for (let i=0; i<=segments; i++) {
      const p = curve.getPointAt(i/segments);
      const tangent = curve.getTangentAt(i/segments);
      const normal = new THREE.Vector3(-tangent.y,tangent.x,0).multiplyScalar(related ? 9 : 7);
      position.setXYZ(i,p.x+normal.x,p.y+normal.y,p.z);
      position.setXYZ(i+segments+1,p.x-normal.x,p.y-normal.y,p.z);
    }
    const opacity = {value:0};
    scene.add(new THREE.Mesh(strip, new THREE.ShaderMaterial({
      uniforms:{time,opacity,tint:{value:color(hex)},phase:{value:index*.28},
        destination:{value:color(step==null ? hex : stepColor(step+1))},
        stepIndex:{value:step??-1}, arcLength:{value:curve.getLength()}},
      side:THREE.DoubleSide, vertexShader:ribbonVertex,fragmentShader:ribbonFragment,
      transparent:true,depthWrite:false,blending:THREE.AdditiveBlending,
    })));
    animate.push((_, id, progress) => {
      const lit = related?.includes(id);
      opacity.value = progress*(step!=null ? 1.65 : lit ? 1.4 : related ? (map.family || map.zoom) ? .52 : .12 : .66);
    });
  }

  map.routes.forEach((route,index) => {
    const {from,to,color:hex,related} = route;
    const z = related && !map.cardWidth ? 98 : -165;
    const start = point(from,z), end = point(to,z);
    const strands = related ? 0 : 2;
    for (let i=-strands; i<=strands; i++) {
      const [a,b] = routeControls(route,map,i);
      const curve = new THREE.CubicBezierCurve3(start,point(a,z),point(b,z),end);
      if (i === 0) filament(curve,hex,index,related,route.step);
      else thread(curve.getPoints(76),hex,.29,.17+i*.021);
    }
  });

  const sphere = new THREE.SphereGeometry(1,80,52);
  map.worlds.forEach((world, i) => {
    const {radius,group} = world;
    const hex = pigments[group];
    const tint = {value:color(hex)};
    const kind = surfaces[group];
    const strength = {value:0};
    const body = new THREE.Mesh(sphere, new THREE.ShaderMaterial({
      vertexShader:globeVertex, fragmentShader:globeFragment,
      uniforms:{tint, strength, time, kind:{value:kind}},
    }));
    body.position.copy(point(world,0));
    body.scale.setScalar(radius);
    body.rotation.order = "ZXY";
    body.rotation.z = kind===2 ? .31 : -.32;
    scene.add(body);
    const corona = new THREE.Mesh(new THREE.PlaneGeometry(4.5,4.5), new THREE.ShaderMaterial({
      uniforms:{tint,strength}, vertexShader:coronaVertex,fragmentShader:coronaFragment,
      transparent:true,depthWrite:false,blending:THREE.AdditiveBlending,
    }));
    corona.position.copy(point(world,-1));
    corona.scale.setScalar(radius);
    scene.add(corona);

    let rings: THREE.Mesh | undefined;
    if (kind === 2) {
      rings = new THREE.Mesh(
        new THREE.RingGeometry(1.2,2.08,144,64),
        new THREE.ShaderMaterial({
          vertexShader:ringVertex,fragmentShader:ringFragment, uniforms:{tint},
          side:THREE.DoubleSide, transparent:true, depthWrite:false,
        }),
      );
      rings.position.copy(body.position);
      rings.scale.setScalar(radius);
      rings.rotation.order = "ZXY";
      rings.rotation.set(1.315,0,.31);
      scene.add(rings);
    }

    const members = map.satellites.filter(s => s.color === hex);
    const axes = world.orbits;
    for (let j=0; j<3; j++) {
      const rx = axes[j]?.rx ?? axes[0].rx*(1+j*.18);
      const ry = axes[j]?.ry ?? axes[0].ry*(1+j*.18);
      const points = Array.from({length:161},(_,k) => {
        const p = orbitPoint(world,{rx,ry},mapAngle(k,160));
        if (!axes[j]) p.y += (p.x-world.x)*(i%2 ? -.1 : .1)*j;
        return point(p,-75);
      });
      thread(points,hex,[.47,.19,.095][j],.05+j*.007);
    }
    // Ease the same world between the overview and the expanded orbit.
    const origin = previous?.width === width && !!previous.zoom !== !!map.zoom
      ? previous.worlds.find(w => w.group === group) : undefined;
    let angle = angles.get(group) ?? 0;
    const offset = kind*1.37;
    animate.push((t,id,progress) => {
      if (origin) {
        const size = THREE.MathUtils.lerp(origin.radius,radius,progress);
        body.position.x = THREE.MathUtils.lerp(origin.x,world.x,progress);
        body.position.y = height - THREE.MathUtils.lerp(origin.y,world.y,progress);
        body.scale.setScalar(size);
        corona.scale.setScalar(size);
        corona.position.set(body.position.x,body.position.y,-1);
        rings?.scale.setScalar(size);
        rings?.position.copy(body.position);
      }
      const active = map.zoom?.tasks.findIndex(node => node.id === id) ?? -1;
      if (active >= 0) {
        const desired = active*TAU/map.zoom!.tasks.length;
        angle += Math.atan2(Math.sin(desired-angle),Math.cos(desired-angle))*.22;
        angles.set(group,angle);
      }
      body.rotation.y = t*(.042+kind*.004)+offset+angle+.12*pointer.x;
      body.rotation.x = -.09*pointer.y;
      strength.value = map.family || map.zoom || members.some(s => s.node.id === id) ? 1 : .1;
    });
  });

  // The DOM buttons handle keyboard, pointer and touch. These meshes occupy
  // the same projected positions and move the focus reticle with the preview.
  const beacon = new THREE.RingGeometry(9,10.5,64,1,.22,TAU-.44);
  const bead = new THREE.SphereGeometry(1,16,12);
  map.satellites.forEach(({node,color:hex,x,y}) => {
    const material = new THREE.MeshBasicMaterial({color:hex});
    const side = map.zoom && x < width/2 ? 1 : -1;
    const p = point({x:map.cardWidth ? x+side*(map.cardWidth/2-15) : x,y},106);
    const previousNode = previous?.satellites.find(s => s.node.id === node.id);
    const origin = previousNode && !map.cardWidth && !previous?.cardWidth && previous?.width === width
      ? point(previousNode,106) : p;
    const moon = new THREE.Mesh(bead, material);
    moon.position.copy(p);
    const reticle = new THREE.Mesh(beacon, material);
    reticle.position.copy(p);
    scene.add(moon,reticle);
    animate.push((t,id,progress) => {
      moon.position.lerpVectors(origin,p,progress);
      reticle.position.copy(moon.position);
      const active = id === node.id;
      moon.scale.setScalar(active ? 5.3 : node.subTaskId === null ? 3.55 : 2.7);
      reticle.visible = active;
      reticle.rotation.z = t;
      reticle.scale.setScalar(.97+.1*Math.sin(t*3));
    });
  });

  return {
    render(t: number, id: string, progress: number) {
      time.value = t;
      for (const update of animate) update(t,id,progress);
      renderer.render(scene,camera);
    },
    dispose() {
      field.removeEventListener("pointermove",move);
      field.removeEventListener("pointerleave",reset);
      const resources = new Set<THREE.BufferGeometry | THREE.Material>([sphere,beacon,bead]);
      scene.traverse(object => {
        if (object instanceof THREE.Mesh || object instanceof THREE.Line || object instanceof THREE.Points) {
          resources.add(object.geometry);
          resources.add(object.material);
        }
      });
      resources.forEach(resource => resource.dispose());
    },
  };
}

export default function NexusTaskUniverseCanvas({map, selectedId, paused, onFail}: {
  map: WorkMap; selectedId: string; paused: boolean; onFail: () => void;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const renderer = useRef<THREE.WebGLRenderer | null>(null);
  const lastMap = useRef<WorkMap | undefined>(undefined);
  const angles = useRef(new Map<MapGroup,number>());
  const playing = useRef(!paused);
  const clock = useRef(0);
  const selected = useRef(selectedId);
  const wake = useRef<() => void>(() => {});

  useEffect(() => {
    selected.current = selectedId;
    playing.current = !paused;
    wake.current();
  }, [selectedId,paused]);

  useEffect(() => {
    const element = canvas.current!;
    try {
      renderer.current = new THREE.WebGLRenderer({canvas:element, alpha:true, antialias:true, powerPreference:"low-power"});
    } catch { onFail(); return; }
    element.addEventListener("webglcontextlost", onFail);
    return () => {
      element.removeEventListener("webglcontextlost", onFail);
      renderer.current?.dispose();
      renderer.current = null;
    };
  }, [onFail]);

  useEffect(() => {
    if (!renderer.current) return;
    const drawing = drawMap(renderer.current,map,angles.current,lastMap.current);
    const intro = lastMap.current && playing.current ? clock.current : -1;
    lastMap.current = map;
    let visible = true, frame = 0, last = 0;
    const render = (now: number) => {
      frame = 0;
      if (!visible || document.hidden) return;
      if (!last || now-last >= 32 || !playing.current) {
        if (playing.current && last) clock.current += Math.min(.08,(now-last)/1000);
        last = now;
        const blend = playing.current ? Math.min(1,(clock.current-intro)/.46) : 1;
        try {
          drawing.render(clock.current,selected.current,1-(1-blend)**3);
        } catch {
          onFail();
          return;
        }
      }
      if (playing.current) frame = requestAnimationFrame(render);
    };
    const refresh = () => { if (!frame) frame = requestAnimationFrame(render); };
    wake.current = refresh;
    const observer = new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      if (visible) refresh();
    });
    observer.observe(canvas.current!);
    document.addEventListener("visibilitychange",refresh);
    refresh();
    return () => {
      wake.current = () => {};
      cancelAnimationFrame(frame);
      observer.disconnect();
      document.removeEventListener("visibilitychange",refresh);
      drawing.dispose();
    };
  }, [map,onFail]);
  return <canvas ref={canvas} aria-hidden="true"/>;
}
