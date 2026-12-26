import * as THREE from "three";
import { release, screenVertex, starNoise, useSceneSurface } from "./engine/sceneSurface";
import type { Placed } from "./engine/blueprint";

type Props={
  points: Placed[]; selected:number; day:number; paused:boolean;
  onFail:()=>void; colors:string[];
  conflicts:{from:number;to:number}[];
  preview?:boolean;
};

const nursery=/*glsl*/`
varying vec2 point;
uniform vec2 size, mouse;
uniform float time;
${starNoise}
void main(){
  vec2 q=(point-.5)*size/460.;
  vec2 p=q+mouse*.041;
  float t=time*.044;
  float d=mist(p*.86+vec2(t*.3,t*.25));
  vec2 curl=vec2(mist(p*1.62+d+t*.37),mist(p*1.85+3.2-d-t*.29))-.48;
  p+=.32*curl;
  float dust=mist(p*vec2(2.3,3.5)+curl*1.2+t*.15);
  float fire=mist(5.*p+2.*curl+1.5*dust);
  float band=abs(p.y+.17*sin(p.x*3.-t)+.18*curl.x);
  float air=(.1+.47*exp(-2.3*band))*pow(1.3*dust,2.3);
  vec3 ink=mix(vec3(.05,.34,.96),vec3(.84,.22,.64),smoothstep(-.55,.75,p.x+curl.y+.14*sin(t)));
  vec3 c=vec3(.015,.027,.074)+ink*(air*(.12+.89*fire)+.03*d);
  c+=vec3(.7,.85,1.)*(stars(p*47.,time)+.55*stars(p*102.+5.,time));
  c+=vec3(.65,.47,1.)*pow(.4+.73*fire,7.)*exp(-band*3.8)*.68;
  vec2 px=point*size;
  vec2 grid=abs(fract(px/36.)-.5);
  c+=vec3(.31,.42,.66)*(.36*step(max(grid.x,grid.y),.021)+.046*step(min(grid.x,grid.y),.014));
  c*=.8+.2*smoothstep(0.,.25,min(point.y,1.-point.y));
  gl_FragColor=vec4(c,1.);
}`;
const surface=/*glsl*/`
varying vec3 p,n;
uniform float time, energy, seed;
uniform vec3 tint;
${starNoise}
void main(){
  vec3 v=normalize(p);
  float t=time*.22+seed;
  float edge=pow(1.-clamp(dot(normalize(n),vec3(0.,0.,1.)),0.,1.),1.45);
  float a=atan(v.y,v.x),r=length(v.xy);
  vec2 s=vec2(cos(a+r*4.-t),sin(a+r*4.-t));
  float haze=mist(2.1*s+r*5.+t*.26);
  float fire=mist(4.6*s+5.3*haze+2.4*r-t*.4);
  float streaks=pow(noise(44.*s-t),3.);
  float shell=exp(-abs(r-.72-haze*.12)*19.);
  float beam=exp(-abs(r-.9)*79.);
  vec3 c=vec3(.024,.048,.118)+tint*(.07+.7*edge+.24*energy);
  c+=tint*(shell*(haze+.43*fire)+streaks*.55)*smoothstep(.3,.73,r);
  c+=(.4+.78*tint)*(.56*beam+.83*pow(edge,3.)+.48*shell*fire);
  c*=.56+.44*smoothstep(.22,.62,r);
  gl_FragColor=vec4(c,1.);
}`;
const vertex=/*glsl*/`
varying vec3 p,n;
void main(){
  p=position;n=normalMatrix*normal;
  gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);
}`;
const filaments=/*glsl*/`
uniform vec3 a,b;
uniform float time, clash;
varying vec2 uvFlow;
void main(){
  float t=position.x,k=position.y,side=position.z;
  float h=t*t*(3.-2.*t);
  float wave=sin(t*3.14159);
  float phase=6.28318*(t*1.5+k*.333)-time*1.45;
  vec3 p=vec3(mix(a.x,b.x,t),mix(a.y,b.y,h),-35.);
  p.y+=wave*sin(phase)*6.+side*(k==0.?3.6:1.4);
  if(clash>0.){
    p.x+=wave*51.+side*2.;
    p.y+=wave*35.;
  }
  p.z+=wave*cos(phase)*8.;
  uvFlow=vec2(t,side);
  gl_Position=projectionMatrix*modelViewMatrix*vec4(p,1.);
}`;
const pulse=/*glsl*/`
uniform vec3 tint;
uniform float time, hot, phase, clash;
varying vec2 uvFlow;
void main(){
  float d=abs(uvFlow.y);
  float u=uvFlow.x;
  float f=pow(.5+.5*cos(6.283*(u*1.5-time*.47+phase)),17.);
  float energy=exp(-abs(u-phase)*14.)*hot;
  if(clash>0.){
    float m=pow(max(0.,cos(u*37.7-time*2.7)),3.);
    gl_FragColor=vec4(1.,.19+m*.24,.36+m*.34,(.21+m)*(1.-d));return;
  }
  gl_FragColor=vec4(mix(tint,vec3(1.),.48*f+.27*hot),(.29+.39*hot+.5*f+energy)*(1.-smoothstep(.02,1.,d)));
}`;

function streamGeometry(){
  const pos:number[]=[],indices:number[]=[];
  for(let k=0;k<3;k++)for(let i=0;i<=80;i++){
    const n=pos.length/3;
    pos.push(i/80,k,-1,i/80,k,1);
    if(i>0)indices.push(n-2,n-1,n,n,n-1,n+1);
  }
  const geo=new THREE.BufferGeometry();
  geo.setAttribute("position",new THREE.Float32BufferAttribute(pos,3));
  geo.setIndex(indices);
  return geo;
}

function build(renderer:THREE.WebGLRenderer){
  const scene=new THREE.Scene(),camera=new THREE.OrthographicCamera(0,1,1,0,1,1500);
  camera.position.z=600;
  const time={value:0},size={value:new THREE.Vector2()},mouse={value:new THREE.Vector2()};
  const field=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    uniforms:{time,size,mouse},vertexShader:screenVertex,fragmentShader:nursery,depthTest:false,depthWrite:false,
  }));
  field.frustumCulled=false;field.renderOrder=-10;scene.add(field);
  const sphere=new THREE.SphereGeometry(29,48,32);
  const orbit=new THREE.TorusGeometry(39,.47,5,96);
  const tail=new THREE.TorusGeometry(39,1.35,6,54,1.23);
  const star=new THREE.OctahedronGeometry(3.6);
  const wire=streamGeometry();
  const fixed=new Set<THREE.BufferGeometry>([sphere,orbit,tail,star,wire]);
  function makeNode(id:number){
    const node=new THREE.Group();
    const tint={value:new THREE.Color()},energy={value:0};
    const core=new THREE.Mesh(sphere,new THREE.ShaderMaterial({
      uniforms:{time,tint,energy,seed:{value:id*3.7}},vertexShader:vertex,fragmentShader:surface,
    }));
    const axes=new THREE.Group(),ring=new THREE.Group();
    const shell=new THREE.MeshBasicMaterial({transparent:true,opacity:.76});
    const flame=new THREE.MeshBasicMaterial({color:0xffffff});
    const comet=new THREE.Mesh(star,flame);
    comet.position.set(39,0,0);
    ring.add(new THREE.Mesh(orbit,shell),new THREE.Mesh(tail,shell),comet);
    const cross=new THREE.Mesh(orbit,shell);
    cross.rotation.x=1.04;cross.rotation.z=-.48;
    cross.scale.setScalar(1.22);
    axes.add(ring,cross);
    node.add(axes,core);scene.add(node);
    return {node,tint,energy,axes,ring,shell,comet,dispose(){
      core.material.dispose();shell.dispose();flame.dispose();scene.remove(node);
    }};
  }
  const nodes=new Map<number,ReturnType<typeof makeNode>>();
  function makeArc(){
    const uniforms={a:{value:new THREE.Vector3()},b:{value:new THREE.Vector3()},time,
      hot:{value:0},tint:{value:new THREE.Color()},phase:{value:0},clash:{value:0}};
    const line=new THREE.Mesh(wire,new THREE.ShaderMaterial({uniforms,vertexShader:filaments,fragmentShader:pulse,
      side:THREE.DoubleSide,depthWrite:false,blending:THREE.AdditiveBlending,transparent:true}));
    line.frustumCulled=false;scene.add(line);
    return {uniforms,dispose(){line.material.dispose();scene.remove(line);}};
  }
  const arcs:ReturnType<typeof makeArc>[]=[];
  const target=new THREE.Color();
  return {
    resize(w:number,h:number){
      camera.right=w;camera.top=h;camera.updateProjectionMatrix();size.value.set(w,h);
    },
    draw({points,selected,colors,day,conflicts,preview}:Props,dt:number,cursor:THREE.Vector2){
      if(preview && (camera.right!==850||camera.top!==389)){
        camera.right=850;camera.top=389;camera.updateProjectionMatrix();
      }
      time.value+=dt;
      mouse.value.copy(cursor);
      for(const [id,body] of nodes)if(!points.some(p=>p.id===id)){body.dispose();nodes.delete(id);}
      let total=0;
      for(const [i,item] of points.entries()){
        const {id,x,y}=item;
        const body=nodes.get(id)??makeNode(id);
        const blend=nodes.has(id)&&dt?1-Math.exp(-dt*13):1;
        nodes.set(id,body);
        const {node,tint,energy,axes,ring,shell,comet}=body;
        node.position.set(x,camera.top-y,0);
        tint.value.lerp(target.set(colors[i]).convertLinearToSRGB(),blend);
        shell.color.set(colors[i]);
        energy.value+=(Number(id===selected)-energy.value)*blend;
        node.scale.setScalar(.91+.19*energy.value);
        axes.rotation.z=Math.sin(id*12.4)*.58+cursor.x*.5;
        axes.rotation.y=cursor.y*.44;
        ring.rotation.x=.38+Math.sin(id*4.1+time.value*.63)*.26;
        ring.rotation.z=time.value*(id%2===0?.6:-.63)+id;
        comet.rotation.y=time.value*2.;
      }
      for(const item of points)for(const from of item.after){
        const arc=arcs[total]??makeArc();arcs[total++]=arc;
        const {a,b,hot,phase,tint}=arc.uniforms;
        arc.uniforms.clash.value=0;
        a.value.copy(nodes.get(from)!.node.position);b.value.copy(nodes.get(item.id)!.node.position);
        const parent=points.find(p=>p.id===from)!;
        hot.value=Number(selected===from||selected===item.id);
        tint.value.copy(nodes.get(item.id)!.tint.value);
        phase.value=THREE.MathUtils.clamp((day-parent.start)/Math.max(1,parent.end-parent.start),0,1);
      }
      for(const {from,to} of conflicts){
        const arc=arcs[total]??makeArc();arcs[total++]=arc;
        arc.uniforms.a.value.copy(nodes.get(from)!.node.position);
        arc.uniforms.b.value.copy(nodes.get(to)!.node.position);
        arc.uniforms.clash.value=1;
      }
      while(arcs.length>total)arcs.pop()!.dispose();
      renderer.render(scene,camera);
    },
    dispose(){
      for(const body of nodes.values())body.dispose();
      for(const arc of arcs)arc.dispose();
      fixed.forEach(g=>g.dispose());release(scene);
    },
  };
}

export default function BlueprintSky(props:Props){
  const ref=useSceneSurface(props,build);
  return <canvas ref={ref} className="bp-sky" aria-hidden="true"/>;
}
