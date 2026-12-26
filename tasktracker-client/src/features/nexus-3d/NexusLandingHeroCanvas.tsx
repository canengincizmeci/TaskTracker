import { useEffect, useRef } from "react";
import * as THREE from "three";
import type { SampleTrack } from "./NexusLandingHero3D";

// The fragment shader works in display colors, as do the CSS markers on the rings.
const surface = `
  uniform sampler2D noiseField;
  uniform float time;
  uniform vec2 tilt;
  uniform vec3 tint;
  varying vec3 n;

  float noise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    return texture2D(noiseField, (i + f*f*(3.0 - 2.0*f) + .5) / 256.0).r;
  }

  float clouds(vec2 p) {
    float f = 0.0;
    float a = .5;
    for (int i = 0; i < 6; i++) {
      f += a * noise(p);
      p = mat2(1.72, 1.17, -1.17, 1.72) * p + vec2(9.17, 24.0);
      a *= .52;
    }
    return f;
  }

  void main() {
    vec3 N = normalize(n);
    float z = max(N.z, 0.0);
    vec2 q = mat2(.906,-.423,.423,.906)*N.xy;
    q += tilt * z * .04;
    // Curl the cloud field along latitudes. The source coordinates wrap
    // around the curved surface instead of sliding across the viewport.
    vec2 p = vec2(atan(q.x,z + .0001)*.78 + time*.019, q.y);
    float twist = clouds(p*vec2(3.4,6.8));
    vec2 belt = vec2(p.x, p.y + .15*(twist-.5));
    float plume = clouds(belt * vec2(4.1,17.0) + twist*3.3);
    float stratum = belt.y + (plume-.5)*.12;
    float bands = noise(vec2(stratum * 37., 4.)) * .65
                + noise(vec2(stratum * 129., 7.)) * .35;
    float veins = clouds(vec2(p.x*28., stratum*97.) + plume*7.);
    float frost = smoothstep(.36,.75, .4*plume + .3*bands + .3*veins);
    float latitude = smoothstep(-.56, .95, stratum + plume*.56);
    vec3 deep = mix(vec3(.065,.045,.20), vec3(.017,.21,.40), latitude);
    vec3 ice = mix(vec3(.53,.49,1.),vec3(.46,1.,1.), latitude);
    vec3 color = mix(deep, ice, frost*.87) * (.35 + veins*1.2);
    color += vec3(.23,.28,.3) * smoothstep(.72,.91, veins + plume*.18);
    color += vec3(.12,.17,.32) * pow(1.0-abs(veins-.45),13.);
    // A soft terminator and a grazing key light leave a dark side for
    // the illuminated rings to pass in front of.
    vec3 sun = normalize(vec3(-.74,.94,.14));
    float daylight = dot(sun,N);
    float edge = 1.-z;
    color *= .095 + 1.02*smoothstep(-.37,.96,daylight);
    color += vec3(.038,.045,.095)*(.45+.55*plume);
    color += vec3(.08,.14,.45) * pow(edge, 2.0);
    color += vec3(.14,.53,.93)*pow(edge,2.8)*max(.0,daylight+.24);
    color += vec3(.56,.95,1.)*pow(edge,7.)*max(.1,daylight+.28);
    color += vec3(.18,.05,.28)*pow(edge,3.)*max(0.,-N.y);
    color += tint * (pow(edge, 3.)*.37 + .055);
    gl_FragColor = vec4(color,1.);
  }
`;

const pointVertex = `
  uniform float time;
  uniform float scale;
  uniform float highlight;
  varying float alpha;
  varying vec3 glow;
  void main() {
    float radius = position.y;
    float angle = position.x + time*(1.7-radius)*.042;
    vec3 p = vec3(cos(angle)*radius,sin(angle)*radius,0.);
    vec4 world = modelViewMatrix*vec4(p,1.);
    // Planet shadow on the far edge of the rings
    float light = smoothstep(-.72, .23, world.z+4.);
    float d = abs(radius - .899);
    float streak = (1. - smoothstep(.0,.024,d));
    alpha = (.23 + .73*light) * (.56+streak*.44) * (.85+.45*highlight);
    glow = mix(vec3(.29,.41,.95), vec3(.55,.84,1.), streak);
    glow = mix(glow, vec3(.86,.99,.66), highlight*.52);
    gl_Position = projectionMatrix * world;
    gl_PointSize = max(1.,position.z * scale);
  }
`;

const pointFragment = `
  varying float alpha;
  varying vec3 glow;
  void main() {
    float d = length(gl_PointCoord-.5);
    gl_FragColor = vec4(glow, alpha*(1.-smoothstep(.02,.49,d)));
  }
`;

function makeScene(renderer: THREE.WebGLRenderer) {
  const scene = new THREE.Scene();
  const camera = new THREE.OrthographicCamera(-1.5, 1.5, 1.5, -1.5, .01, 10);
  camera.position.z = 4;
  let seed = 1473;
  const random = () => {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return seed / 4294967296;
  };
  const noise = new THREE.DataTexture(
    Uint8Array.from({ length: 256 * 256 }, () => random() * 256),
    256, 256, THREE.RedFormat
  );
  noise.wrapS = noise.wrapT = THREE.RepeatWrapping;
  noise.magFilter = noise.minFilter = THREE.LinearFilter;
  noise.needsUpdate = true;
  const uniforms = {
    noiseField: { value: noise },
    tilt: { value: new THREE.Vector2() },
    tint: { value: new THREE.Vector3() },
    highlight: { value: 0 },
    time: { value: 0 },
    scale: { value: 1 },
  };
  const planet = new THREE.Mesh(new THREE.SphereGeometry(.62, 144, 96), new THREE.ShaderMaterial({
    uniforms, fragmentShader: surface,
    vertexShader: `
      varying vec3 n;
      void main() {
        n = normal;
        gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.);
      }
    `,
  }));
  scene.add(planet);

  const dust = new THREE.BufferGeometry();
  const particles = new Float32Array(30000 * 3);
  for (let i = 0; i < particles.length; i += 3) {
    const r = random();
    particles[i] = random() * Math.PI * 2;
    particles[i + 1] = r < .53 ? .899 + (random() - .5) * .043
      : r < .86 ? .934 + random() * .082
      : .76 + random() * .4;
    particles[i + 2] = .97 + random() ** 4 * 2.6;
  }
  dust.setAttribute("position", new THREE.BufferAttribute(particles, 3));
  const rings = new THREE.Group();
  rings.rotation.order = "ZXY";
  rings.rotation.z = .42;
  scene.add(rings);

  const swarm = new THREE.Points(dust, new THREE.ShaderMaterial({
    vertexShader: pointVertex, fragmentShader: pointFragment,
    uniforms, transparent: true, depthWrite: false, blending: THREE.AdditiveBlending,
  }));
  swarm.frustumCulled = false;
  rings.add(swarm);

  const orbit = (radius: number, color: string, opacity: number) => {
    const points = Array.from({ length: 320 }, (_, index) => {
      const t = index * Math.PI / 160;
      return new THREE.Vector3(radius * Math.cos(t), radius * Math.sin(t), 0);
    });
    return new THREE.LineLoop(
      new THREE.BufferGeometry().setFromPoints(points),
      new THREE.LineBasicMaterial({ color, opacity, transparent: true, depthWrite: false }),
    );
  };
  for (const radius of [.75,.774,.843,.88,.911,.92,1.024,1.103,1.24]) {
    rings.add(orbit(radius, "#a5edff", radius === .911 ? .96 : .27));
  }

  const taskColors = {
    complete: new THREE.Color("#c1fb68"),
    active: new THREE.Color("#68daff"),
    review: new THREE.Color("#bca0ff"),
  };
  const tracks = ([.78, 1.06, .97]).map((radius, index) => {
    const path = orbit(radius, ["#c1fb68", "#68daff", "#bca0ff"][index], .46);
    path.rotation.set([.48,1.1,.96][index], 0, [-.7,.42,-.72][index], "ZXY");
    const spark = new THREE.Mesh(new THREE.SphereGeometry(.012, 12, 10),
      new THREE.MeshBasicMaterial({ color: path.material.color }));
    path.add(spark);
    scene.add(path);
    return { path, spark, radius, previous: "", changedAt: -1 };
  });

  const target = new THREE.Vector3();
  return {
    draw(time: number, tilt: THREE.Vector2, selected: number, animate: boolean, items?: readonly SampleTrack[]) {
      const ease = animate ? .09 : 1;
      uniforms.time.value = time;
      uniforms.scale.value = renderer.domElement.width / 1000;
      uniforms.tilt.value.lerp(tilt, ease);
      const focus = tracks[selected];
      const color = focus?.path.material.color;
      target.set(color?.r ?? 0, color?.g ?? 0, color?.b ?? 0);
      uniforms.tint.value.lerp(target, ease);
      uniforms.highlight.value = THREE.MathUtils.lerp(uniforms.highlight.value, focus ? 1 : 0, ease);
      rings.rotation.x = -1.28 + uniforms.tilt.value.y * .085;
      rings.rotation.z = .42 + uniforms.tilt.value.x * .052;
      tracks.forEach((track, index) => {
        const { path, spark, radius } = track;
        const item = items?.[index];
        if (item) {
          const state = item.state + item.checks.filter(Boolean).length;
          if (animate && track.previous && track.previous !== state) track.changedAt = time;
          track.previous = state;
          path.material.color.lerp(taskColors[item.state], ease);
          spark.material.color.copy(path.material.color);
        }
        const pulse = animate ? Math.max(0, 1 - (time-track.changedAt)*1.3) : 0;
        const angle = time * (.11 + .025*index) + index*5 + .4 - pulse**2 * Math.PI * 2;
        spark.position.set(Math.cos(angle)*radius, Math.sin(angle)*radius, 0);
        path.material.opacity = selected === index ? .93 : .34;
        spark.scale.setScalar((selected === index ? 1.85 : 1) + pulse*2.4);
      });
      renderer.render(scene, camera);
    },
    dispose() {
      scene.traverse((mesh) => {
        if (mesh instanceof THREE.Mesh || mesh instanceof THREE.Line || mesh instanceof THREE.Points) {
          mesh.geometry.dispose();
          mesh.material.dispose();
        }
      });
      noise.dispose();
    },
  };
}

export default function NexusLandingHeroCanvas({ active, paused, tracks }: {
  active: number;
  paused: boolean;
  tracks?: readonly SampleTrack[];
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const selected = useRef(active);
  const frozen = useRef(paused);
  const examples = useRef(tracks);
  const invalidate = useRef<() => void>(() => undefined);
  useEffect(() => {
    selected.current = active;
    frozen.current = paused;
    examples.current = tracks;
    invalidate.current();
  }, [active, paused, tracks]);

  useEffect(() => {
    const element = canvas.current!;
    const frame = element.parentElement!;
    const target = new THREE.Vector2();
    const motion = window.matchMedia("(prefers-reduced-motion: reduce)");
    const context = element.getContext("webgl2", { alpha: true, antialias: true });
    if (!context) return;
    const renderer = new THREE.WebGLRenderer({ canvas: element, context, alpha: true });
    const scene = makeScene(renderer);
    let visible = false;
    let last = 0;
    let time = 0;
    let raf = 0;
    const draw = (now: number) => {
      raf = 0;
      if (!visible || document.hidden || context.isContextLost()) return;
      const animate = !motion.matches && !frozen.current;
      if (!last || now - last >= 32 || !animate) {
        time += last && animate ? Math.min((now-last)*.001,.08) : 0;
        last = now;
        scene.draw(time, target, selected.current, animate, examples.current);
        if (!element.dataset.ready) element.dataset.ready = "true";
      }
      if (animate) raf = requestAnimationFrame(draw);
    };
    const refresh = () => {
      if (!raf) raf = requestAnimationFrame(draw);
    };
    invalidate.current = refresh;
    const resize = new ResizeObserver(([entry]) => {
      const size = Math.min(1550, Math.round(entry.contentRect.width * Math.min(devicePixelRatio, 1.6)));
      if (size <= 0) return;
      renderer.setSize(size, size, false);
      refresh();
    });
    const intersection = new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      refresh();
    });
    const move = (event: PointerEvent) => {
      if (motion.matches || event.pointerType === "touch") return;
      const bounds = frame.getBoundingClientRect();
      target.set((event.clientX - bounds.left)/bounds.width * 2 - 1, (event.clientY - bounds.top)/bounds.height * 2 - 1);
    };
    const reset = () => target.set(0, 0);
    const lost = () => { delete element.dataset.ready; };
    resize.observe(element);
    intersection.observe(frame);
    frame.addEventListener("pointermove", move);
    frame.addEventListener("pointerleave", reset);
    element.addEventListener("webglcontextlost", lost);
    element.addEventListener("webglcontextrestored", refresh);
    motion.addEventListener("change", refresh);
    document.addEventListener("visibilitychange", refresh);
    return () => {
      invalidate.current = () => undefined;
      resize.disconnect();
      intersection.disconnect();
      frame.removeEventListener("pointermove", move);
      frame.removeEventListener("pointerleave", reset);
      element.removeEventListener("webglcontextlost", lost);
      element.removeEventListener("webglcontextrestored", refresh);
      motion.removeEventListener("change", refresh);
      document.removeEventListener("visibilitychange", refresh);
      cancelAnimationFrame(raf);
      scene.dispose();
      renderer.dispose();
    };
  }, []);
  return <canvas aria-hidden="true" className="orbit-canvas" ref={canvas} />;
}
