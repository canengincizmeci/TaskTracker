import { useEffect, useMemo, useRef } from "react";
import { Canvas, useFrame, useThree, type ThreeEvent } from "@react-three/fiber";
import { Color, MathUtils, PlaneGeometry, ShaderMaterial } from "three";
import type { WorkspaceFlow } from "./NexusWorkspaceStage";
import VisibleFrames from "./engine/VisibleFrames";

type FlowCanvasProps = {
  flows: WorkspaceFlow[];
  reduced: boolean;
  onSelect: (flow: WorkspaceFlow) => void;
  onPreview: (flow?: WorkspaceFlow) => void;
};

const vertex = `
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.);
}
`;

const fragment = `
varying vec2 vUv;
uniform float uTime, uHighlight, uSeed;
uniform vec3 uColor;
void main() {
  float t = vUv.x;
  float y = abs(vUv.y-.5)*2.;
  float line = 1.-smoothstep(.03,.17,y);
  float sheath = 1.-smoothstep(.25,.48,y);
  float strands = .5+.5*cos(32.*y+t*3.);
  float path = fract(t-uTime*(.12+.03*sin(uSeed))+uSeed);
  float comet = pow(path,18.) * (1.-smoothstep(.98,1.,path)) * exp(-4.*y*y);
  float node = exp(-42.*min(t,1.-t)) * (1.-smoothstep(.1,.85,y));
  float intensity = .15*sheath + .38*strands*sheath + .45*line + .53*comet + .42*node;
  float glow = (.2+.38*comet+.55*node)*pow(1.-y,2.);
  vec3 color = mix(uColor, vec3(1.), clamp(.45*line+.6*comet+.57*node,0.,1.));
  gl_FragColor = vec4(color,(intensity+glow)*uHighlight);
  #include <colorspace_fragment>
}
`;

function Ribbon({ flow, reduced, onSelect, onPreview }: Omit<FlowCanvasProps, "flows"> & { flow: WorkspaceFlow }) {
  const { start, end, count, color, highlighted } = flow;
  const size = useThree(state => state.size);
  const surface = useRef<ShaderMaterial>(null);
  const uniforms = useMemo(() => ({
    uTime: { value: 0 },
    uHighlight: { value: highlighted ? 1 : .12 },
    uColor: { value: new Color(color) },
    uSeed: { value: start * 3.31 + end * 7.17 },
  }), [color, highlighted, start, end]);

  // Build the hit surface from the same vertices as the lit ribbon, so
  // crossing a path with the mouse and pressing it selects the exact pair.
  const geometry = useMemo(() => {
    const strip = new PlaneGeometry(1, 1, 72, 1);
    const points = strip.attributes.position;
    const thickness = Math.min(32, 13 + 4 * Math.sqrt(count));
    for (let i = 0; i < points.count; i++) {
      const x = points.getX(i);
      const t = MathUtils.smoothstep(x + .5, 0, 1);
      const height = (.5 - MathUtils.lerp(start, end, t)) * size.height;
      points.setXYZ(i, x * size.width, height + points.getY(i) * thickness, Math.sin(t * Math.PI) * start * 6);
    }
    return strip;
  }, [count, start, end, size.width, size.height]);

  useEffect(() => () => geometry.dispose(), [geometry]);

  useFrame(({ clock }) => {
    if (surface.current && !reduced) surface.current.uniforms.uTime.value = clock.elapsedTime;
  });

  const hover = (event: ThreeEvent<PointerEvent>) => {
    event.stopPropagation();
    onPreview(flow);
  };

  return (
    <mesh geometry={geometry} onPointerOver={hover} onPointerOut={() => onPreview(undefined)}
      onClick={event => { event.stopPropagation(); onSelect(flow); }} renderOrder={highlighted ? 2 : 1}>
      <shaderMaterial ref={surface} vertexShader={vertex} fragmentShader={fragment}
        uniforms={uniforms} transparent depthWrite={false} />
    </mesh>
  );
}

export default function NexusWorkspaceStageCanvas({ flows, ...props }: FlowCanvasProps) {
  return (
    <Canvas orthographic dpr={[1, 1.5]} frameloop="demand" camera={{ position: [0, 0, 100], zoom: 1 }}
      gl={{ alpha: true, antialias: true }}>
      <VisibleFrames reduced={props.reduced} />
      {flows.map(flow => <Ribbon key={flow.key} flow={flow} {...props} />)}
    </Canvas>
  );
}
