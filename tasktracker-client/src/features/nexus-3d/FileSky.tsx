import * as THREE from "three";
import type { FileNode } from "../../components/fileAtlasModel";
import { fileLinks,ink,radii } from "../../components/fileAtlasModel";
import {release,screenVertex,starNoise,useSceneSurface} from "./engine/sceneSurface";

type Props={
  nodes:FileNode[];selected:number;pin:number|null;hover:number|null;
  paused:boolean;onFail:()=>void;
};

const galaxy=/*glsl*/`
varying vec2 point;
uniform vec2 ratio,cursor,focus;
uniform float time;
uniform vec3 radii;
${starNoise}
void main(){
  vec2 xy=(point-.5)*ratio;
  vec2 p=xy*vec2(1.,1.33)+cursor*.033;
  float a=atan(p.y,p.x);
  float r=max(length(p),.02);
  float drift=time*.075;
  float swirl=.48*sin(2.*a-r*8.+drift)+.5;
  vec2 twist=vec2(cos(a-r*3.+drift),sin(a-r*3.+drift))*r;
  float dust=mist(5.*twist);
  float textureCloud=mist(11.*twist+.83*dust-drift*.18);
  vec3 tint=mix(vec3(.12,.07,.73),vec3(.0,.68,.93),.5+.5*sin(3.*a-4.*r));
  vec3 c=vec3(.016,.033,.092)+tint*(.2+.7*swirl)*dust*textureCloud*.87;
  float gas=exp(-abs(r-.31-.07*swirl-.08*dust)*13.);
  c+=gas*tint*.5*textureCloud;
  c+=vec3(.56,.8,1.)*(stars(p*37.+9.,time)+.72*stars(p*80.,time));
  c+=vec3(.2,.75,1.)*.52*exp(-r*10.);
  float rad=length(xy);
  float angle=atan(xy.y,xy.x);
  for(int i=0;i<3;i++){
    float n=float(i);
    vec3 hue=i==0?vec3(.31,.89,1.):(i==1?vec3(.73,.45,1.):vec3(.6,1.,.32));
    float d=rad-radii[i];
    float tick=pow(.5+.5*sin(angle*140.+time*.12),7.);
    float pulse=pow(.5+.5*cos(3.*angle+time*(.43+n*.3)),18.);
    float base=.72*exp(-abs(d)*620.)+.26*exp(-abs(d-.01)*920.);
    float trail=pulse*(.69*exp(-abs(d)*220.)+.25*exp(-abs(d)*37.));
    float marks=step(abs(d-.019),.005)*tick*.65;
    c+=hue*(base+trail+marks+.12*exp(-abs(d)*68.));
  }
  float center=abs(rad-.105);
  c+=vec3(.58,.85,1.)*exp(-center*480.)*(.63+.31*sin(angle*95.+time*.8));
  c+=vec3(.18,.58,1.)*pow(.5+.5*cos(2.*angle+drift*19.),4.)*exp(-center*41.);
  c+=vec3(.35,.85,1.)*exp(-abs(xy.y)*470.-abs(xy.x)*15.);
  c+=vec3(.78,.93,1.)*exp(-length(xy-focus)*32.);
  c*=1.-.73*smoothstep(.45,.76,rad);
  gl_FragColor=vec4(c,1.);
}`;

const crystal=/*glsl*/`
varying vec3 normalEye,local,shade;
uniform float time;
void main(){
  vec3 n=normalize(normalEye);
  float band=.5+.5*cos(5.4*local.y+3.8*local.x+time*1.7);
  float glint=pow(max(0.,dot(n,normalize(vec3(.43,.18,1.)))),9.);
  vec3 color=shade*(.22+.53*band+.29*n.y);
  color+=vec3(.33,.6,.98)*glint;
  color+=vec3(.8,1.,1.)*pow(1.-max(.0,n.z),2.2);
  color+=shade*.18*pow(.5+.5*sin(34.*local.x+14.*local.y-time),4.);
  gl_FragColor=vec4(color,1.);
}`;

const vertex=/*glsl*/`
varying vec3 normalEye,local,shade;
void main(){
  mat4 transform=modelViewMatrix*instanceMatrix;
  normalEye=mat3(transform)*normal;
  shade=instanceColor;
  local=position;
  gl_Position=projectionMatrix*transform*vec4(position,1.);
}`;

function build(renderer:THREE.WebGLRenderer){
  const scene=new THREE.Scene(),camera=new THREE.OrthographicCamera(-.5,.5,.5,-.5,.01,20);
  camera.position.z=4;
  const time={value:0},cursor={value:new THREE.Vector2()},ratio={value:new THREE.Vector2(1,1)};
  const focus={value:new THREE.Vector2()};
  const sky=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    vertexShader:screenVertex,fragmentShader:galaxy,uniforms:{time,cursor,ratio,focus,radii:{value:new THREE.Vector3(...radii)}},depthTest:false,depthWrite:false,
  }));
  sky.frustumCulled=false;sky.renderOrder=-10;scene.add(sky);
  const gem=new THREE.IcosahedronGeometry(1,0);
  const stones=new THREE.InstancedMesh(gem,new THREE.ShaderMaterial({vertexShader:vertex,fragmentShader:crystal,uniforms:{time}}),36);
  stones.frustumCulled=false;
  const object=new THREE.Object3D();
  const color=new THREE.Color();
  const shell=new THREE.LineSegments(new THREE.EdgesGeometry(gem),new THREE.LineBasicMaterial({color:0xaadcff,transparent:true,opacity:.76}));
  shell.scale.setScalar(.089);
  scene.add(stones,shell);
  const arcs=new THREE.Group();scene.add(arcs);
  const trail=new THREE.ShaderMaterial({
    uniforms:{time},transparent:true,depthWrite:false,blending:THREE.AdditiveBlending,
    vertexShader:`varying vec2 coord;
      void main(){coord=uv;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}`,
    fragmentShader:`varying vec2 coord;
      uniform float time;
      void main(){
        float pulse=pow(.5+.5*cos(12.566*coord.x-time*4.),12.);
        gl_FragColor=vec4(mix(vec3(1.,.59,.21),vec3(1.),pulse),.63+.32*pulse);
      }`,
  });
  const at=(n:FileNode)=>new THREE.Vector3(n.x-.5,.5-n.y,-.052);
  let last="";
  function bridges(props:Props){
    const key=props.nodes.map(n=>n.id).join(",")+"/"+props.selected+"/"+props.pin;
    if(last===key)return;
    last=key;
    arcs.children.forEach(child=>(child as THREE.Mesh).geometry.dispose());arcs.clear();
    for(const {a,b,x,y} of fileLinks(props.nodes,props.selected,props.pin)){
      const bend=new THREE.Vector3(x-.5,.5-y,-.15);
      const curve=new THREE.QuadraticBezierCurve3(at(a),bend,at(b));
      arcs.add(new THREE.Mesh(new THREE.TubeGeometry(curve,48,.0024,6),trail));
    }
  }
  return {
    resize(w:number,h:number){
      const x=w/Math.min(w,h),y=h/Math.min(w,h);
      camera.left=-x/2;camera.right=x/2;camera.top=y/2;camera.bottom=-y/2;camera.updateProjectionMatrix();
      ratio.value.set(x,y);
    },
    draw(props:Props,dt:number,mouse:THREE.Vector2){
      bridges(props);
      const t=time.value+=dt;
      cursor.value.copy(mouse);
      const center=props.nodes.find(n=>n.id===props.selected);
      if(center)focus.value.set(center.x-.5,.5-center.y);
      shell.rotation.set(-t*.2+mouse.y*.4,t*.12,.58);
      object.rotation.set(t*.22+mouse.y*.47,-t*.26+mouse.x*.5,.52);
      object.scale.set(.059,.081,.069);object.position.set(0,0,.06);object.updateMatrix();
      stones.setMatrixAt(0,object.matrix);stones.setColorAt(0,color.setRGB(.4,.87,1));
      stones.count=props.nodes.length+1;
      props.nodes.forEach((p,i)=>{
        const selected=p.id===props.selected;
        const emphasized=selected||p.id===props.hover||p.id===props.pin;
        const size=(.022+.015*p.scale)*(emphasized?1.25:1);
        object.rotation.set(t*.33+i,t*.29+p.id,t*.14+p.x);
        object.scale.setScalar(size);object.position.set(p.x-.5,.5-p.y,.1);
        object.updateMatrix();stones.setMatrixAt(i+1,object.matrix);
        color.set(p.id===props.pin?"#ffd576":ink[p.origin]).convertLinearToSRGB().multiplyScalar(emphasized?1.38:1);
        stones.setColorAt(i+1,color);
      });
      stones.instanceMatrix.needsUpdate=true;
      if(stones.instanceColor)stones.instanceColor.needsUpdate=true;
      renderer.render(scene,camera);
    },
    dispose(){if(!arcs.children.length)trail.dispose();release(scene);},
  };
}

export default function FileSky(props:Props){
  const ref=useSceneSurface(props,build);
  return <canvas className="fa-sky" aria-hidden="true" ref={ref}/>;
}
