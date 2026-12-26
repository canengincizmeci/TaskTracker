import { useMemo, useRef } from "react";
import { Canvas, useFrame, useThree } from "@react-three/fiber";
import * as THREE from "three";
import OrbitalBody from "./engine/OrbitalBody";
import { useVisibleMotion } from "./engine/useVisibleMotion";

type RouteProps = { active: number; highlighted: number; counts: number[] };

const stations = [
  { color: "#d1ff7f", shade: "#187b62", seed: 12, tilt: .39, size: 1.04 },
  { color: "#8ff8ff", shade: "#2d4ddd", seed: 5, tilt: -.58, size: .76 },
  { color: "#dcc3ff", shade: "#693acf", seed: 45, tilt: .26, size: .9 },
  { color: "#ffc17c", shade: "#d33765", seed: 73, tilt: -.25, size: .68 },
];

const routeVertex = /* glsl */ `
  varying vec2 vUv;
  void main() {
    vUv = uv;
    gl_Position = vec4(position.xy, 0.99, 1.);
  }
`;
const routeFragment = /* glsl */ `
  varying vec2 vUv;
  uniform vec2 uSize;
  uniform float uTime, uCount, uActive;
  uniform vec3 uColor;
  const float PI = 3.14159265;
  float hash(vec2 p){
    vec3 q = fract(p.xyx*vec3(.1031,.103,.0973));
    q += dot(q,q.yzx+19.19);
    return fract((q.x+q.z)*q.y);
  }
  float stars(vec2 p, float freq) {
    vec2 xy = p/freq;
    vec2 id = floor(xy);
    float k = hash(id);
    vec2 q = fract(xy) - vec2(hash(id + .72),hash(id + .21));
    float peak = .5 + .25*sin(uTime * .85 + k*50.);
    return step(.69,k)*peak*(1.-smoothstep(0., .95 + k*.65, length(q)*freq));
  }
  void main(){
    vec2 uv = vUv;
    vec2 p = (uv-.5)*uSize;
    float x = uv.x * uCount - .5;
    float center = .095*uSize.y;
    float y = p.y-center;
    float flow = fract(x*.35 - uTime*.09);
    float spark = smoothstep(.83,.99,flow)*(1.-smoothstep(.985,1.,flow));
    float transit = 0.;
    float bend = sin(x*PI);
    for (int i=0; i<6; i++) {
      float j = float(i);
      float dy = y - bend*(9.+j*3.+j*sin(x*1.6 + .3*uTime));
      float opacity = i==2 ? .6 : .098;
      transit += opacity*(1.-smoothstep(.1,1.15,abs(dy))) + (.04 + .16*spark)*exp(-.18*abs(dy));
    }
    float track = (1. - smoothstep(.0, 1.,abs(y + bend*16.)));
    transit += track*(.25+.13*sin(1.2*p.x));
    float emphasis = exp(-abs(x-uActive)*2.6);
    float highlight = exp(-length(vec2((x-uActive)*1.4, y/(uSize.y*.48)))*1.8);
    float dust = stars(p,12.) + stars(p+45.,24.);
    vec3 pathColor = mix(vec3(.36,.62,.92),uColor,clamp(emphasis+.12,0.,1.));
    vec3 light = pathColor*transit*(.55+spark) + uColor*highlight*.2 + vec3(.74,.85,1.)*dust;
    gl_FragColor = vec4(light, 1.);
  }
`;

function Satellites({ radius, count, reduced }: { radius: number; count: number; reduced: boolean }) {
  const ref = useRef<THREE.Group>(null);
  const shown = Math.min(count, 8);
  useFrame((_, dt) => {
    if (!reduced && ref.current) ref.current.rotation.z += Math.min(dt, .1)*.38;
  });
  if (!shown) return null;
  return <group rotation={[.92, .35, -.46]}>
    <group ref={ref}>
      {Array.from({ length: shown }, (_, i) => {
        const a = Math.PI * 2 * i / shown;
        return <mesh key={i} position={[Math.cos(a)*radius, Math.sin(a)*radius, 0]}>
          <sphereGeometry args={[1.7, 8, 6]} />
          <meshBasicMaterial color="#efffff" />
        </mesh>;
      })}
    </group>
  </group>;
}

function RouteScene({ active, highlighted, counts, reduced }: RouteProps & { reduced: boolean }) {
  const { width, height } = useThree(state => state.size);
  const n = counts.length;
  const size = Math.min(width/n*.205, height*.177);
  const track = useRef<THREE.ShaderMaterial>(null);
  const uniforms = useMemo(() => ({
    uCount: { value: n }, uActive: { value: active }, uTime: { value: 0 },
    uSize: { value: new THREE.Vector2(width, height) },
    uColor: { value: new THREE.Color(stations[active].color).convertLinearToSRGB() },
  }), [n, active, width, height]);
  useFrame((_, dt) => {
    if (track.current && !reduced) track.current.uniforms.uTime.value += Math.min(dt, .08);
  });
  return (
    <>
      <mesh renderOrder={-10} frustumCulled={false}>
        <planeGeometry args={[2, 2]} />
        <shaderMaterial ref={track} vertexShader={routeVertex} fragmentShader={routeFragment} uniforms={uniforms}
          depthWrite={false} transparent blending={THREE.AdditiveBlending} />
      </mesh>
      {counts.map((count, index) => {
        const { color, shade, seed, tilt, size: factor } = stations[index];
        const radius = size*factor;
        return <group key={index} position={[(index+.5-n/2)*width/n, height*.095, 0]}>
          <OrbitalBody color={color} shade={shade} seed={seed} radius={radius} tilt={tilt} reduced={reduced}
            selected={active === index || highlighted === index} rings={index === 0 || index === 2} />
          <Satellites count={count} radius={radius*1.72} reduced={reduced} />
        </group>;
      })}
    </>
  );
}

export default function NexusTaskStageCanvas(props: RouteProps) {
  const container = useRef<HTMLDivElement>(null);
  const motion = useVisibleMotion(container);
  return <div ref={container} className="tw-route__frame">
    <Canvas frameloop={motion ? "always" : "demand"} orthographic
      camera={{ position: [0, 0, 350], zoom: 1 }} dpr={[1, 1.6]} gl={{ alpha: true, antialias: true }}>
      <RouteScene {...props} reduced={!motion} />
    </Canvas>
  </div>;
}
