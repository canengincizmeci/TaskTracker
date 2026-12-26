import {useEffect,useRef} from "react";
import * as THREE from "three";
import {revY} from "../../components/revisionDelta";

type Point={x:number;role:number;weight:number;seed:number};
type Props={series:Point[];motion:boolean;progress:number;onFail:(available:boolean)=>void};
const prismVertex=/* glsl */`
varying vec3 face,local;
void main(){
  face=normalMatrix*normal;
  local=position;
  gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);
}`;
const prismFragment=/* glsl */`
uniform float time,seed,picked;
uniform vec3 tint;
varying vec3 face,local;
void main(){
  vec3 n=normalize(face);
  float ridge=pow(1.-clamp(n.z,.0,1.),2.);
  float side=max(.0,dot(n,vec3(-.45,.7,.43)));
  float spec=pow(max(0.,dot(n,normalize(vec3(-.45,.6,.69)))),12.);
  vec3 reflectRay=reflect(vec3(0.,0.,-1.),n);
  float prism=cos(9.*reflectRay.x+6.*reflectRay.z+seed);
  float seam=pow(.5+.5*cos(local.y*28.+seed+reflectRay.x*5.+time*.5),9.);
  float gleam=pow(1.-min(abs(local.y+.82*local.x-.73*cos(seed+time*.56)),1.),32.);
  vec3 col=tint*(.23+.7*side+.13*prism+.17*seam)+ridge*tint*.85;
  col+=tint.bgr*spec*.83+vec3(.96,.99,1.)*(.23*seam+.16*side+.6*gleam);
  gl_FragColor=vec4(col*(.83+.28*picked),1.);
}`;
const skyVS=/* glsl */`
varying vec2 v;
void main(){v=uv;gl_Position=vec4(position.xy,0.,1.);}`;
const skyFS=/* glsl */`
uniform float time,aspect,start,stop;
varying vec2 v;
float hash(vec2 p){
  vec3 c=fract(p.xyx*vec3(.1093,.1137,.1379));
  c+=dot(c,c.yzx+32.1);
  return fract((c.x+c.y)*c.z);
}
float stars(vec2 p){
  vec2 u=floor(p);
  vec2 q=fract(p)-vec2(hash(u),hash(u+9.))*.62-.19;
  float phase=hash(u-17.);
  return pow(phase,6.)*exp(-length(q)*17.)*(.68+.32*cos(time*.66+phase*815.));
}
void main(){
  float x=v.x;
  float y=1.-v.y-(.442+.105*sin(x*6.283185+.85));
  float grad=smoothstep(start,stop,x);
  vec3 tint=mix(vec3(.74,.32,.98),vec3(.17,.96,.91),grad);
  float between=smoothstep(start-.14,start,x)*(1.-smoothstep(stop,stop+.14,x));
  vec2 p=v*vec2(aspect,1.);
  vec3 ink=vec3(.021,.035,.09);
  ink+=vec3(.026,.034,.093)*sin(3.14159*v.y);
  ink+=tint*(.23+.55*between)*exp(-abs(y*6.))*.24;
  ink+=vec3(.73,.84,1.)*(stars(p*47.+time*.012)+.51*stars(p*81.+2.));
  float wave=sin(x*13.+time*.49);
  float core=exp(-abs(y)*96.);
  float wind=0.;
  for(int i=0;i<10;i++){
    float phase=float(i)*.071;
    float strand=y+sin(x*13.+phase+time*.55)*(.105+.042*phase);
    wind+=exp(-abs(strand)*230.);
    float other=y+.072*cos(x*13.-phase+time*.64);
    wind+=exp(-abs(other)*380.)*.82;
  }
  float pulse=pow(.5+.5*cos((x*3.-time*.32)*6.283185),49.);
  ink+=(tint+vec3(.24,.14,.31))*(.14*wind+core+exp(-15.*abs(y))*.39)*(between*.72+.24+pulse);
  ink+=tint*.036*(.5+.5*wave);
  gl_FragColor=vec4(ink,1.);
}`;
const glowVS=/* glsl */`
varying vec2 v;
void main(){v=uv;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}`;
const glowFS=/* glsl */`
uniform float picked,seed,time,progress;
uniform vec3 tint;
varying vec2 v;
void main(){
  vec2 p=v-.5;
  float r=length(p);
  float spiral=atan(p.y,p.x)*2.-time+seed;
  float arc=exp(-abs(r-.258)*258.)*(.6+.4*sin(spiral));
  float sparks=exp(-abs(r-.276)*492.)*step(.74,sin(spiral*40.));
  float halo=exp(-r*7.2)*1.66+arc*.91+sparks*.72;
  float angle=fract(atan(p.x,p.y)/6.2831853+1.);
  float fraction=step(angle,progress);
  float ring=step(0.,progress)*picked*exp(-abs(r-.307)*236.);
  vec3 aura=tint*(.21+.79*picked)*halo*(1.-smoothstep(.3,.49,r));
  aura+=ring*mix(vec3(.16,.22,.37),vec3(.83,1.,.49),fraction);
  gl_FragColor=vec4(aura,1.);
}`;

function setup(){
  const scene=new THREE.Scene(),camera=new THREE.OrthographicCamera(0,1,1,0,.1,1200);
  camera.position.z=500;
  const time={value:0},start={value:.12},stop={value:.88},aspect={value:1};
  const sky=new THREE.Mesh(new THREE.PlaneGeometry(2,2),new THREE.ShaderMaterial({
    uniforms:{time,start,stop,aspect},vertexShader:skyVS,fragmentShader:skyFS,depthTest:false,depthWrite:false,
  }));
  sky.renderOrder=-2;sky.frustumCulled=false;scene.add(sky);
  const prism=new THREE.IcosahedronGeometry(1,1);
  prism.computeVertexNormals();
  const edge=new THREE.EdgesGeometry(prism),aura=new THREE.PlaneGeometry(4.94,4.94);
  const crystals=Array.from({length:9},()=>{
    const uniforms={time,picked:{value:0},seed:{value:0},tint:{value:new THREE.Color()},progress:{value:-1}};
    const body=new THREE.Mesh(prism,new THREE.ShaderMaterial({uniforms,vertexShader:prismVertex,fragmentShader:prismFragment}));
    const glint=new THREE.LineSegments(edge,new THREE.LineBasicMaterial({color:0xefecff,transparent:true,opacity:.5}));
    body.add(glint);
    const halo=new THREE.Mesh(aura,new THREE.ShaderMaterial({
      uniforms,vertexShader:glowVS,fragmentShader:glowFS,
      transparent:true,blending:THREE.AdditiveBlending,depthWrite:false,
    }));
    halo.position.z=-2;
    const group=new THREE.Group();group.add(body,halo);scene.add(group);
    return {group,body,halo,glint,uniforms};
  });
  const purple=new THREE.Color().setRGB(.82,.4,1),green=new THREE.Color().setRGB(.11,1,.83),blue=new THREE.Color().setRGB(.33,.64,1);
  let w=0,h=0,snap=true;
  return {
    resize(width:number,height:number){
      w=width;h=height;camera.right=w;camera.top=h;camera.updateProjectionMatrix();
      aspect.value=w/h;snap=true;
    },
    paint(renderer:THREE.WebGLRenderer,{series,motion,progress}:Props,dt:number){
      if(!w||!h)return;
      const mix=!motion||snap?1:1-Math.exp(-13*dt);
      if(motion)time.value+=dt;
      crystals.forEach(({group,body,glint,uniforms},i)=>{
        const p=series[i];group.visible=!!p;
        if(!p)return;
        const {picked,seed,tint}=uniforms;
        if(progress<0||uniforms.progress.value<0)uniforms.progress.value=progress;
        else uniforms.progress.value+=(progress-uniforms.progress.value)*mix;
        seed.value=p.seed;
        if(p.role===-1)start.value+=(p.x-start.value)*mix;
        if(p.role===1)stop.value+=(p.x-stop.value)*mix;
        picked.value+=(Math.abs(p.role)-picked.value)*mix;
        tint.value.lerp(p.role===-1?purple:p.role===1?green:blue,mix);
        group.position.set(w*p.x,h*(1-revY(p.x)),20);
        group.scale.setScalar(Math.min(31,w*.24/(series.length-1),h*.138)*(.65+.16*p.weight+picked.value*.21));
        glint.material.opacity=.22+.25*picked.value;
        body.rotation.set(.15*Math.sin(time.value*.43+seed.value),time.value*.29+seed.value,.33);
        body.scale.set(.85,1.15,.91);
      });
      snap=false;renderer.render(scene,camera);
    },
    dispose(){
      sky.geometry.dispose();sky.material.dispose();
      edge.dispose();prism.dispose();aura.dispose();
      crystals.forEach(({body,halo,glint})=>{body.material.dispose();halo.material.dispose();glint.material.dispose();});
    },
  };
}

export default function RevisionStream(props:Props){
  const {onFail}=props;
  const element=useRef<HTMLCanvasElement>(null),data=useRef(props),wake=useRef(()=>{});
  useEffect(()=>{data.current=props;wake.current();},[props]);
  useEffect(()=>{
    const canvas=element.current!;
    let renderer:THREE.WebGLRenderer;
    try{renderer=new THREE.WebGLRenderer({canvas,antialias:true,powerPreference:"low-power"});}
    catch{onFail(false);return;}
    const scene=setup();
    let frame=0,last=0,live=true,visible=true;
    const fail=()=>{if(live)onFail(false);};
    const render=(now:number)=>{
      frame=0;
      if(!live||!visible||document.hidden)return;
      if(!data.current.motion||now-last>=32){
        try{scene.paint(renderer,data.current,Math.min(.09,(now-last)*.001));}
        catch{fail();return;}
        last=now;
      }
      if(data.current.motion)frame=requestAnimationFrame(render);
    };
    const refresh=()=>{if(!frame&&live)frame=requestAnimationFrame(render);};
    wake.current=refresh;
    renderer.debug.onShaderError=()=>queueMicrotask(fail);
    const resize=new ResizeObserver(([entry])=>{
      const {width,height}=entry.contentRect;
      if(!width||!height)return;
      renderer.setPixelRatio(Math.min(1.6,window.devicePixelRatio||1));
      renderer.setSize(width,height,false);scene.resize(width,height);refresh();
    });
    const observer=typeof IntersectionObserver==="undefined"?undefined:new IntersectionObserver(([entry])=>{
      visible=entry.isIntersecting;if(visible)refresh();
    });
    resize.observe(canvas);observer?.observe(canvas);
    document.addEventListener("visibilitychange",refresh);
    canvas.addEventListener("webglcontextlost",fail);
    return ()=>{
      live=false;wake.current=()=>{};cancelAnimationFrame(frame);
      resize.disconnect();observer?.disconnect();
      canvas.removeEventListener("webglcontextlost",fail);
      document.removeEventListener("visibilitychange",refresh);
      scene.dispose();renderer.dispose();
    };
  },[onFail]);
  return <canvas className="ev-sky" ref={element} aria-hidden="true"/>;
}
