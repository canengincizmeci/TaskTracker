import { useSceneSurface } from "./engine/sceneSurface";
import * as THREE from "three";
import type {WindowSignal} from "../../components/discussionSignal";
import {globeVertex,globeFragment,coronaVertex,coronaFragment,ringVertex,ringFragment} from "./engine/mapShaders";

type Props={points:WindowSignal[];picked:Set<number>;brush:number[];selected:number;pauseX:number;paused:boolean;onFail:()=>void};

// Sample a cubic signal between consecutive speakers. The main filament
// passes through the projected centre of each world, as do its echoes.
const skyFragment=/* glsl */`
varying vec2 v;
uniform float time,ratio,total,pauseX;
uniform vec2 focus;
uniform vec3 light;
uniform vec3 color[14];
uniform vec2 stop[14];
float hash(vec2 p) {
  vec3 a=fract(vec3(p.xyx)*vec3(.1031,.113,.127));
  a+=dot(a,a.yzx+31.42);
  return fract((a.x+a.y)*a.z);
}
float sky(vec2 p) {
  vec2 f=fract(p),i=floor(p);
  f=f*f*(3.-2.*f);
  return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+1.),f.x),f.y);
}
float waves(vec2 p){
  float a=.5,f=0.;
  for(int i=0;i<5;i++){
    f+=a*sky(p);
    p=mat2(1.7,-1.1,1.1,1.7)*p+7.1;
    a*=.49;
  }
  return f;
}
float stars(vec2 p){
  vec2 q=fract(p)-.5,k=floor(p);
  q+=vec2(hash(k-1.),hash(k+1.))*.7-.35;
  float s=hash(k);
  float burst=exp(-abs(q.x*q.y)*470.)*max(.3-length(q),0.);
  return pow(s,11.)*(exp(-length(q)*30.)*2.+burst)*(.78+.22*sin(time*1.2+s*295.));
}
void main(){
  vec2 p=vec2(v.x*ratio,v.y);
  float haze=waves(p*vec2(1.7,2.8)+time*.01);
  float veil=waves(vec2(p.x*3.,p.y*4.+haze*2.))-0.33;
  vec3 c=vec3(.025,.043,.090)+mix(vec3(.18,.13,.47),light*.22,haze)*max(veil,0.)*.82;
  c+=vec3(.81,.84,1.)*(stars(p*38.+.01*time)*.7+stars(p*83.)*.34);
  float t=v.x*total-.5;
  int left=int(clamp(floor(t),0.,total-1.));
  int right=min(left+1,int(total-1.));
  float f=clamp(t-float(left),0.,1.);
  float sweep=f*f*(3.-2.*f);
  float mid=mix(stop[left].x,stop[right].x,sweep);
  float dy=(stop[right].x-stop[left].x)*6.*f*(1.-f)*total/ratio;
  float radius=sqrt(1.+dy*dy);
  float dist=(v.y-mid)/radius;
  float angle=t*4.1-time*1.05;
  float envelope=sin(3.14159*f)*.027;
  vec3 tint=mix(color[left],color[right],sweep);
  tint=mix(tint,vec3(.84,1.,.39),mix(stop[left].y,stop[right].y,sweep)*.54);
  float echoes=0.;
  for(int i=0;i<6;i++){
    float band=float(i);
    float d=dist-envelope*sin(angle+band*1.15)*(1.+.18*band)/radius;
    echoes+=exp(-abs(d)*520.)*(.5+.5*cos(2.*angle+band*.86));
  }
  float signal=pow(fract(t-time*.47),14.);
  float core=exp(-abs(dist)*285.);
  float strength=.57+.36*exp(-abs(v.x-focus.x)*6.);
  c+=tint*strength*(echoes*.33+core+.44*exp(-abs(dist)*38.));
  c+=vec3(1.,.92,.86)*signal*(core+.78*exp(-abs(dist)*60.));
  // Polar curtains change hue with the selected speaker.
  float curve=.16*cos(v.x*5.+.2*time)+.26*haze;
  float aurora=waves(vec2(p.x*12.+.24*sin(v.y*10.+haze),.4*v.y+.08*time));
  c+=mix(light,vec3(.65,.22,1.),aurora)*(.055+.86*pow(aurora,3.))*exp(-abs(v.y-.7-curve)*5.1);
  vec2 axis=(v-focus)*vec2(ratio,1.);
  c+=light*(.21*exp(-length(axis)*6.)+.12*exp(-abs(axis.x)*35.));
  if(pauseX>0.){
    // Paired light fronts enclose the longest quiet interval in this view.
    float distanceX=abs(v.x-pauseX)*ratio;
    float contour=.009+.014*abs(v.y-.5)+.004*sin(time+v.y*8.);
    float trail=pow(fract(v.y*2.5-time*.21),6.);
    c+=vec3(1.,.61,.28)*(.15*exp(-distanceX*24.)+(.32+trail)*exp(-abs(distanceX-contour)*560.));
  }
  c*=1.-smoothstep(.3,.55,abs(v.y-.5))*.46;
  gl_FragColor=vec4(c,1.);
}`;

const rgb=(value:string)=>new THREE.Color(value).convertLinearToSRGB();
function stage(renderer:THREE.WebGLRenderer){
  const scene=new THREE.Scene();
  const camera=new THREE.OrthographicCamera(0,1,1,0,.1,1800);
  camera.position.z=900;
  const time={value:0},ratio={value:1},total={value:1},pauseX={value:-1};
  const focus={value:new THREE.Vector2(.5,.5)},light={value:rgb("#71d9ff")};
  const color={value:Array.from({length:14},()=>new THREE.Color())};
  const stop={value:Array.from({length:14},()=>new THREE.Vector2())};
  const backdrop=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    uniforms:{time,ratio,total,focus,light,color,stop,pauseX},depthWrite:false,depthTest:false,
    vertexShader:`varying vec2 v;void main(){v=uv;gl_Position=vec4(position.xy,0.,1.);}`,
    fragmentShader:skyFragment,
  }));
  backdrop.frustumCulled=false;
  backdrop.renderOrder=-2;
  scene.add(backdrop);
  const core=new THREE.SphereGeometry(1,54,30);
  const halo=new THREE.PlaneGeometry(4.35,4.35);
  const orbit=new THREE.RingGeometry(1.19,2.08,106,1);
  const bodies=Array.from({length:14},()=>{
    const uniforms={time,kind:{value:0},tint:{value:new THREE.Color()},strength:{value:0}};
    const world=new THREE.Mesh(core,new THREE.ShaderMaterial({
      uniforms,vertexShader:globeVertex,fragmentShader:globeFragment,
    }));
    const glow=new THREE.Mesh(halo,new THREE.ShaderMaterial({
      uniforms,vertexShader:coronaVertex,fragmentShader:coronaFragment,
      transparent:true,depthWrite:false,blending:THREE.AdditiveBlending,
    }));
    const ring=new THREE.Mesh(orbit,new THREE.ShaderMaterial({
      uniforms,vertexShader:ringVertex,fragmentShader:ringFragment,side:THREE.DoubleSide,
      transparent:true,depthWrite:false,
    }));
    ring.rotation.order="ZXY";
    const group=new THREE.Group();
    group.add(world,glow,ring);
    scene.add(group);
    return {group,world,ring,glow,uniforms,id:0};
  });
  let w=0,h=0;
  return {
    resize(width:number,height:number) {
      w=width;h=height;
      ratio.value=w/h;camera.right=w;camera.top=h;camera.updateProjectionMatrix();
    },
    draw({points,selected,brush,picked,pauseX:xGap}:Props,dt:number){
      if(!w||!h||!points.length)return;
      time.value+=dt;
      pauseX.value=xGap;
      total.value=points.length;
      const rate=dt?1-Math.exp(-dt*16):1;
      bodies.forEach(({group,world,ring,uniforms,id},i)=>{
        const point=points[i];
        group.visible=!!point;
        if(!point)return;
        const {message,x,y,hue}=point;
        const active=selected===message.id;
        const marked=picked.has(message.id)||brush.includes(message.id);
        const tint=color.value[i].set(hue).convertLinearToSRGB();
        const height=1-y;
        stop.value[i].set(height,Number(marked));
        if(active){
          focus.value.set(x,height);
          light.value.lerp(tint,rate);
        }
        const size=Math.min(27,h*.094,w*.303/points.length)*(active?1.16:marked?1:.84);
        if(message.id!==id){
          bodies[i].id=message.id;
          group.scale.setScalar(size*.7);
        }
        group.scale.setScalar(group.scale.x+(size-group.scale.x)*rate);
        group.position.set(w*x,h*height,0);
        uniforms.tint.value.copy(tint);
        uniforms.kind.value=(message.senderUserId+message.id)%6;
        uniforms.strength.value=active?1.16:.39;
        ring.visible=active||!!point.fileCount||marked;
        ring.rotation.set(1.25,0,(i%2===0?-.3:.26)+.1*Math.sin(time.value*.6+i));
        world.rotation.set(.18,message.id+time.value*.145,-.27);
      });
      renderer.render(scene,camera);
    },
    dispose(){
      for(const b of bodies){b.world.material.dispose();b.glow.material.dispose();b.ring.material.dispose();}
      core.dispose();halo.dispose();orbit.dispose();backdrop.material.dispose();backdrop.geometry.dispose();
    },
  };
}

export default function SignalSky(props:Props){
  const canvas=useSceneSurface(props,stage);
  return <canvas className="sm-gl" aria-hidden="true" ref={canvas}/>;
}
