import { useEffect, useLayoutEffect, useMemo, useRef, type RefObject } from "react";
import { Canvas, useFrame, useThree } from "@react-three/fiber";
import { Color, Group, MathUtils } from "three";
import type { OrbitBody } from "./OrbitAtlas";
import VisibleFrames from "./engine/VisibleFrames";

const terrainVertex = `
varying vec3 vPoint;
varying vec3 vNormal;
void main() {
  vPoint = position;
  vNormal = normalize(normalMatrix * normal);
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.);
}`;

const terrainFragment = `
varying vec3 vPoint;
varying vec3 vNormal;
uniform vec3 uColor;
uniform float uSeed;

// Domain-warped strata create a distinct, stable surface for each workspace.
float hash(vec3 p) {
  p = fract(p * vec3(.1031, .103, .0973));
  p += dot(p, p.yxz + 33.33);
  return fract((p.x + p.y) * p.z);
}
float noise(vec3 p) {
  vec3 i = floor(p), f = fract(p);
  f = f*f*(3. - 2.*f);
  return mix(
    mix(mix(hash(i), hash(i+vec3(1,0,0)), f.x), mix(hash(i+vec3(0,1,0)), hash(i+vec3(1,1,0)), f.x), f.y),
    mix(mix(hash(i+vec3(0,0,1)), hash(i+vec3(1,0,1)), f.x), mix(hash(i+vec3(0,1,1)), hash(i+1.), f.x), f.y), f.z);
}
float fractal(vec3 p) {
  float sum = 0., gain = .5;
  for (int i=0; i<5; i++) {
    sum += noise(p)*gain;
    gain *= .53;
    p = p.yzx*2.08 + vec3(8.4, 2., 3.);
  }
  return sum;
}
void main() {
  vec3 n = normalize(vNormal);
  vec3 p = normalize(vPoint) + uSeed;
  float warp = fractal(p*3.);
  float clouds = fractal(p*5. + warp*2.);
  float bands = sin(42.*p.y + clouds*15. + warp*7.);
  float layer = smoothstep(.28,.72,clouds+(.06+.09*cos(uSeed*2.))*bands);
  vec3 pigment = mix(vec3(.008,.016,.042), uColor*.75, layer);
  pigment = mix(pigment, vec3(.94,.96,1.), smoothstep(.58,.78,clouds)*.72);
  float lit = dot(n, normalize(vec3(-.65,.68,.34)));
  float rim = pow(1.-max(n.z,0.), 3.);
  vec3 color = pigment*(.024+max(lit,0.)*1.48) + .006*uColor;
  color += mix(uColor, vec3(1.), .23)*rim*mix(.12,2.6,smoothstep(-.5,.7,lit));
  color += uColor*.18*pow(1.-abs(lit),5.)*(.4+clouds);
  gl_FragColor = vec4(color,1.);
  #include <colorspace_fragment>
}`;

const ringFragment = `
varying vec3 vPoint;
uniform vec3 uColor;
uniform float uSeed;
void main() {
  float r = length(vPoint.xy);
  float bands = .5 + .5*sin(r*72.+uSeed) * (1.-smoothstep(.018,.053,fwidth(r)));
  float mask = smoothstep(1.22,1.33,r)*(1.-smoothstep(1.43,1.75,r));
  float alpha = mask * (.18+.44*bands) + .54*(1.-smoothstep(0.,.026,abs(r-1.79)));
  alpha *= .6 + .4*smoothstep(-.2,.2,vPoint.y);
  gl_FragColor = vec4(mix(uColor,vec3(1.),.32),alpha);
  #include <colorspace_fragment>
}`;

type AtlasProps = {
  bodies: OrbitBody[];
  layer: RefObject<HTMLDivElement | null>;
  reduced: boolean;
};

function Globe({ body, layer, reduced, order }: Omit<AtlasProps, "bodies"> & { body: OrbitBody; order: number }) {
  const group = useRef<Group>(null);
  const globe = useRef<Group>(null);
  const satellite = useRef<Group>(null);
  const invalidate = useThree(state => state.invalidate);
  const seed = (body.id * 7.17) % 61;
  const uniforms = useMemo(() => ({
    uColor: { value: new Color(body.color) },
    uSeed: { value: seed },
  }), [body.color, seed]);
  const day = body.day;
  const angle = Math.PI / 2 - (day ?? 0) * 2 * Math.PI / 7;

  useLayoutEffect(() => {
    const parent = layer.current?.parentElement;
    const anchor = parent?.querySelector<HTMLElement>(`[data-orbit="${body.id}"]`);
    if (!parent || !anchor) return;
    const resize = () => {
      const frame = parent.getBoundingClientRect();
      const box = anchor.getBoundingClientRect();
      if (!group.current) return;
      group.current.position.set(
        box.left - frame.left + (box.width - frame.width) / 2,
        frame.top - box.top + (frame.height - box.height) / 2,
        0,
      );
      group.current.scale.setScalar(box.width / 2);
      invalidate();
    };
    const observer = new ResizeObserver(resize);
    observer.observe(parent);
    observer.observe(anchor);
    resize();
    return () => observer.disconnect();
  }, [body.id, layer, invalidate, order]);

  useFrame((_, delta) => {
    if (reduced) return;
    const dt = Math.min(.08, delta);
    if (globe.current) {
      globe.current.rotation.y += dt * (body.active ? .35 : .07);
      globe.current.scale.setScalar(MathUtils.damp(globe.current.scale.x, body.active ? 1.08 : 1, 6, dt));
    }
    if (satellite.current) {
      satellite.current.rotation.z = MathUtils.damp(satellite.current.rotation.z, angle, 9, dt);
    }
  });

  return (
    <group ref={group}>
      <group ref={globe} rotation={[.08, seed, (seed % 1 - .5) * 1.2]}>
        <mesh>
          <sphereGeometry args={[1, 64, 40]} />
          <shaderMaterial uniforms={uniforms} vertexShader={terrainVertex} fragmentShader={terrainFragment} />
        </mesh>
      </group>
      <group rotation={[0, 0, .2 + .54 * Math.sin(seed * 4)]}>
        <mesh rotation={[1.36, 0, 0]}>
          <ringGeometry args={[1.2, 1.83, 128]} />
          <shaderMaterial uniforms={uniforms} vertexShader={terrainVertex} fragmentShader={ringFragment}
            transparent depthWrite={false} />
        </mesh>
      </group>
      {day !== undefined && (
        <group ref={satellite} rotation={[0, 0, reduced ? angle : Math.PI / 2]}>
          <mesh position={[1.42, 0, 1]}>
            <sphereGeometry args={[.07, 16, 12]} />
            <meshBasicMaterial color="#f6ffde" />
          </mesh>
        </group>
      )}
    </group>
  );
}

function AtlasScene({ bodies, layer, reduced }: AtlasProps) {
  useEffect(() => {
    const element = layer.current;
    if (!element) return;
    element.setAttribute("data-rendered", "true");
    return () => {
      element.removeAttribute("data-rendered");
    };
  }, [layer]);

  return bodies.map((body, order) => <Globe key={body.id} order={order} body={body} layer={layer} reduced={reduced} />);
}

export default function OrbitAtlasCanvas(props: AtlasProps) {
  return (
    <Canvas orthographic dpr={[1, 1.5]} frameloop="demand" gl={{ alpha: true, antialias: true }}
      camera={{ position: [0, 0, 500], near: .1, far: 1000, zoom: 1 }}>
      <VisibleFrames reduced={props.reduced} />
      <AtlasScene {...props} />
    </Canvas>
  );
}
