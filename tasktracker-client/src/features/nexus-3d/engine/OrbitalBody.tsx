import { useMemo, useRef } from "react";
import { useFrame } from "@react-three/fiber";
import * as THREE from "three";

const planetVertex = /* glsl */ `
  varying vec3 vP;
  varying vec3 vN;
  void main(){
    vP = normalize(position);
    vN = normalMatrix * normal;
    gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.);
  }
`;

// Seamless spherical noise, sampled at several scales to make thin cloud belts.
const planetFragment = /* glsl */ `
  varying vec3 vP;
  varying vec3 vN;
  uniform vec3 uColor;
  uniform vec3 uShade;
  uniform float uSeed;
  uniform float uLight;

  float hash(vec3 p) {
    p = fract(p * vec3(.1031,.1030,.0973));
    p += dot(p,p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
  }
  float field(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    f = f*f*(3.-2.*f);
    vec2 d = vec2(1.,0.);
    return mix(mix(mix(hash(i),hash(i+d.xyy),f.x),mix(hash(i+d.yxy),hash(i+d.xxy),f.x),f.y),
               mix(mix(hash(i+d.yyx),hash(i+d.xyx),f.x),mix(hash(i+d.yxx),hash(i+1.),f.x),f.y),f.z);
  }
  void main(){
    vec3 p = normalize(vP);
    vec3 n = normalize(vN);
    vec3 light = normalize(vec3(-.61,.72,.26));
    float rim = 1. - clamp(n.z, 0., 1.);
    float sunrise = dot(n,light);
    float day = smoothstep(-.32, .96, sunrise);
    vec3 wind = p * 2.7 + uSeed;
    float turbulence = .67*field(wind) + .24*field(3.8*wind) + .09*field(11.*wind);
    float lat = p.y + .3*turbulence;
    float belts = field(vec3(p.xz*3.,lat*27.)) * .55 + .32*field(vec3(p.xz*9.,lat*65.)) + .13*field(wind*23.);
    vec3 surface = mix(uShade, uColor, smoothstep(.18,.71,belts + .14*sin(lat*14.)));
    surface = mix(surface, vec3(1.), .55*smoothstep(.58,.9, belts));
    surface = mix(vec3(.015,.028,.069) + .09*surface, surface, day);
    vec3 atmosphere = mix(uColor,vec3(1.),clamp(sunrise,0.,1.));
    vec3 c = surface + atmosphere * (.47*pow(rim,2.) + 1.08*pow(rim,7.));
    c += .26*pow(max(0.,sunrise),6.);
    c *= uLight;
    gl_FragColor = vec4(c, 1.);
  }
`;

const auraVertex = /* glsl */ `
  varying vec2 vUv;
  void main() {
    vUv = uv;
    gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.);
  }
`;
const auraFragment = /* glsl */ `
  varying vec2 vUv;
  uniform vec3 uColor;
  uniform float uLight;
  void main() {
    float r = length(vUv-.5)*6.;
    float d = max(0.,r - .98);
    float a = .24*exp(-12.*d) + .17*exp(-2.6*d);
    a *= 1.-smoothstep(2.,3.,r);
    gl_FragColor = vec4(uColor, a*uLight);
  }
`;

export default function OrbitalBody({ color, shade, radius, seed, selected, reduced, rings = false, tilt = .32 }: {
  color: string;
  shade: string;
  radius: number;
  seed: number;
  selected: boolean;
  reduced: boolean;
  rings?: boolean;
  tilt?: number;
}) {
  const sphere = useRef<THREE.Mesh>(null);
  const motion = useRef<THREE.Group>(null);
  // The shader writes sRGB values directly to the transparent canvas.
  const uniforms = useMemo(() => ({
    uColor: { value: new THREE.Color(color).convertLinearToSRGB() },
    uShade: { value: new THREE.Color(shade).convertLinearToSRGB() },
    uSeed: { value: seed },
    uLight: { value: selected ? 1.1 : .77 },
  }), [color, shade, seed, selected]);

  useFrame((_, delta) => {
    if (!sphere.current || !motion.current || reduced) return;
    const dt = Math.min(delta, .08);
    sphere.current.rotation.y += dt * (selected ? .18 : .075);
    motion.current.scale.setScalar(THREE.MathUtils.damp(motion.current.scale.x, selected ? 1.19 : 1, 7, dt));
  });

  return (
    <group scale={radius}>
      <group ref={motion} scale={reduced && selected ? 1.19 : 1}>
        <mesh position={[0, 0, -.4]}>
          <planeGeometry args={[6, 6]} />
          <shaderMaterial transparent depthWrite={false} uniforms={uniforms} vertexShader={auraVertex}
            fragmentShader={auraFragment} blending={THREE.AdditiveBlending} />
        </mesh>
        <group rotation={[0, 0, tilt]}>
          <mesh ref={sphere}>
            <sphereGeometry args={[1, 64, 40]} />
            <shaderMaterial uniforms={uniforms} vertexShader={planetVertex} fragmentShader={planetFragment} />
          </mesh>
          {rings && <group rotation={[Math.PI * .409, 0, 0]}>
            {[[1.24, 1.3, .3], [1.33, 1.51, .53], [1.55, 1.608, .86], [1.68, 1.71, .26]].map(([inner, outer, opacity]) =>
              <mesh key={inner}>
                <ringGeometry args={[inner, outer, 100]} />
                <meshBasicMaterial transparent depthWrite={false} side={THREE.DoubleSide} color={color} opacity={opacity} />
              </mesh>
            )}
          </group>}
        </group>
      </group>
    </group>
  );
}
