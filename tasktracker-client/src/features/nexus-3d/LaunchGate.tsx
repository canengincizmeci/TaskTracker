import * as THREE from "three";
import { release,screenVertex,starNoise,useSceneSurface } from "./engine/sceneSurface";
import {spoke,type Sector} from "./engine/launch";

type Props={paused:boolean;onFail:()=>void;parts:(Sector & {proposed:boolean})[];links:number[];fraction:number};
const fragment=/*glsl*/`
varying vec2 point;
uniform vec2 shape,gaze;
uniform float time,charge,burst;
${starNoise}
void main(){
  vec2 q=(point-.5)*shape;
  float r=max(.0001,length(q)),a=atan(q.y,q.x);
  vec2 u=q/r;
  float t=time*.09;
  vec2 space=q+.026*gaze+.01*u/r;
  float haze=mist(space*3.8+t*.23);
  float lace=mist(space*vec2(7.,10.)+2.1*haze+t*.15);
  vec3 hot=mix(vec3(.07,.72,1.),vec3(.56,1.,.21),charge);
  vec3 cool=mix(vec3(.68,.26,1.),vec3(.04,.94,.92),charge);
  vec3 c=vec3(.017,.026,.068)+(.08+.33*lace)*mix(cool,hot,smoothstep(-.4,.42,q.x))*haze*haze;
  c+=vec3(.6,.84,1.)*(stars(space*25.,time)+.8*stars(space*68.+1.,time)+.4*stars(space*140.,time));
  float hole=.184+.015*charge;
  float d=r-hole;
  vec2 p=vec2(cos(a+t*1.61-r*4.),sin(a+t*1.61-r*4.));
  float gas=mist(4.7*p+r*8.-t);
  float flames=mist((p*(7.+r*3.)+.95*gas)*2.3+vec2(24.*r,t));
  float rays=pow(noise(u*86.+t),3.)+pow(noise(u*248.-t),6.);
  vec3 tint=mix(hot,cool,.5+.47*sin(a*2.+gas*2.+t*3.));
  c+=tint*exp(-abs(r-.39)*11.)*(.14+.7*lace)*(.7+.9*rays);
  c*=smoothstep(hole-.04,hole+.02,r);
  c+=vec3(.023,.044,.091)+tint*.024;
  c+=tint*(gas*.55+flames*.9)*exp(-abs(d)*23.);
  c+=tint*pow(flames*1.5,3.)*exp(-abs(d-.015)*30.)*.6;
  c+=tint*rays*exp(-abs(d)*9.)*smoothstep(.0,.055,d)*(.85+3.5*burst);
  c+=(.48+.6*tint)*exp(-abs(d+.002-.006*flames)*300.);
  float cut=abs(d-.033*gas-.012*flames);
  c+=tint*.7*exp(-cut*240.);
  float pulse=abs(r-.235-mod(time*.05,.044));
  c+=tint*exp(-pulse*510.)*.27;
  c+=tint*exp(-abs(q.y)*198.-abs(d)*7.)*.8;
  c+=vec3(.67,.91,1.)*exp(-abs(d-.21*(1.-burst))*81.)*burst;
  c*=1.-.47*smoothstep(.39,.88,r);
  gl_FragColor=vec4(c,1.);
}`;

// Each gate is a thick beveled slice. A second, inset band divides it into
// independently addressable latches for the real assignment roster.
function plate(inner:number,outer:number,span:number){
  const s=new THREE.Shape();
  s.absarc(0,0,outer,-span/2,span/2,false);
  s.absarc(0,0,inner,span/2,-span/2,true);
  s.closePath();
  const geo=new THREE.ExtrudeGeometry(s,{depth:.022,curveSegments:40,bevelSegments:2,bevelThickness:.005,bevelSize:.004});
  geo.rotateZ(Math.PI/2);
  return geo;
}
const sectorVertex=/*glsl*/`
varying vec3 v;
varying vec3 n;
void main(){
  v=position;
  n=normalMatrix*normal;
  gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);
}`;
const sectorFragment=/*glsl*/`
varying vec3 v,n;
uniform float time,span,marked,chosen,size,proposed;
uniform vec2 gaze;
uniform vec3 latches[24];
void main(){
  float r=length(v.xy),a=atan(v.x,v.y);
  float x=clamp(a/span+.5,0.,.9999)*size;
  float split=smoothstep(.014,.039,min(fract(x),1.-fract(x)));
  vec3 tint=mix(latches[int(floor(x))],vec3(1.,.64,.16),proposed);
  float edge=max(abs(n.x),abs(n.y));
  float glint=pow(max(0.,dot(normalize(n),normalize(vec3(-.5+gaze.x,.65+gaze.y,.41)))),4.);
  float arc=pow(.5+.5*sin(a*12.+time*1.4),3.);
  float metal=.18+.16*sin(25.*r+time*.2+gaze.x)+.032*sin(2250.*r);
  vec3 c=vec3(.27,.44,.62)*metal+tint*(.09+.19*chosen);
  c+=tint*(.065+.14*chosen)*arc;
  c+=vec3(.22,.35,.59)*edge+.55*glint;
  float band=smoothstep(.293,.298,r)*(1.-smoothstep(.317,.321,r));
  float wire=exp(-abs(r-.398)*500.)+.45*exp(-abs(r-.334)*850.);
  float tiles=smoothstep(.65,.7,fract(a*45.))*smoothstep(.366,.37,r)*(1.-smoothstep(.379,.383,r));
  float energy=split*band*(.54+.46*arc)+wire*(1.+chosen)+.3*tiles;
  c+=mix(tint,vec3(1.),.24*arc)*(energy+.14*marked);
  c+=vec3(.72,.92,1.)*exp(-abs(r-.299)*490.)*split;
  float forecast=pow(.5+.5*cos(26.*a-2.*time),3.);
  c+=vec3(1.,.56,.09)*proposed*(.18+.2*forecast+exp(-abs(r-.385)*710.));
  gl_FragColor=vec4(c,1.);
}`;

// Luminous conduits run inside the rim, clear of the count in the middle.
// Each foot terminates at a different assignment of the traced person.
function conduits(parts:number,links:number[],time:{value:number}){
  const group=new THREE.Group();
  const stroke=new THREE.ShaderMaterial({
    uniforms:{time},transparent:true,blending:THREE.AdditiveBlending,depthWrite:false,
    vertexShader:`
      varying vec2 line;
      void main(){line=uv;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}
    `,
    fragmentShader:`
      varying vec2 line;
      uniform float time;
      void main(){
        float pulse=pow(.5+.5*cos(line.x*12.566-time*4.),9.);
        float core=pow(abs(sin(6.283*line.y)),8.);
        gl_FragColor=vec4(mix(vec3(.1,.82,1.),vec3(1.),pulse),.41+.55*core+.25*pulse);
      }
    `,
  });
  const polar=(a:number,r:number)=>new THREE.Vector3(Math.sin(a)*r,Math.cos(a)*r,.12);
  for(let i=0;i<Math.max(1,links.length-1);i++){
    const from=spoke(links[i],parts),to=spoke(links[i+1]??links[i],parts);
    const delta=to-from>Math.PI?to-from-Math.PI*2:to-from;
    const path=[polar(from,.319),polar(from,.278)];
    if(links.length===1)path.push(polar(from,.206));
    else{
      for(let k=0;k<=32;k++)path.push(polar(from+delta*k/32,.254+.006*Math.sin(k*Math.PI/32)));
      path.push(polar(to,.278),polar(to,.319));
    }
    const center=new THREE.CatmullRomCurve3(path);
    group.add(new THREE.Mesh(new THREE.TubeGeometry(center,84,.0047,8),stroke));
  }
  return group;
}

function build(renderer:THREE.WebGLRenderer){
  const scene=new THREE.Scene(),camera=new THREE.OrthographicCamera(-.5,.5,.5,-.5,.01,10);
  camera.position.z=3;
  const time={value:0},gaze={value:new THREE.Vector2()},shape={value:new THREE.Vector2(1,1)};
  const charge={value:0},burst={value:0};
  const space=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    uniforms:{time,gaze,shape,charge,burst},vertexShader:screenVertex,fragmentShader:fragment,depthWrite:false,depthTest:false,
  }));
  space.frustumCulled=false;space.renderOrder=-10;scene.add(space);
  const spindle=new THREE.Group();
  const teeth=new THREE.InstancedMesh(new THREE.BoxGeometry(.002,.024,.007),new THREE.MeshBasicMaterial({color:0xaaddff,transparent:true,opacity:.64}),180);
  const helper=new THREE.Object3D();
  for(let i=0;i<180;i++){
    const a=i*Math.PI/90;
    helper.position.set(Math.sin(a)*.43,Math.cos(a)*.43,0);
    helper.rotation.z=-a;helper.scale.y=i%5?.29:1;helper.updateMatrix();teeth.setMatrixAt(i,helper.matrix);
  }
  spindle.add(teeth);
  for(const r of [.237,.27,.414,.446,.459]){
    const ring=new THREE.Mesh(new THREE.RingGeometry(r-.00085,r+.00085,224),new THREE.MeshBasicMaterial({
      color:r<.3?0x8bdfff:0x739fd5,transparent:true,opacity:r===.459?.25:.49,
    }));
    spindle.add(ring);
  }
  const blades=new THREE.Group();scene.add(spindle,blades);
  const green=new THREE.Color("#c5ff65").convertLinearToSRGB();
  let last=-1;
  let linkKey="",linksGroup:THREE.Group|undefined;
  function construct(n:number){
    release(blades);blades.clear();
    const span=2*Math.PI/n-.049,geo=plate(.292,.4,span);
    for(let i=0;i<n;i++){
      const uniforms={time,gaze,span:{value:span},chosen:{value:0},marked:{value:0},size:{value:1},proposed:{value:0},
        latches:{value:Array.from({length:24},()=>new THREE.Color())}};
      const node=new THREE.Mesh(geo,new THREE.ShaderMaterial({uniforms,vertexShader:sectorVertex,fragmentShader:sectorFragment}));
      blades.add(node);
    }
  }
  return {
    resize(w:number,h:number){
      const aspect=w/Math.min(w,h),height=h/Math.min(w,h);
      shape.value.set(aspect,height);
      camera.left=-aspect/2;camera.right=aspect/2;camera.top=height/2;camera.bottom=-height/2;camera.updateProjectionMatrix();
    },
    draw({parts,links,fraction}:Props,dt:number,mouse:THREE.Vector2){
      if(blades.children.length!==parts.length)construct(parts.length);
      const signature=parts.length+"/"+links.join();
      if(signature!==linkKey){
        if(linksGroup){scene.remove(linksGroup);release(linksGroup);}
        linksGroup=links.length?conduits(parts.length,links,time):undefined;
        if(linksGroup)scene.add(linksGroup);
        linkKey=signature;
      }
      const blend=!dt||last<0?1:1-Math.exp(-dt*9);
      time.value+=dt;
      gaze.value.copy(mouse);
      if(fraction>last && last>=0 && dt)burst.value=fraction===1?1:.56;
      last=fraction;
      burst.value=dt?Math.max(0,burst.value-dt*.72):0;
      charge.value+=(fraction-charge.value)*blend;
      spindle.rotation.z=time.value*.037;
      blades.children.forEach((child,i)=>{
        const part=parts[i],mesh=child as THREE.Mesh<THREE.BufferGeometry,THREE.ShaderMaterial>;
        const u=mesh.material.uniforms;
        u.size.value=Math.min(24,part.colors.length);
        u.chosen.value+=(Number(part.active)-u.chosen.value)*blend;
        u.proposed.value+=(Number(part.proposed)-u.proposed.value)*blend;
        u.marked.value+=(Number(part.set.every(Boolean))-u.marked.value)*blend;
        for(let j=0;j<u.size.value;j++){
          const from=Math.floor(j*part.colors.length/u.size.value);
          const end=Math.floor((j+1)*part.colors.length/u.size.value);
          let pos=from;
          while(pos<end && part.set[pos])pos++;
          const light=u.latches.value[j] as THREE.Color;
          if(pos===end)light.copy(green);
          else light.set(part.colors[pos]).convertLinearToSRGB();
        }
        const angle=spoke(i,parts.length),lift=u.chosen.value*.012-u.marked.value*.015;
        mesh.rotation.z=-angle;
        mesh.position.set(Math.sin(angle)*lift,Math.cos(angle)*lift,.03+u.chosen.value*.06);
      });
      renderer.render(scene,camera);
    },
    dispose(){release(scene);},
  };
}

export default function LaunchGate(props:Props){
  const ref=useSceneSurface(props,build);
  return <canvas className="lc-surface" ref={ref} aria-hidden="true"/>;
}
