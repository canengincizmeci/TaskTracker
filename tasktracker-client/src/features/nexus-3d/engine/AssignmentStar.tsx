import { useFrame } from "@react-three/fiber";
import { useMemo, useRef } from "react";
import * as THREE from "three";
import type { SubTaskStatus } from "../../../types/subTask";
import { stages, subtaskColors } from "../../../utils/subtaskLens";

const vertex = /* glsl */`
  varying vec2 uvDisk;
  void main() {
    // Face the camera during manual rotation, with a world-space diameter.
    uvDisk = position.xy;
    vec4 p = modelViewMatrix * vec4(0.,0.,0.,1.);
    p.xy += position.xy;
    gl_Position = projectionMatrix * p;
  }
`;
const fragment = /* glsl */`
  varying vec2 uvDisk;
  uniform vec3 tint;
  uniform float time, seed;
  float hash(vec2 v){
    vec3 p=fract(v.xyx*vec3(.1031,.102,.0973));
    p+=dot(p,p.yzx+32.43);
    return fract((p.x+p.y)*p.z);
  }
  float grain(vec2 p){
    vec2 a=floor(p), b=fract(p);
    b=b*b*(3.-2.*b);
    return mix(mix(hash(a),hash(a+vec2(1.,0.)),b.x),mix(hash(a+vec2(0.,1.)),hash(a+1.),b.x),b.y);
  }
  float plasma(vec2 p){
    mat2 rotation = mat2(.79,.61,-.61,.79);
    float f=0., k=.53;
    for(int i=0; i<5; i++){
      f+=grain(p)*k;
      p=rotation*p*2.1+7.8; k*=.51;
    }
    return f;
  }
  void main(){
    vec2 p = uvDisk/.78;
    float r=length(p), t=time*.28;
    vec2 direction = p/max(.001,r);
    float strands=plasma(7.*direction+seed+vec2(t-r*.35,-t));
    float flare = exp(-max(0.,r-1.)*(6.5-5.*strands));
    float mantle = .54*flare + .79*exp(-18.*abs(r-1.)) + .9*pow(strands,3.)*flare;
    if(r>1.){
      gl_FragColor = vec4(mix(tint,vec3(1.),mantle*.53),mantle);
      return;
    }
    vec3 normal=vec3(p,sqrt(max(0.,1.-r*r)));
    vec2 coordinate = p/(.48+normal.z)+seed;
    float shell=plasma(coordinate*4.+t);
    float detail=plasma(coordinate*11.-vec2(t,0.)+shell*4.1);
    float hot = .42+smoothstep(.22,.77,shell*.45+detail*.55);
    vec3 color=tint*hot + vec3(.14,.16,.20)*detail;
    color+=pow(1.-normal.z,2.1)*(.55+.35*strands);
    color+=pow(max(0.,dot(normal,normalize(vec3(-.6,.5,.52)))),3.)*.56;
    gl_FragColor=vec4(color,1.);
  }
`;

// The arc lengths show the full status distribution even while drilling down.
// A person's work can be complete while the shared subtask is still in progress.
export type AssignmentFocus = {
  id:number; name:string; counts:Record<SubTaskStatus,number>; total:number;
  chooseStatus:(stage: SubTaskStatus)=>void;
};
export default function AssignmentStar({person, reduced, onReset}: {
  person:AssignmentFocus; reduced:boolean; onReset:()=>void;
}) {
  const personId=person.id;
  const material = useRef<THREE.ShaderMaterial>(null);
  const uniforms = useMemo(()=>({
    tint:{value:new THREE.Color().setHSL((personId*.618+.24)%1,.76,.66)},
    seed:{value:(personId%127)*.763}, time:{value:0},
  }),[personId]);
  const bands = useMemo(()=>{
    let offset = 0;
    const bands = [];
    for (const stage of stages) {
      if (!person.counts[stage]) continue;
      const band = {stage, start:offset, count:person.counts[stage], color:subtaskColors[stage]};
      offset+=band.count;
      bands.push(band);
    }
    return bands;
  },[person.counts]);
  useFrame((_, delta)=>{
    if (!reduced && material.current) material.current.uniforms.time.value += Math.min(delta,.06);
  });
  const step = 2*Math.PI/person.total;
  return <group position={[0,.15,0]}>
    <mesh raycast={()=>{}}>
      <planeGeometry args={[3.8,3.8]}/>
      <shaderMaterial ref={material} vertexShader={vertex} fragmentShader={fragment} uniforms={uniforms}
        transparent depthWrite={false}/>
    </mesh>
    <mesh onClick={e=>{e.stopPropagation(); if (e.delta < 6) onReset();}}>
      <sphereGeometry args={[.71,20,12]}/><meshBasicMaterial transparent opacity={0} depthWrite={false}/>
    </mesh>
    <group rotation={[-Math.PI/2,0,0]}>
      {bands.map(band => <group key={band.stage}>
        <mesh>
          <ringGeometry args={[1.12,1.27,Math.max(4,Math.ceil(112*band.count/person.total)),1,
            Math.PI/2-(band.start+band.count)*step,step*band.count-Math.min(.064,step*.22)]}/>
          <meshBasicMaterial side={THREE.DoubleSide} color={band.color} />
        </mesh>
        <mesh onClick={e=>{e.stopPropagation(); if(e.delta<6) person.chooseStatus(band.stage);}}>
          <ringGeometry args={[.95,1.46,40,1,Math.PI/2-(band.start+band.count)*step,step*band.count]}/>
          <meshBasicMaterial transparent opacity={0} depthWrite={false} side={THREE.DoubleSide}/>
        </mesh>
      </group>)}
      <mesh><ringGeometry args={[1.35,1.364,128]}/><meshBasicMaterial side={THREE.DoubleSide} color="#dff5ff" transparent opacity={.52}/></mesh>
    </group>
  </group>;
}
