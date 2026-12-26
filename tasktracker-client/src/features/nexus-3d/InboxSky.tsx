import * as THREE from "three";
import {release,screenVertex,starNoise,useSceneSurface} from "./engine/sceneSurface";
import type { Beacon } from "./engine/inbox";

type Props={beacons:Beacon[];active:number;paused:boolean;onFail:()=>void};
const cosmos=/*glsl*/`
varying vec2 point;
uniform float time,focus,ratio;
uniform vec2 pointer;
uniform vec4 positions[9];
uniform vec3 shades[9];
${starNoise}
void main(){
  vec2 q=(point-.5)*vec2(ratio,1.);
  vec2 p=q+pointer*.047;
  float n=mist(p*vec2(1.9,3.1)+vec2(time*.035,-time*.013));
  float cloud=mist(p*vec2(5.,9.)+n*2.+time*.02);
  float belt=exp(-abs(q.y-.24*n+.09*sin(q.x*2.+time*.1))*4.);
  vec3 tint=mix(vec3(.07,.45,.78),vec3(.53,.16,.89),.5+.46*sin(p.x*1.63+n*2.));
  vec3 color=vec3(.017,.034,.079)+(.35+.65*belt)*tint*(n*n*.57+.28*cloud*cloud);
  color+=vec3(.73,.85,1.)*(stars(p*18.,time)+.6*stars(p*34.,time));
  float horizon=point.y-.36;
  if(horizon<0.){
    vec2 floorUV=vec2(q.x*4.6,2.)/(.18-horizon);
    vec2 grid=abs(fract(floorUV)-.5);
    float g=exp(-min(grid.x,grid.y)*40.);
    color*=.58;
    color+=vec3(.108,.23,.31)*g*smoothstep(0.,.2,-horizon);
  }
  for(int i=0;i<9;i++){
    vec4 s=positions[i];
    if(s.w<0.)break;
    vec2 d=(point-s.xy)*vec2(ratio,1.);
    float pick=1.-smoothstep(.1,1.,abs(focus-float(i)));
    float dist=length(d);
    vec3 hue=shades[i];
    float vertical=exp(-abs(d.x)*115.)*.46+exp(-abs(d.x)*33.)*.18;
    float scar=exp(-abs(d.y)*190.-abs(d.x)*9.);
    float cone=smoothstep(-.48,-.21,d.y)*(1.-smoothstep(.0,.3,d.y));
    color+=hue*cone*vertical*(.44+pick);
    color+=hue*(.34+pick*.45)*exp(-dist*7.)*(.65+s.w*.35);
    color+=hue*scar*(.21+.74*pick);
    float lev=length(vec2(d.x,(point.y-.233)*4.))/s.z;
    color+=hue*(exp(-abs(lev-.95)*16.)+.3*exp(-lev))* (.44+pick*.5);
    if(pick>.0){
      float ray=pow(noise(vec2(d.x*97.,time*.33)),4.);
      color+=hue*pick*ray*cone*exp(-abs(d.x)*9.);
      color+=hue*pick*exp(-abs(dist-s.z*1.43-.007*sin(time*2.))*340.)*.63;
    }
  }
  gl_FragColor=vec4(color,1.);
}`;
const facet=/*glsl*/`
varying vec3 v,n;
uniform vec3 hue;
uniform float time,selected,hot;
void main(){
  vec3 N=normalize(n);
  float light=.22+.71*max(dot(N,normalize(vec3(-.46,.7,.72))),0.);
  float edge=1.-abs(N.z);
  float prism=.5+.5*sin(10.*v.y+v.x*9.+N.x*5.-time*1.7);
  float seam=exp(-abs(v.y-.12*sin(time*.7))*30.);
  float spark=pow(max(dot(N,normalize(vec3(.6,.4,.51))),0.),14.);
  vec3 col=hue*(light+.33*prism+.49*edge+.27*selected);
  col+=vec3(.82,.98,1.)*(seam*.8+.72*spark+pow(prism,5.)*.35);
  col=mix(vec3(.17,.22,.29),col,.34+.55*hot+.11*selected);
  gl_FragColor=vec4(col,1.);
}`;

function build(renderer:THREE.WebGLRenderer){
  const scene=new THREE.Scene(),camera=new THREE.OrthographicCamera(-1,1,1,-1,.1,1500);
  camera.position.z=650;
  const time={value:0},focus={value:0},pointer={value:new THREE.Vector2()},ratio={value:1};
  const positions={value:Array.from({length:9},()=>new THREE.Vector4())};
  const shades={value:Array.from({length:9},()=>new THREE.Color())};
  const field=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    vertexShader:screenVertex,fragmentShader:cosmos,uniforms:{time,focus,pointer,ratio,positions,shades},
    depthTest:false,depthWrite:false,
  }));
  field.frustumCulled=false;field.renderOrder=-1;scene.add(field);
  const crystal=new THREE.OctahedronGeometry(1),band=new THREE.TorusGeometry(1,.012,4,80);
  const towers=shades.value.map(hue=>{
    const group=new THREE.Group();scene.add(group);
    const selected={value:0},hot={value:0};
    const gem=new THREE.Mesh(crystal,new THREE.ShaderMaterial({
      uniforms:{hue:{value:hue},time,selected,hot},
      vertexShader:`varying vec3 v,n;
      void main(){v=position;n=normalMatrix*normal;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}`,
      fragmentShader:facet,
    }));
    gem.scale.set(.76,1.27,.76);group.add(gem);
    const orbit=new THREE.MeshBasicMaterial({transparent:true,opacity:.77,depthWrite:false,blending:THREE.AdditiveBlending});
    const rings=Array.from({length:6},(_,j)=>{
      const ring=new THREE.Mesh(band,orbit);
      ring.scale.setScalar(1.14-.028*j);ring.rotation.x=1.32;group.add(ring);return ring;
    });
    return {group,selected,hot,gem,orbit,rings};
  });
  let width=1,height=1;
  return {
    resize(w:number,h:number){
      width=w;height=h;ratio.value=w/h;
      camera.left=-w/2;camera.right=w/2;camera.top=h/2;camera.bottom=-h/2;
      camera.updateProjectionMatrix();
    },
    draw({beacons,active}:Props,dt:number,mouse:THREE.Vector2){
      time.value+=dt;pointer.value.copy(mouse);
      const blend=dt?1-Math.exp(-dt*12):1;
      focus.value+=(active-focus.value)*blend;
      towers.forEach(({group,gem,orbit,rings,selected,hot},i)=>{
        const b=beacons[i];
        group.visible=!!b;
        if(!b){positions.value[i].w=-1;return;}
        selected.value+=(Number(active===i)-selected.value)*blend;
        hot.value=Number(b.unread);
        const y=(.5-b.y)*height+2.5*Math.sin(time.value*1.44+i);
        const scale=b.size*(1+.086*selected.value);
        positions.value[i].set(b.x,y/height+.5,scale/height,hot.value);
        shades.value[i].set(b.tint).convertLinearToSRGB();
        group.position.set((b.x-.5)*width,y,0);group.scale.setScalar(scale);
        group.rotation.z=.08*Math.sin(time.value*.68+i);
        gem.rotation.y=i*1.4+time.value*.56+mouse.x*.67;
        gem.rotation.x=.14+mouse.y*.4;
        orbit.color.set(b.tint);orbit.opacity=.29+.32*hot.value+.36*selected.value;
        rings.forEach((ring,j)=>{
          ring.visible=j<b.layers;
          ring.position.y=(j-(b.layers-1)/2)*.205;
          ring.rotation.y=.24*Math.sin(i+time.value*.87+.25*j);
        });
      });
      renderer.render(scene,camera);
    },
    dispose(){release(scene);},
  };
}

export default function InboxSky(props:Props){
  const ref=useSceneSurface(props,build);
  return <canvas className="isw-sky" ref={ref} aria-hidden="true"/>;
}
