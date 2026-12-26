import { useMemo, useRef } from "react";
import { useFrame } from "@react-three/fiber";
import * as THREE from "three";

const vertexShader = /* glsl */ `
  varying vec2 vP;
  void main(){
    vP = position.xy;
    gl_Position = projectionMatrix*modelViewMatrix*vec4(position,1.);
  }
`;
const fragmentShader = /* glsl */ `
  varying vec2 vP;
  uniform float time;
  float line(float d, float width){
    return 1.-smoothstep(width*.3,width,abs(d));
  }
  void main(){
    vec2 p = vP*vec2(.76,1.);
    float r = length(p);
    float a = atan(p.y,p.x);
    float orbit = line(r-3.24,.018)+.7*line(r-3.4,.027)+.5*line(r-4.12,.019);
    float sweep = .77+.23*cos(time*.56-a*4.);
    float ticks = line(r-3.35,.13)*step(.95,cos(a*120.));
    float lathe = line(fract(r*3.)-.5,.071)*.14;
    float glow = exp(-abs(r-3.24)*5.);
    float axis = max(line(p.x,.012),line(p.y,.012));
    float alpha = (.39*orbit+.52*ticks+.17*axis+lathe+.18*glow)*sweep;
    alpha *= smoothstep(.8,1.8,r)*(1.-smoothstep(3.,5.6,r));
    gl_FragColor = vec4(.4,.74,1.,alpha);
  }
`;

export default function OrbitGrid({ reduced }: { reduced: boolean }) {
  const mat = useRef<THREE.ShaderMaterial>(null);
  const uniforms = useMemo(() => ({ time: { value: 0 } }), []);
  useFrame((_, delta) => {
    if (!reduced && mat.current) mat.current.uniforms.time.value += Math.min(delta, .06);
  });
  return <mesh position={[0,-.32,0]} rotation={[-Math.PI/2, 0, 0]} renderOrder={-2}>
    <planeGeometry args={[16, 13]} />
    <shaderMaterial ref={mat} uniforms={uniforms} transparent vertexShader={vertexShader}
      fragmentShader={fragmentShader} depthWrite={false} blending={THREE.AdditiveBlending} />
  </mesh>;
}
