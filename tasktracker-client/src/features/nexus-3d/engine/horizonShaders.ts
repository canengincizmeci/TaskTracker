// Display-space shaders. The seven fixed sample positions are shared with
// the HTML controls. Only the folds between them move with the pointer.
const field = /* glsl */`
float hash21(vec2 p) {
  vec3 q = fract(p.xyx * vec3(.1031,.1030,.0973));
  q += dot(q, q.yzx+33.33);
  return fract((q.x+q.y)*q.z);
}
float noise(vec2 p) {
  vec2 i=floor(p), f=fract(p);
  f=f*f*(3.-2.*f);
  return mix(mix(hash21(i),hash21(i+vec2(1,0)),f.x),
    mix(hash21(i+vec2(0,1)),hash21(i+1.),f.x),f.y);
}
float fbm(vec2 p) {
  float v=0.;
  float weight=.51;
  for (int i=0;i<5;i++) {
    v+=weight*noise(p);
    p=mat2(1.6,1.2,-1.2,1.6)*p+3.73;
    weight*=.493;
  }
  return v;
}
`;

export const skyVertex = /* glsl */`
varying vec2 vUv;
void main(){
  vUv=uv;
  gl_Position=vec4(position.xy, .999, 1.);
}`;
export const skyFragment = /* glsl */`
uniform float aspect;
uniform float time;
uniform vec2 gaze;
varying vec2 vUv;
${field}
void main(){
  vec2 uv=vUv;
  vec2 p=vec2(uv.x*aspect,uv.y)+gaze*.023;
  vec3 c=mix(vec3(.05,.084,.169),vec3(.025,.043,.098),uv.y);
  // Thin curtains of light behind the ridgeline.
  float wave=.50+.058*sin(p.x*4.1+time*.14)+.11*noise(p*vec2(2.,.3)+time*.08);
  float wisps=fbm(p*vec2(2.6,.8)+vec2(time*.056,0.));
  float h=abs(p.y-wave);
  vec3 glow=mix(vec3(.02,.47,.58),vec3(.42,.17,.85),smoothstep(.25,.82,uv.x));
  c+=glow*(.46*exp(-h*8.)+.14*exp(-h*3.))*(wisps+noise(p*vec2(88.,.1)+time*.13)*.27);
  c+=glow*(wisps*.23+smoothstep(.50,.9,wisps)*.32)*(1.-smoothstep(0.,1.,h*2.));
  // Several star sizes in parallax.
  for(int i=0;i<2;i++) {
    vec2 grid=(p+gaze*.022*float(i))*(i==0? 27.:55.);
    float seed=hash21(floor(grid));
    vec2 local=fract(grid)-.15-.7*fract(vec2(43.13,123.42)*seed);
    float star=exp(-length(local)*(i==0?22.:29.))*step(.85,seed);
    c+=star*vec3(.63,.78,1.)*(1.2+.6*sin(150.*seed+time*.68));
  }
  // Grazing light reveals a distant, slowly turning moon.
  vec2 q=(p-vec2(aspect*.764,.575))/.24;
  float r=length(q);
  vec3 sun=normalize(vec3(-.72,.55,-.54));
  float rim=max(0.,1.-r);
  float halo=max(0.,dot(vec3(q,0.),sun));
  c+=vec3(.39,.47,1.)*exp(-abs(r-1.)*6.)*.5*halo;
  if(r<1.) {
    vec3 n=vec3(q,sqrt(1.-r*r));
    float sunlit=smoothstep(-.16,.48,dot(sun,n));
    float detail=fbm(vec2(q.x+n.z*.35+time*.024,q.y)*8.);
    vec3 ground=mix(vec3(.05,.08,.16),vec3(.47,.49,1.),sunlit*(.26+.9*detail));
    ground+=vec3(.54,.71,1.)*pow(1.-n.z,3.)*(.15+.95*halo);
    c=mix(c,ground,.88*smoothstep(0.,.009,rim));
  }
  c+=vec3(.69,.88,1.)*exp(-abs(r-1.)*172.)*(.08+halo);
  gl_FragColor=vec4(c,1.);
}`;

export const terrainVertex = /* glsl */`
uniform float heights[7];
uniform float aspect;
uniform float time;
uniform vec2 gaze;
uniform float highlighted;
uniform float pixelRatio;
varying vec3 vTerrain;
varying float vLevel;
varying float vLight;
varying float vDust;
${field}
void main(){
  float z=mix(-.68,1.49,uv.y);
  float x=mix(-.12,1.12,uv.x);
  float day=x*7.-.5;
  float amp=0.;
  float core=0.;
  for(int i=0;i<7;i++){
    float d=day-float(i);
    float level=heights[i];
    float dz=z*(2.45+.4*sin(float(i)*13.5));
    float peak=exp(-d*d*4.4-dz*dz*1.6);
    amp+=level*peak;
    core=max(core,peak);
  }
  // Wind-carved lateral folds disappear at the measured central summit.
  float anchor=1.-pow(core,4.);
  vec2 site=vec2(day*1.56,z*3.);
  float f=fbm(site+vec2(time*.043,0.));
  float ridges=1.-abs(fbm(1.74*site+2.3*f)*2.-1.);
  float folded=(f-.46)*.19+(ridges-.65)*.076;
  float flank=sin(z*12.+day*2.+f*4.+time*.23)*.018+sin(6.*z+day*4.-time*.29)*.009;
  float y=-.097+amp*.333+(folded+flank)*anchor*.57-.33*pow(max(0.,-z),1.46);
  float drift=(gaze.x*.047+.009*sin(time*.19))*z;
  vec3 terrain=vec3((x-.5+drift)*aspect,y+gaze.y*z*.025,z);
  vTerrain=vec3(day,y,z);
  vLevel=amp;
  vLight=exp(-pow(abs(day-highlighted),2.)*4.2);
  vDust=hash21(uv*348.);
  #ifdef SPARKS
    float lift=fract(time*(.05+.075*vDust)+vDust*618.13);
    terrain.y+=.006+lift*lift*.18;
    gl_PointSize=pixelRatio*(1.+2.4*vDust);
    vDust=sin(lift*3.14159)*(.32+amp+vLight);
  #endif
  gl_Position=projectionMatrix*modelViewMatrix*vec4(terrain,1.);
}`;
export const terrainFragment = /* glsl */`
uniform float time;
uniform float critical[7];
varying vec3 vTerrain;
varying float vLevel;
varying float vLight;
float line(float t,float width) {
  float d=abs(fract(t+.5)-.5)/max(.0001,fwidth(t));
  return 1.-smoothstep(.0,width,d);
}
void main(){
  float day=vTerrain.x;
  float y=vTerrain.y;
  float z=vTerrain.z;
  float hot=0.;
  for(int i=0;i<7;i++) hot+=critical[i]*exp(-pow(abs(day-float(i)),2.)*6.);
  vec3 normal=normalize(cross(dFdx(vTerrain),dFdy(vTerrain)));
  float light=abs(dot(normal,normalize(vec3(.26,.35,.87))));
  vec3 hue=mix(vec3(.10,.95,.9),vec3(.08,.48,1.),smoothstep(-.4,3.2,day));
  hue=mix(hue,vec3(.74,.36,1.),smoothstep(2.5,5.4,day));
  hue=mix(hue, vec3(1.,.26,.52),hot*smoothstep(.08,.54,vLevel));
  hue=mix(hue,vec3(.73,1.,.37),vLight*.90);
  float strength=.18+.68*vLevel+.24*vLight;
  float contour=y*47.+z*2.;
  float cut=line(contour,1.26);
  float thread=line(z*34.,1.12);
  float mesh=line(day*14.,1.0);
  float pulse=pow(.5+.5*cos(contour*.51-time*1.25),11.);
  float scan=exp(-pow(abs(fract((day+.5)/7.-time*.061)-.5)*34.,2.));
  vec3 c=vec3(.014,.042,.118)+vec3(.023,.03,.14)*light;
  c+=hue*(.08+.38*light*light+.38*thread+.10*mesh)*(.28+strength);
  c+=mix(hue,vec3(1),.2)*cut*(.20+strength*.62+pulse*.39);
  c+=hue*(.59*scan*(.25+.75*cut)+.25*thread*mesh);
  c+=mix(hue,vec3(1),.6)*pow(vLevel,.9)*(.33+.23*pulse);
  c=mix(c,vec3(.05,.08,.17)+.15*hue,smoothstep(.07,.60,-z)*.86);
  c=mix(c,vec3(.035,.056,.115),smoothstep(.20,1.17,z));
  gl_FragColor=vec4(c,1.);
}`;
export const sparkFragment = /* glsl */`
varying float vDust;
void main(){
  float d=length(gl_PointCoord-.5);
  gl_FragColor=vec4(.72,.92,1.,vDust*(1.-smoothstep(.05,.5,d)));
}`;
