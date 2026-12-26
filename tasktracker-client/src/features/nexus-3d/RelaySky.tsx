import { useEffect, useRef } from "react";
import * as THREE from "three";
import type { RelayFrame } from "./engine/relay";
import { flowColor, trackLimit } from "./engine/relay";
import { globeVertex, globeFragment, ringVertex, ringFragment, coronaVertex, coronaFragment } from "./engine/mapShaders";

const fieldVertex=`
varying vec2 v;
void main(){
  v=uv;
  gl_Position=vec4(position.xy,0.,1.);
}`;
const fieldFragment=`
uniform float time,aspect;
uniform vec2 offset;
varying vec2 v;
float hash(vec2 p){
  vec3 p3=fract(vec3(p.xyx)*vec3(.1042,.1228,.0978));
  p3+=dot(p3,p3.yzx+33.6);
  return fract((p3.x+p3.y)*p3.z);
}
float fog(vec2 p){
  vec2 i=floor(p),f=fract(p);
  f=f*f*(3.-2.*f);
  return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+1.),f.x),f.y);
}
float cloud(vec2 p){
  float a=0.,m=.55;
  for(int i=0;i<5;i++){a+=m*fog(p);p=mat2(.7,.714,-.714,.7)*p*2.19;m*=.5;}
  return a;
}
float star(vec2 p){
  vec2 q=floor(p);
  float n=hash(q);
  vec2 f=fract(p)-.5+vec2(hash(q-3.),hash(q+7.))*.68-.34;
  float glint=exp(-abs(f.x*f.y)*350.)*max(.37-length(f),0.);
  return (.7+.3*cos(n*3950.+time*1.5))*(exp(-length(f)*28.)+glint*.7)*pow(n,7.);
}
void main(){
  vec2 xy=v-vec2(.5,.55);
  vec2 p=xy*vec2(aspect,1.);
  float r=max(.001,length(p)),a=atan(p.y,p.x);
  float pull=.36*sin(2.*a+time*.16+r*8.);
  vec2 uv=p*(1.-exp(-7.*r)*.84)+offset*.009;
  vec2 swirl=vec2(cos(a+r*4.2+time*.04),sin(a+r*4.2+time*.04))*r;
  float wisps=cloud(swirl*4.+time*.008);
  float gas=cloud(swirl*9.+wisps*2.+pull);
  float mixAmt=.5+.4*cos(a+r*6.);
  vec3 ion=mix(vec3(.14,.76,.98),vec3(.66,.37,.94),mixAmt);
  float wave=exp(-5.*abs(xy.y-.13*sin(xy.x*7.)-wisps*.23+.1));
  vec3 c=vec3(.018,.033,.079)+vec3(.025,.04,.11)*wisps;
  c+=ion*gas*gas*wave*.72;
  c+=vec3(.80,.87,1.)*(star(uv*30.)*1.3+star(uv*75.+1.45)*.85);
  c+=ion*exp(-r*9.)*1.34;
  float radius=length(xy*vec2(1.,1.018));
  float grid=exp(-abs(fract(radius*12.05+.5)-.5)*64.);
  float ruler=step(.17,abs(sin(atan(xy.y,xy.x)*144.)));
  c+=vec3(.46,.69,.97)*grid*(.10+.16*ruler)*exp(-abs(radius-.33)*4.8);
  c+=ion*exp(-abs(radius-.33)*160.)*(.19+.08*ruler);
  float radar=pow(.5+.5*cos(atan(xy.y,xy.x)-time*.43),22.);
  c+=ion*radar*exp(-abs(radius-.33)*25.)*.18;
  c*=1.-.55*smoothstep(.32,.56,abs(xy.y));
  gl_FragColor=vec4(c,1.);
}`;
const arcVertex=`
uniform vec2 end;
uniform float aspect, width, signY, arc;
varying vec2 coord;
void main(){
  float x=uv.x;
  vec2 start=vec2(.5,.55);
  vec2 norm=normalize((end-start)*vec2(aspect,1.));
  vec2 normal=vec2(-norm.y/aspect,norm.x);
  vec2 pos=mix(start,end,x)+normal*(signY*sin(x*3.1415926)*arc+width*(uv.y-.5));
  coord=vec2(x,uv.y);
  gl_Position=vec4(pos*2.-1.,.64,1.);
}`;
const arcFragment=`
uniform vec3 tint;
uniform float time,signY,speed,alpha,thickness;
varying vec2 coord;
void main(){
  float t=signY>0.?coord.x:1.-coord.x;
  float r=coord.y*2.-1.;
  float d=abs(r);
  float wave=0.;
  for(int i=0;i<4;i++){
    float j=float(i);
    float off=(.16+.082*j)*sin(t*13.+j*1.576-time*1.3+j*.5);
    wave+=exp(-abs(r-off)*65.);
  }
  float pulse=pow(fract(t*2.-time*speed),9.);
  float gate=smoothstep(.025,.19,t)*(1.-smoothstep(.9,1.,t));
  float tip=exp(-abs(r)*13.);
  float light=exp(-d*18./thickness)+.4*exp(-d*5.)+.38*wave;
  gl_FragColor=vec4(mix(tint,vec3(1.),pulse*.95+tip*.23),gate*alpha*(1.+pulse*2.)*light);
}`;

type Props={frame:RelayFrame;fail:(ok:boolean)=>void};
const color=(hex:string)=>new THREE.Color(hex).convertLinearToSRGB();
function createSky(){
  const scene=new THREE.Scene();
  const camera=new THREE.OrthographicCamera(0,1,1,0,.1,2200);
  camera.position.z=1100;
  const time={value:0},aspect={value:1},offset={value:new THREE.Vector2()};
  const cursor=new THREE.Vector2();
  const bg=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    vertexShader:fieldVertex,fragmentShader:fieldFragment,uniforms:{time,aspect,offset},depthTest:false,depthWrite:false,
  }));
  bg.frustumCulled=false;bg.renderOrder=-10;scene.add(bg);
  const geometry=new THREE.SphereGeometry(1,56,36);
  const halo=new THREE.PlaneGeometry(4.8,4.8);
  const ring=new THREE.RingGeometry(1.18,2.08,120,1);
  const band=new THREE.PlaneGeometry(1,1,104,1);
  const glow={transparent:true,depthWrite:false,blending:THREE.AdditiveBlending};
  const bodies=Array.from({length:trackLimit+1},(_,i)=>{
    const u={time,tint:{value:color("#e1ff83")},kind:{value:0},strength:{value:.6}};
    const orb=new THREE.Mesh(geometry,new THREE.ShaderMaterial({uniforms:u,vertexShader:globeVertex,fragmentShader:globeFragment}));
    const corona=new THREE.Mesh(halo,new THREE.ShaderMaterial({...glow,uniforms:u,vertexShader:coronaVertex,fragmentShader:coronaFragment}));
    const orbit=new THREE.Mesh(ring,new THREE.ShaderMaterial({uniforms:u,vertexShader:ringVertex,fragmentShader:ringFragment,
      transparent:true,depthWrite:false,side:THREE.DoubleSide}));
    orbit.rotation.order="ZXY";
    const group=new THREE.Group();group.add(orb,corona,orbit);group.position.z=110;scene.add(group);
    const links=i===0?[]:[-1,1].map(sign=>{
      const uniforms={time,aspect,end:{value:new THREE.Vector2()},width:{value:.09},arc:{value:.04},signY:{value:sign},
        speed:{value:1},alpha:{value:.85},thickness:{value:1},tint:{value:color(sign===1?flowColor.out:flowColor.in)}};
      const mesh=new THREE.Mesh(band,new THREE.ShaderMaterial({...glow,side:THREE.DoubleSide,
        uniforms,vertexShader:arcVertex,fragmentShader:arcFragment}));
      mesh.frustumCulled=false;mesh.position.z=-130;scene.add(mesh);
      return {mesh,uniforms};
    });
    return {u,group,orb,orbit,links,id:-1,tint:""};
  });
  let w=0,h=0,snap=true;
  return {
    cursor,
    resize(width:number,height:number){
      w=width;h=height;aspect.value=w/h;
      camera.right=w;camera.top=h;camera.updateProjectionMatrix();
      snap=true;
    },
    paint(renderer:THREE.WebGLRenderer,frame:RelayFrame,dt:number){
      const step=frame.paused||snap?1:1-Math.exp(-dt*14);
      time.value+=frame.paused?0:dt;
      offset.value.lerp(cursor,step);
      bodies.forEach((body,i)=>{
        const track=frame.tracks[i-1];
        const {group,orb,orbit,u,links}=body;
        const core=i===0;
        group.visible=core||!!track;
        if(!group.visible){links.forEach(link=>link.mesh.visible=false);return;}
        const id=track?.person.id??frame.current;
        const selected=frame.selected===id;
        const bright=core||selected||frame.selected===undefined;
        const radius=Math.min(w*.067,h*.071)*(core?1.38:selected?1.07:.88);
        if(body.id!==id){
          body.id=id;group.scale.setScalar(radius*.25);
          u.kind.value=(id*17)%6;
        }
        const tint=core?"#bfff79":track.review?"#ffad58":track.incoming>track.outgoing?flowColor.in:flowColor.out;
        if(body.tint!==tint){
          body.tint=tint;
          u.tint.value.set(tint).convertLinearToSRGB();
        }
        const x=track?.x??.5,y=1-(track?.y??.45);
        group.position.set(x*w,y*h,110);
        group.scale.setScalar(group.scale.x+(radius-group.scale.x)*step);
        orb.rotation.y=id+time.value*.12+cursor.x*.2;
        orb.rotation.x=cursor.y*.25;
        orbit.visible=core||selected;
        orbit.rotation.set(1.30,0,(core ? .35 : -.24)+.02*Math.sin(time.value));
        u.strength.value+=((bright ? .85 : .08)-u.strength.value)*step;
        links.forEach(({mesh,uniforms},j)=>{
          const amount=j?track.outgoing:track.incoming;
          mesh.visible=!!amount;if(!amount)return;
          uniforms.end.value.set(x,y);
          uniforms.alpha.value+=((bright ? .89 : .17)-uniforms.alpha.value)*step;
          uniforms.width.value=.052+Math.min(7,amount)*.008;
          uniforms.thickness.value=1+Math.min(amount,9)*.28;
          uniforms.speed.value=.49+.18*Math.min(5,Math.sqrt(amount));
          uniforms.arc.value=track.incoming&&track.outgoing ? .046 : .028;
        });
      });
      snap=false;
      renderer.render(scene,camera);
    },
    dispose(){
      scene.traverse(obj=>{if(obj instanceof THREE.Mesh)obj.material.dispose();});
      [geometry,ring,halo,band,bg.geometry].forEach(g=>g.dispose());
    },
  };
}

export default function RelaySky({frame,fail}:Props){
  const ref=useRef<HTMLCanvasElement>(null);
  const live=useRef(frame),wake=useRef(()=>{});
  useEffect(()=>{live.current=frame;wake.current();},[frame]);
  useEffect(()=>{
    const canvas=ref.current!,pane=canvas.parentElement!;
    let renderer:THREE.WebGLRenderer;
    try{renderer=new THREE.WebGLRenderer({canvas,antialias:true,powerPreference:"low-power"});}
    catch{fail(false);return;}
    let gone=false,id=0,last=0,visible=false;
    const abort=()=>{if(!gone)fail(false);};
    renderer.debug.onShaderError=()=>queueMicrotask(abort);
    const sky=createSky();
    const render=(now:number)=>{
      id=0;
      if(gone||document.hidden||!visible)return;
      if(live.current.paused||now-last>=32){
        try{sky.paint(renderer,live.current,Math.min(.08,(now-last)/1000));}
        catch{abort();return;}
        last=now;
      }
      if(!live.current.paused)id=requestAnimationFrame(render);
    };
    const refresh=()=>{if(!gone&&!id)id=requestAnimationFrame(render);};
    wake.current=refresh;
    const resize=new ResizeObserver(([entry])=>{
      const {width,height}=entry.contentRect;if(!width||!height)return;
      renderer.setPixelRatio(Math.min(1.55,window.devicePixelRatio||1));
      renderer.setSize(width,height,false);
      sky.resize(width,height);refresh();
    });
    const watch=new IntersectionObserver(([entry])=>{visible=entry.isIntersecting;if(visible)refresh();});
    const move=(e:PointerEvent)=>{
      if(live.current.paused||e.pointerType!=="mouse")return;
      const b=pane.getBoundingClientRect();
      sky.cursor.set((e.clientX-b.left)/b.width-.5,(e.clientY-b.top)/b.height-.5);
    };
    resize.observe(canvas);watch.observe(canvas);
    document.addEventListener("visibilitychange",refresh);
    canvas.addEventListener("webglcontextlost",abort);
    pane.addEventListener("pointermove",move);
    return ()=>{
      gone=true;cancelAnimationFrame(id);wake.current=()=>{};
      resize.disconnect();watch.disconnect();pane.removeEventListener("pointermove",move);
      canvas.removeEventListener("webglcontextlost",abort);document.removeEventListener("visibilitychange",refresh);
      sky.dispose();renderer.dispose();
    };
  },[fail]);
  return <canvas className="crew-sky" ref={ref} aria-hidden="true"/>;
}
