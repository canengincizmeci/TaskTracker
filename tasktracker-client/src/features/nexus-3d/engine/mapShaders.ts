// The map shaders work in display space. Light falloff and the terminator are
// deliberately compressed so the small worlds stay readable at phone scale.
export const globeVertex = /* glsl */`
varying vec3 vNormal;
varying vec3 vSurface;
void main() {
  vSurface = position;
  vNormal = normalMatrix * normal;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.);
}`;

export const globeFragment = /* glsl */`
uniform vec3 tint;
uniform float kind;
uniform float strength;
uniform float time;
varying vec3 vNormal;
varying vec3 vSurface;

float hash(vec3 p) {
  p = fract(p * .1031);
  p += dot(p, p.yxz + 33.33);
  return fract((p.x + p.y) * p.z);
}
float noise3(vec3 p) {
  vec3 a = floor(p), f = fract(p);
  f = f*f*(3.-2.*f);
  vec2 k = vec2(0,1);
  return mix(mix(mix(hash(a), hash(a+k.yxx), f.x),
                 mix(hash(a+k.xyx), hash(a+k.yyx), f.x),f.y),
             mix(mix(hash(a+k.xxy), hash(a+k.yxy),f.x),
                 mix(hash(a+k.xyy), hash(a+k.yyy),f.x),f.y),f.z);
}
float terrain(vec3 p) {
  float f = 0., amp = .51;
  for(int i=0;i<7;i++) {
    f += amp*noise3(p);
    p = mat3(.80,.60,.0,-.36,.48,-.80,-.48,.64,.60) * p * 2.06 + 2.31;
    amp *= .504;
  }
  return f;
}
void main(){
  vec3 n = normalize(vNormal);
  vec3 p = normalize(vSurface) + vec3(kind*3.25,.7,1.45);
  float swirl = terrain(p*3.1);
  float detail = terrain(6.*p + 2.8*swirl);
  float rock = terrain(20.*p + 2.6*detail);
  float grain = .28 + .44*noise3(p*84.);
  vec3 lightDir = normalize(vec3(-.64,.74,.34));
  float sun = dot(n, lightDir);
  float fresnel = 1.-max(n.z, 0.);
  float m = swirl*.57+detail*.32+rock*.11;
  float cloud = smoothstep(.54,.72, detail*.72+rock*.28);
  vec3 base;
  if (kind < .5) {
    // Wind-eroded copper ridges.
    float strata = sin(30.*m+rock*9.+3.*swirl);
    base = mix(tint*vec3(.52,.22,.22), tint*1.22, smoothstep(.32,.67,m+.065*strata));
    base += cloud*vec3(.45,.29,.15);
  } else if (kind < 1.5) {
    // Ice shelves, deep ocean and high clouds.
    float continental = smoothstep(.49,.535,m+grain*.035);
    base = mix(vec3(.02,.13,.35)+tint*detail*.48,tint*(.26+rock),continental);
    base += .45*tint*smoothstep(.42,.51,m)*(1.-continental);
    base = mix(base,vec3(.88,.98,1.), .9*cloud + .68*smoothstep(.56,.71,m));
  } else if (kind < 2.5) {
    // Stratified cloud bands bent around turbulent eddies.
    float latitude = p.y + swirl*.11 + detail*.038;
    float belts = .26*sin(latitude*30.)+.23*sin(latitude*76.)+.09*sin(latitude*143.);
    base = tint*(.74 + belts + .5*(rock-.5)) + vec3(.1,.02,.2);
    base += vec3(.65,.49,.44)*smoothstep(.3,.62,belts+detail*.55);
  } else {
    float fissure = 1.-smoothstep(.002,.047,abs(m-.48));
    base = tint * (.32+smoothstep(.3,.68,m)*.86+fissure*.19) + cloud*.22;
  }
  float diffuse = smoothstep(-.46,.75,sun+.24*(rock-.5));
  vec3 shade = vec3(.022,.033,.077)+tint*vec3(.065,.073,.12);
  vec3 color = mix(shade,base,diffuse)*(.89+grain*.14);
  if (kind > 4.5) {
    // Critical work glows through the cracks on the night side.
    float channel = abs(m-.49+.024*sin(5.*swirl+time*.44));
    float hot = 1.-smoothstep(.002,.018,channel);
    float halo = exp(-26.*channel);
    float surge = .66+.32*sin(time*1.3+detail*19.+p.y*4.);
    color *= .64;
    color += surge * (vec3(1.,.56,.21)*hot + tint*halo*.85);
  }
  color += tint * pow(fresnel,2.25) * (.49+.85*diffuse);
  color += mix(tint,vec3(1),.64)*pow(fresnel,5.)*(.25+diffuse);
  color += pow(max(0.,dot(n,normalize(lightDir+vec3(0,0,1)))),9.) * (.1+cloud*.13);
  gl_FragColor = vec4(color * (.87+strength*.16),1.);
}`;

export const ringVertex = /* glsl */`
varying float distanceToCenter;
varying vec2 ringPoint;
void main(){
  distanceToCenter = length(position.xy);
  ringPoint = position.xy;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.);
}`;
export const ringFragment = /* glsl */`
uniform vec3 tint;
varying float distanceToCenter;
varying vec2 ringPoint;
void main(){
  float r = distanceToCenter;
  float bands = .56 + .21*sin(34.*r) + .12*sin(104.*r) + .14*sin(260.*r);
  bands *= smoothstep(1.20,1.37,r) * (1.-smoothstep(1.83,2.08,r));
  bands *= 1.-.93*smoothstep(1.67,1.69,r)*(1.-smoothstep(1.74,1.76,r));
  float shadow = 1.-smoothstep(.0,.9,ringPoint.x)*smoothstep(.0,.8,ringPoint.y)*.76;
  gl_FragColor = vec4(mix(tint,vec3(1.),.24)*shadow,bands);
}`;

export const pathVertex = /* glsl */`
attribute float along;
varying float vAlong;
void main(){
  vAlong = along;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.);
}`;
export const pathFragment = /* glsl */`
uniform vec3 tint;
uniform float time;
uniform float opacity;
uniform float speed;
varying float vAlong;
void main(){
  float cursor = fract(vAlong-time*speed);
  float pulse = smoothstep(.86,1.,cursor);
  gl_FragColor = vec4(mix(tint,vec3(1.),pulse*.8),opacity*(.57 + pulse*1.8));
}`;

export const starVertex = /* glsl */`
attribute float size;
attribute float phase;
uniform float time;
uniform float pixelRatio;
varying float intensity;
void main(){
  intensity = .45+.25*sin(phase + time*.65);
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.);
  gl_PointSize = size*pixelRatio;
}`;

export const starFragment = /* glsl */`
varying float intensity;
void main(){
  float r = length(gl_PointCoord-.5);
  gl_FragColor = vec4(.73,.85,1., intensity*(1.-smoothstep(.0,.5,r)));
}`;

export const coronaVertex = /* glsl */`
varying vec2 surface;
void main(){
  surface = position.xy;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.);
}`;

export const coronaFragment = /* glsl */`
uniform vec3 tint;
uniform float strength;
varying vec2 surface;
void main() {
  float radius = length(surface);
  vec2 sun = vec2(-.63,.78);
  float scatter = max(0.,dot(normalize(surface),sun));
  float limb = max(0.,radius-1.);
  float rim = exp(-limb*17.)*(.40+.52*scatter);
  float haze = exp(-limb*3.9)*(.085+strength*.06);
  float flare = exp(-28.*abs(surface.y-.78)-2.3*abs(surface.x+.63));
  gl_FragColor = vec4(mix(tint,vec3(1.),.32*scatter),rim+haze+.42*flare);
}`;

// A soft filament, a narrow core and an asymmetric wave travelling from a
// parent towards each child. UV.x follows the arc length, not screen X.
export const ribbonVertex = /* glsl */`
varying vec2 vUv;
void main(){
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.);
}`;
export const ribbonFragment = /* glsl */`
uniform vec3 tint;
uniform float time;
uniform float opacity;
uniform float phase;
uniform vec3 destination;
uniform float stepIndex;
uniform float arcLength;
varying vec2 vUv;
void main(){
  float u = vUv.x;
  float d = abs(vUv.y*2.-1.);
  float sweep = fract(u - time*.29 + phase);
  float comet = pow(sweep, 13.)*(1.-smoothstep(.977,1.,sweep));
  float spine = 1.-smoothstep(0.,.14,d);
  float fog = exp(-4.*d)*(1.-d);
  if(stepIndex>=0.) {
    // A train of directional sparks flows from one time block to the next.
    float dash=fract(u*arcLength/45.-time*.85-stepIndex*.15);
    float crest=smoothstep(.08,.92,dash)*(1.-smoothstep(.94,1.,dash));
    float beam=1.-smoothstep(.025,.19,d);
    vec3 ink=mix(tint,destination,smoothstep(.1,.9,u));
    gl_FragColor=vec4(mix(ink,vec3(1.),crest*.5),(.36+.64*crest)*beam+fog*(.21+.64*crest));
    return;
  }
  float light = spine*.55+.29*fog+comet*(spine+.82*fog);
  gl_FragColor = vec4(mix(tint,vec3(1.),.56*comet), light*opacity);
}`;
