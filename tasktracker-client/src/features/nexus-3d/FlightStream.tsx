import * as THREE from "three";
import {release,screenVertex,starNoise,useSceneSurface} from "./engine/sceneSurface";
import type {FlightArc,FlightPoint} from "./engine/flight";

type Props={
  points:FlightPoint[]; arcs:FlightArc[]; selected:number; anchor:number;
  paused:boolean; onFail:()=>void; clock:boolean;
};

const field=/*glsl*/`
varying vec2 point;
uniform vec2 resolution, gaze, interval, head;
uniform float time;
${starNoise}
void main(){
  vec2 uv=vec2(point.x,1.-point.y);
  vec2 ratio=resolution/resolution.y;
  vec2 q=(uv-.5)*ratio;
  vec2 space=q+gaze*.05;
  float x=space.x, y=space.y;
  float tide=.19*sin(x*2.2+.19*time)+.09*sin(x*3.9+.28*time);
  float dust=mist(space*vec2(1.38,2.4)+time*.037);
  float lace=mist(space*vec2(3.2,6.5)+dust*2.-time*.08);
  float streaks=noise(vec2(x*80.+time*.42+sin(y*1.9+x*.6)*7.,y*1.9));
  float d=y-tide+dust*.48-.28;
  vec3 aurora=mix(vec3(.34,.14,.92),vec3(.03,.76,.98),.5+.47*sin(x*1.1+time*.12+lace));
  vec3 c=vec3(.014,.03,.08)+aurora*(.04+.38*exp(-abs(d)*4.))*(lace+dust*.35+streaks*.4);
  c+=aurora*(.012+.31*streaks*streaks)*exp(-abs(d-.12*lace)*5.8)*lace;
  c+=vec3(.74,.91,1.)*(stars(space*21.,time)+.68*stars(space*44.+2.,time));
  vec2 px=uv*resolution;
  float xGrid=abs(fract(px.x/44.)-.5);
  c+=vec3(.048,.07,.11)*step(xGrid,.012)*(.26+.73*step(.6,fract(px.y/7.)));
  if(interval.x>=0.){
    float region=step(interval.x,uv.x)*step(uv.x,interval.y);
    c*=.68+.32*region;
    c+=region*vec3(.045,.09,.052);
  }
  vec2 center=(uv-head)*ratio;
  float r=length(center);
  c+=vec3(.42,.91,1.)*(.5*exp(-abs(center.x)*42.)+.51*exp(-r*8.));
  c+=vec3(.42,.93,1.)*(.33*exp(-abs(center.x)*177.)+.22*exp(-abs(r-.155)*220.));
  c*=.67+.33*smoothstep(.0,.25,min(uv.y,1.-uv.y));
  gl_FragColor=vec4(c,1.);
}`;

// GPU-displaced filaments share an interpolated centerline at each event.
// Negative lanes describe the review arcs, each with its own moving signal.
const filament=/*glsl*/`
attribute vec3 pigment, wave;
attribute float elapsedX;
uniform float spacing;
uniform vec2 resolution, gaze, interval;
uniform float time,playhead;
varying vec4 light;
void main(){
  float lane=wave.x, u=wave.y, s=wave.z;
  vec3 p=position;
  p.x=mix(p.x,elapsedX,spacing);
  float a=time*.75+lane*.29+p.x*16.+1.56*sin(p.x*22.-time*.44);
  float amp=(.19+.81*pow(sin(3.1415926*u),2.));
  float beat=.52+.48*sin(6.2831853*s-1.52*time+lane*.27);
  float shine=pow(beat,26.);
  float dim=interval.x<0.?1.:.38+.62*step(interval.x,p.x)*step(p.x,interval.y);
  float beam=exp(-abs(p.x-playhead)*18.);
  if(lane>=0.){
    float radius=.032+.124*lane/30.;
    p.z=radius*amp*cos(a);
    p.y+=radius*amp*sin(a)+.018*sin(a*1.8+1.9*s)*amp;
    p.xy+=p.z*vec2(gaze.x*resolution.y/resolution.x,-gaze.y)*.48;
    float size=1.0-lane/31.;
    float power=.16+.49*size*size+.43*shine+.5*beam;
    light=vec4(mix(pigment,vec3(1.),.56*shine),power*dim*(.78+p.z));
  } else {
    float bead=pow(.5+.5*cos(6.2831853*u-time*2.6),48.);
    p.y+=lane*.0045*sin(3.1415926*u);
    light=vec4(mix(pigment,vec3(1.),.43+.57*bead),(.22+.55*bead+.34*beam)*dim);
  }
  gl_Position=vec4(p.x*2.-1.,1.-2.*p.y,p.z,1.);
}`;
const glow=/*glsl*/`
varying vec4 light;
void main(){ gl_FragColor=light; }`;
const orbVertex=/*glsl*/`
attribute vec3 pigment;
attribute float elapsedX;
uniform float spacing;
uniform float selected,anchor,pixelSize,density;
varying vec3 tint;
varying float hot,pinned;
void main(){
  hot=1.-step(.25,abs(position.z-selected));
  pinned=1.-step(.25,abs(position.z-anchor));
  tint=pigment;
  gl_Position=vec4(mix(position.x,elapsedX,spacing)*2.-1.,1.-2.*position.y,0.,1.);
  gl_PointSize=pixelSize*mix(density,66.,max(hot,pinned));
}`;
const orbFragment=/*glsl*/`
varying vec3 tint;
varying float hot,pinned;
uniform float time;
void main(){
  vec2 uv=gl_PointCoord-.5;
  float r=length(uv);
  if(r>.5)discard;
  float glass=1.-smoothstep(.121,.145,r);
  float edge=1.-smoothstep(.153,.18,r);
  vec3 color=mix(tint,vec3(.75,1.,.36),pinned);
  vec3 sheen=mix(color*.27,color*1.22,1.-smoothstep(.0,.23,length(uv+vec2(.041,.057))));
  sheen+=.8*exp(-length(uv+vec2(.046,.06))*45.)+.37*smoothstep(.084,.14,r);
  float flare=max(hot,pinned);
  float ring=exp(-abs(r-.266)*154.)+.47*exp(-abs(r-.32-.044*sin(time*3.))*234.);
  vec3 c=mix(color,sheen,glass)+flare*ring*vec3(.92,1.,1.);
  gl_FragColor=vec4(c,max(glass,max((1.-edge)*(exp(-r*7.)+.92*ring*flare),edge*.99)));
}`;

function build(renderer:THREE.WebGLRenderer){
  const scene=new THREE.Scene(),camera=new THREE.Camera();
  const time={value:0},resolution={value:new THREE.Vector2()},gaze={value:new THREE.Vector2()};
  const interval={value:new THREE.Vector2(-1,-1)},head={value:new THREE.Vector2()},playhead={value:0};
  const spacing={value:0};
  const uniforms={time,resolution,gaze,interval,head,playhead,spacing};
  const sky=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    uniforms,vertexShader:screenVertex,fragmentShader:field,depthTest:false,depthWrite:false,
  }));
  const threads=new THREE.LineSegments(new THREE.BufferGeometry(),new THREE.ShaderMaterial({
    uniforms,vertexShader:filament,fragmentShader:glow,transparent:true,depthWrite:false,depthTest:false,blending:THREE.AdditiveBlending,
  }));
  const markers={time,spacing,selected:{value:0},anchor:{value:-1},pixelSize:{value:1},density:{value:1}};
  const beads=new THREE.Points(new THREE.BufferGeometry(),new THREE.ShaderMaterial({
    uniforms:markers,vertexShader:orbVertex,fragmentShader:orbFragment,transparent:true,depthTest:false,depthWrite:false,
  }));
  for(const [i,node] of [sky,threads,beads].entries()){
    node.frustumCulled=false;node.renderOrder=i;scene.add(node);
  }
  let previous:FlightPoint[]|undefined;
  const attr=(values:number[])=>new THREE.Float32BufferAttribute(values,3);
  function rebuild({points,arcs}:Props){
    const tints=points.map(point=>new THREE.Color(point.color).convertLinearToSRGB());
    beads.geometry.dispose();
    beads.geometry=new THREE.BufferGeometry();
    beads.geometry.setAttribute("position",attr(points.flatMap(({x,y},i)=>[x,y,i])));
    beads.geometry.setAttribute("pigment",attr(tints.flatMap(t=>t.toArray())));
    beads.geometry.setAttribute("elapsedX",new THREE.Float32BufferAttribute(points.map(p=>p.elapsedX),1));
    const pos:number[]=[],wave:number[]=[],ink:number[]=[],elapsed:number[]=[];
    function strand(i:number,j:number,steps:number,count:number,height=0){
      const left=points[i],right=points[j];
      const arc=height>0;
      for(let k=0;k<=steps;k++){
        const t=k/steps;
        const x=left.x+(right.x-left.x)*t;
        const u=t*t*(3-2*t);
        const y=left.y+(right.y-left.y)*u-height*4*t*(1-t);
        const color=tints[i].clone().lerp(tints[j],u);
        for(let n=0;n<count;n++){
          const index=(k*count+n)*6;
          // Store two vertices per segment with neighboring samples joined
          // by lane, so the full braid takes a single draw call.
          for(const offset of [index-count*6+3,index]){
            if((k===0&&offset!==index)||(k===steps&&offset===index))continue;
            const dest=base+offset;
            pos[dest]=x;pos[dest+1]=y;pos[dest+2]=0;
            elapsed[dest/3]=left.elapsedX+(right.elapsedX-left.elapsedX)*t;
            wave[dest]=arc?-n-1:n;wave[dest+1]=t;wave[dest+2]=i+t;
            ink[dest]=color.r;ink[dest+1]=color.g;ink[dest+2]=color.b;
          }
        }
      }
      base=pos.length;
    }
    let base=0;
    const steps=Math.max(10,Math.ceil(590/Math.max(1,points.length-1)));
    for(let i=1;i<points.length;i++)strand(i-1,i,steps,30);
    for(const arc of arcs)strand(arc.from,arc.to,42,4,arc.height);
    threads.geometry.dispose();
    threads.geometry=new THREE.BufferGeometry();
    threads.geometry.setAttribute("position",attr(pos));
    threads.geometry.setAttribute("wave",attr(wave));
    threads.geometry.setAttribute("pigment",attr(ink));
    threads.geometry.setAttribute("elapsedX",new THREE.Float32BufferAttribute(elapsed,1));
  }
  return {
    resize(w:number,h:number){
      resolution.value.set(w,h);
      markers.pixelSize.value=renderer.getPixelRatio();
    },
    draw(data:Props,dt:number,mouse:THREE.Vector2){
      const {points,selected,anchor}=data;
      if(!points.length)return;
      const p=points[selected],start=points[anchor];
      if(previous!==points){rebuild(data);previous=points;spacing.value=Number(data.clock);}
      spacing.value+=(Number(data.clock)-spacing.value)*(dt?1-Math.exp(-dt*10):1);
      const x=(point:FlightPoint)=>THREE.MathUtils.lerp(point.x,point.elapsedX,spacing.value);
      const at=x(p);
      time.value+=dt;gaze.value.copy(mouse);
      head.value.set(at,p.y);
      playhead.value+=(at-playhead.value)*(dt?1-Math.exp(-dt*10):1);
      interval.value.set(start?Math.min(x(start),at):-1,start?Math.max(x(start),at):-1);
      markers.density.value=THREE.MathUtils.clamp(resolution.value.x*0.9/(points.length-1)*2.45,12,44);
      markers.selected.value=selected;markers.anchor.value=anchor;
      renderer.render(scene,camera);
    },
    dispose(){release(scene);},
  };
}

export default function FlightStream(props:Props){
  const ref=useSceneSurface(props,build);
  return <canvas ref={ref} aria-hidden="true" className="fr-canvas"/>;
}
