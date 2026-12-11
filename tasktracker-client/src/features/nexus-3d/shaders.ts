export const auroraBackdropVertex = /* glsl */ `
  varying vec2 vUv;
  void main() {
    vUv = uv;
    gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
  }
`;

export const auroraBackdropFragment = /* glsl */ `
  uniform float uTime;
  uniform vec2 uPointer;
  uniform float uDark;
  uniform float uMood;
  varying vec2 vUv;

  void main() {
    vec2 uv = vUv;
    vec2 center = uv - 0.5 + uPointer * 0.06;

    float wave1 = sin(uv.x * 3.8 + uTime * 0.22 + uMood * 1.4) * cos(uv.y * 2.9 - uTime * 0.18);
    float wave2 = sin((uv.x + uv.y) * 4.5 - uTime * 0.16) * 0.5;
    float nebula = smoothstep(-0.6, 0.9, wave1 + wave2);

    float radial = 1.0 - smoothstep(0.05, 0.95, length(center * vec2(1.15, 0.9)));

    vec3 darkBase = vec3(0.02, 0.028, 0.052);
    vec3 darkCyan = vec3(0.03, 0.24, 0.34);
    vec3 darkViolet = vec3(0.14, 0.09, 0.28);

    vec3 lightBase = vec3(0.935, 0.955, 0.98);
    vec3 lightCyan = vec3(0.74, 0.88, 0.97);
    vec3 lightTeal = vec3(0.76, 0.93, 0.91);

    vec3 base = mix(lightBase, darkBase, uDark);
    vec3 glowA = mix(lightCyan, darkCyan, uDark);
    vec3 glowB = mix(lightTeal, darkViolet, uDark);

    vec3 color = mix(base, glowA, nebula * 0.55 * radial);
    color = mix(color, glowB, (1.0 - nebula) * 0.42 * radial);

    // Subtle spatial coordinate grid lines
    vec2 grid = abs(fract(uv * vec2(18.0, 11.0) - 0.5) - 0.5) / fwidth(uv * vec2(18.0, 11.0));
    float line = 1.0 - min(min(grid.x, grid.y), 1.0);
    float gridAlpha = mix(0.04, 0.075, uDark) * radial;
    vec3 gridColor = mix(vec3(0.1, 0.42, 0.65), vec3(0.15, 0.82, 0.93), uDark);
    color = mix(color, gridColor, line * gridAlpha);

    gl_FragColor = vec4(color, 1.0);
  }
`;

export const hologramPrismVertex = /* glsl */ `
  varying vec3 vNormal;
  varying vec3 vViewPos;
  varying vec2 vUv;

  void main() {
    vUv = uv;
    vec4 mvPosition = modelViewMatrix * vec4(position, 1.0);
    vNormal = normalize(normalMatrix * normal);
    vViewPos = -mvPosition.xyz;
    gl_Position = projectionMatrix * mvPosition;
  }
`;

export const hologramPrismFragment = /* glsl */ `
  uniform float uTime;
  uniform vec3 uColor;
  uniform vec3 uRimColor;
  uniform float uOpacity;
  varying vec3 vNormal;
  varying vec3 vViewPos;
  varying vec2 vUv;

  void main() {
    vec3 normal = normalize(vNormal);
    vec3 viewDir = normalize(vViewPos);
    float fresnel = pow(1.0 - max(dot(normal, viewDir), 0.0), 2.4);

    float scanline = 0.88 + 0.12 * sin(vUv.y * 42.0 - uTime * 2.4);
    vec3 col = mix(uColor, uRimColor, fresnel * 0.85) * scanline;
    float alpha = clamp(uOpacity + fresnel * 0.48, 0.16, 0.96);

    gl_FragColor = vec4(col, alpha);
  }
`;
