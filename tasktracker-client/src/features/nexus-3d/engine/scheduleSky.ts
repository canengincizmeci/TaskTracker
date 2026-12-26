// Tangent view of the planet. Inverse projection stretches the coastline as
// it recedes towards the limb. The sun follows the user's cutoff in time.
export const skyVertex=/* glsl */`
varying vec2 coord;
void main(){
  coord=vec2(uv.x,1.-uv.y);
  gl_Position=vec4(position.xy,.999,1.);
}`;
export const skyFragment=/* glsl */`
uniform float time;
uniform float aspect;
uniform float limit;
uniform float over;
uniform vec2 drift;
varying vec2 coord;

float rand(vec2 uv){
  vec3 p=fract(uv.xyx*vec3(.1031,.103,.0973));
  p+=dot(p,p.yzx+33.33);
  return fract((p.x+p.y)*p.z);
}
float noise(vec2 v){
  vec2 i=floor(v),f=fract(v);
  f=f*f*(3.-2.*f);
  return mix(mix(rand(i),rand(i+vec2(1,0)),f.x),mix(rand(i+vec2(0,1)),rand(i+1.),f.x),f.y);
}
float fbm(vec2 v){
  float a=.55, f=0.;
  for(int i=0;i<6;i++){
    f+=a*noise(v);
    a*=.51;
    v=mat2(1.48,1.36,-1.36,1.48)*v+3.3;
  }
  return f;
}
void main(){
  vec2 uv=coord;
  float s=uv.x-.5;
  float horizon=.725+.735*s*s+drift.y*.013;
  float height=uv.y-horizon;
  float sx=(uv.x-limit)*aspect;
  float ripple=sin(13.*uv.x+time*.2)*.035;
  vec3 light=mix(vec3(.39,.79,1.),vec3(1.,.48,.23),over);
  vec3 c;
  vec2 star=vec2(uv.x*aspect,uv.y)+drift*.013;
  float haze=exp(-abs(height)*11.);
  float sun=exp(-abs(sx)*2.45);
  if(height<0.){
    float dust=fbm(star*2.7+time*.006);
    c=vec3(.017,.036,.086)+vec3(.052,.068,.165)*dust;
    c+=vec3(.23,.135,.36)*exp(-4.3*abs(uv.y-.49+ripple))*dust*dust;
    for(int i=0;i<3;i++){
      vec2 grid=(star+drift*.018*float(i))*(23.+float(i)*26.);
      float v=rand(floor(grid));
      vec2 center=fract(grid)-.13-.74*fract(v*vec2(125.35,67.78));
      c+=step(.894,v)*exp(-length(center)*(i==0?18.:29.))*vec3(.68,.82,1.)*(1.18+.57*sin(time*.76+79.*v));
    }
    c+=vec3(.098,.24,.58)*haze+.31*haze*light;
    c+=sun*light*exp(5.*height)*.77;
  }else{
    vec2 p=vec2(star.x-time*.004,sqrt(height+.0003)*4.6);
    vec2 st=vec2(p.x+.1*pow(p.y,1.2)*s,p.y+sin(p.x*2.2)*.18);
    float land=fbm(st*5.6);
    float reef=smoothstep(.43,.60,land);
    float cloud=fbm(st*vec2(9.,6.)+land*.85+time*.012);
    float city=smoothstep(.41,.55,noise(st*44.))*exp(-abs(land-.49)*30.);
    float dots=pow(rand(floor(st*184.)),8.);
    float atmosphere=exp(-9.*height);
    c=mix(vec3(.023,.063,.16),vec3(.05,.115,.177),reef);
    c+=vec3(.27,.47,.7)*smoothstep(.45,.83,cloud)*(.35+atmosphere+sun*.72);
    c+=vec3(1.,.65,.23)*city*(.12+1.68*dots)*(1.-cloud*.8);
    c+=vec3(.045,.32,.8)*atmosphere*atmosphere;
    c+=light*sun*atmosphere*(.4+.4*cloud);
    c*=1.-smoothstep(.04,.46,height)*.79;
  }
  float flare=exp(-abs(height)*170.);
  c+=flare*vec3(.42,.73,1.)*.8;
  c+=light*exp(-length(vec2(sx,height))*13.)*1.5;
  c+=vec3(.88,.92,1.)*exp(-abs(height)*360.-abs(sx)*2.8);
  c+=light*.19*exp(-abs(sx)*32.)*(1.-smoothstep(.0,.58,abs(height)));
  c+=.04*vec3(.15,.35,.9)*sin(sx*3.+time*.1);
  gl_FragColor=vec4(c,1.);
}`;
export const routeVertex=/* glsl */`
varying vec2 point;
void main(){
  point=uv;
  gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);
}`;
export const routeFragment=/* glsl */`
uniform float limit;
uniform float time;
varying vec2 point;
void main(){
  float x=point.x;
  float d=abs(point.y-.5)*2.;
  float over=smoothstep(limit-.002,limit+.002,x);
  float beam=exp(-d*18.);
  float signal=fract(x*3.-time*.42);
  float streak=pow(signal,16.)*(1.-smoothstep(.974,1.,signal));
  float energy=(.72+streak)*beam+(.15+streak*.72)*exp(-d*3.);
  vec3 c=mix(vec3(.4,.84,1.),vec3(1.,.51,.32),over);
  gl_FragColor=vec4(mix(c,vec3(1.),streak),energy);
}`;
