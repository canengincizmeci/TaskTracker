// Galaxy and lens in screen space. The same time and route tint drive
// the debris in the disk, the jet filaments and the travelling pulses.
export const transferVS=/*glsl*/`
uniform vec2 start,finish,a,b;
uniform float width,height;
varying vec2 point;
void main(){
  point=uv;
  vec2 dims=vec2(width,height);
  float t=uv.x;
  vec2 ab=mix(mix(start,a,t),mix(a,b,t),t);
  vec2 bc=mix(mix(a,b,t),mix(b,finish,t),t);
  vec2 delta=normalize((bc-ab)*dims);
  vec2 p=mix(ab,bc,t)*dims+(uv.y-.5)*vec2(delta.y,-delta.x)*24.;
  gl_Position=projectionMatrix*modelViewMatrix*vec4(p.x,height-p.y,40.,1.);
}`;
export const transferFS=/*glsl*/`
uniform float time,manual,phase;
varying vec2 point;
void main(){
  float d=abs(point.y-.5)*2.;
  float beam=exp(-d*13.);
  float spark=pow(fract(point.x-time*.57+phase),10.);
  float dots=smoothstep(.36,.58,fract(point.x*16.-time*2.));
  vec3 col=mix(vec3(.84,.94,1.),vec3(1.,.65,.22),manual);
  float light=mix(.16+.63*dots,1.,manual);
  gl_FragColor=vec4(mix(col,vec3(1.),beam),light*(beam+(.21+spark*.8)*exp(-d*3.)));
}`;
export const fieldVS=/*glsl*/`
varying vec2 point;
void main(){point=uv;gl_Position=vec4(position.xy,0.,1.);}`;
export const fieldFS=/*glsl*/`
uniform float time;
uniform float aspect;
uniform vec3 tint;
uniform vec2 gaze;
varying vec2 point;
float hash(vec2 p){
  vec3 p3=fract(vec3(p.xyx)*vec3(.1031,.1030,.0973));
  p3+=dot(p3,p3.yzx+33.33);
  return fract((p3.x+p3.y)*p3.z);
}
float noise(vec2 p){
  vec2 i=floor(p),f=fract(p);
  f=f*f*(3.-2.*f);
  return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+vec2(1)),f.x),f.y);
}
float clouds(vec2 p){
  float val=0.,weight=.51;
  for(int i=0;i<5;i++){
    val+=noise(p)*weight;
    p=mat2(.86,.51,-.51,.86)*p*2.11+6.7;
    weight*=.5;
  }
  return val;
}
float stars(vec2 p){
  vec2 f=fract(p)-.5,i=floor(p);
  float seed=hash(i);
  vec2 q=f+vec2(hash(i-3.),hash(i+9.))*.6-.3;
  float d=length(q);
  float glare=exp(-abs(q.x*q.y)*250.)*max(.3-d,0.);
  float twinkle=.77+.23*cos(time*1.9+seed*1430.);
  return pow(seed,9.)*twinkle*(exp(-d*28.)*1.6+glare*.7);
}
void main(){
  vec2 sky=(point-vec2(.097,.52))*vec2(aspect,1.);
  float radius=min(.081,aspect*.053);
  vec2 p=sky/radius;
  float r=max(.001,length(p));
  vec2 bend=sky*(1.-1.12/(r*r+.13))+.009*gaze;
  float wisps=clouds(bend*2.5+vec2(.04*time,0.));
  float dust=clouds(bend*vec2(2.3,6.)+vec2(wisps,2.*wisps)-time*.018);
  float band=exp(-abs(sky.y-.18*sin(sky.x*2.+.3)+.29*wisps)*4.1);
  vec3 c=vec3(.019,.032,.080)+vec3(.025,.035,.097)*wisps;
  c+=mix(vec3(.24,.13,.5),tint*.47,wisps)*dust*dust*(.2+band*1.23);
  c+=vec3(.66,.81,1.)*(stars(bend*46.)+.65*stars(bend*102.+3.));
  c+=tint*.12*band;
  // Lensed far edge above the shadow and the warmer foreground below.
  float a=atan(p.y,p.x);
  float tilt=.17*p.x;
  float y=p.y-tilt;
  float back=smoothstep(.04,1.2,y);
  float d=length(vec2(p.x,4.8*y));
  float farEdge=r+.1*sin(2.*a);
  float dist=mix(d,farEdge*1.45,back);
  float spiral=atan(y*4.8,p.x);
  vec2 polar=vec2(dist*10.,sin(spiral-dist*.52+time*.38)*2.);
  float gas=.3+.85*noise(polar)+.24*noise(polar*4.);
  float hot=exp(-.57*max(0.,dist-1.3))*smoothstep(.9,1.17,dist);
  float rim=exp(-abs(r-1.)*28.);
  float doppler=.65+.45*smoothstep(-2.,1.,-p.x);
  vec3 plasma=mix(vec3(1.,.35,.15),tint,.38+.26*sin(a+.8));
  c+=hot*gas*plasma*doppler*1.28;
  c+=vec3(1.,.71,.35)*(.75*exp(-abs(y)*28.)+.16*exp(-abs(y)*3.))*exp(-abs(p.x)*.31);
  c+=mix(tint,vec3(1.,.63,.36),.56)*(.48*exp(-abs(r-1.)*3.));
  c*=smoothstep(.89,.99,r);
  c+=(tint+vec3(.98,.68,.38))*rim;
  c+=vec3(1.,.89,.64)*exp(-abs(r-1.02)*94.);
  c+=.31*vec3(1.,.64,.23)*exp(-abs(y+.02)*29.-abs(p.x)*.4);
  c*=1.-.3*smoothstep(.26,.55,abs(point.y-.5));
  gl_FragColor=vec4(c,1.);
}`;
export const filamentVS=/*glsl*/`
varying vec2 point;
void main(){point=uv;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}`;
export const filamentFS=/*glsl*/`
varying vec2 point;
uniform float time,phase,strength;
uniform vec3 tint;
void main(){
  float x=point.x,y=point.y*2.-1.;
  float dist=abs(y);
  float line=exp(-dist*27.);
  float path=x*31.+phase+time*1.2;
  float wave=0.;
  for(int i=0;i<6;i++){
    float id=float(i);
    float offset=(.10+.050*id)*sin(path*(.42+.084*id)+id*3.)+.075*sin(1.49*path+id);
    float thickness=abs(y-offset);
    wave+=exp(-thickness*89.)*(.55+.45*cos(x*43.+id-time));
  }
  float t=fract(x*3.9-time*.48+phase);
  float pulse=pow(t,19.)*(1.-smoothstep(.959,1.,t));
  float head=exp(-abs(t-.95)*80.);
  float glow=(line+exp(-dist*4.)*.38)*(1.+pulse*2.);
  vec3 light=mix(tint,vec3(1.),.44*line+.5*head);
  float tail=smoothstep(.0,.04,x)*(1.-smoothstep(.9,1.,x));
  float amount=tail*(.19+.8*strength);
  gl_FragColor=vec4(light,amount*(glow+wave*(.17+.42*strength)+.7*head*exp(-dist*7.)));
}`;
export const moteVS=/*glsl*/`
uniform float time, phase, strength;
uniform float width, height;
attribute vec3 orbit;
varying float opacity;
void main(){
  float t=fract(orbit.x+time*(.048+.065*orbit.z));
  float x=.116+.89*t;
  float rise=smoothstep(.085,.335,x);
  float a=6.283*orbit.y+time*.44+t*9.;
  float y=.48+(phase-1.)*.308*rise+sin((x-.085)*9.42477796+phase*2.4)*.036*rise;
  float spread=sin(a)*mix(.012,.11,pow(orbit.z,3.))*(1.-.55*t);
  opacity=(.17+.78*strength)*(.58+.42*cos(a*2.))*smoothstep(0.,.14,t)*(1.-smoothstep(.8,1.,t));
  gl_Position=projectionMatrix*modelViewMatrix*vec4(x*width,(1.-y+spread)*height,15.*cos(a),1.);
  gl_PointSize=(1.4+2.8*orbit.z)*(.7+.3*strength);
}`;
export const moteFS=/*glsl*/`
uniform vec3 tint;
varying float opacity;
void main(){
  vec2 v=gl_PointCoord-.5;
  gl_FragColor=vec4(mix(tint,vec3(1.),.36),opacity*exp(-dot(v,v)*14.));
}`;
