import { useEffect, useMemo, useRef } from "react";
import { useFrame } from "@react-three/fiber";
import * as THREE from "three";
import { energyStreamFragment, energyStreamVertex } from "../shaders";

export default function WorkflowRouteMesh({
  points,
  color = "#22d3ee",
  highlighted = false,
  speed = 0.65,
  radius = 0.032,
  reduced = false,
  pulseOffset = 0,
}: {
  points: [number, number, number][];
  color?: string;
  highlighted?: boolean;
  speed?: number;
  radius?: number;
  reduced?: boolean;
  pulseOffset?: number;
}) {
  const matRef = useRef<THREE.ShaderMaterial>(null);
  const pulseRef = useRef<THREE.Mesh>(null);
  const progressRef = useRef(pulseOffset % 1);

  const { curve, tubeGeo } = useMemo(() => {
    const vectors = points.map((p) => new THREE.Vector3(p[0], p[1], p[2]));
    const c = new THREE.CatmullRomCurve3(vectors);
    const geo = new THREE.TubeGeometry(c, 36, highlighted ? radius * 1.45 : radius, 8, false);
    return { curve: c, tubeGeo: geo };
  }, [points, highlighted, radius]);

  useEffect(() => {
    return () => {
      tubeGeo.dispose();
    };
  }, [tubeGeo]);

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(color) },
      uHighlight: { value: highlighted ? 1 : 0 },
      uSpeed: { value: speed },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(color);
      matRef.current.uniforms.uHighlight.value = highlighted ? 1 : 0;
      matRef.current.uniforms.uSpeed.value = highlighted ? speed * 1.45 : speed;
    }
  }, [color, highlighted, speed]);

  useFrame((_, delta) => {
    if (reduced) return;
    const dt = Math.min(delta, 0.05);
    if (matRef.current) {
      matRef.current.uniforms.uTime.value += dt;
    }
    if (pulseRef.current) {
      progressRef.current = (progressRef.current + dt * (highlighted ? speed * 0.52 : speed * 0.34)) % 1;
      const pt = curve.getPointAt(progressRef.current);
      pulseRef.current.position.copy(pt);
    }
  });

  const initialPoint = useMemo(() => curve.getPointAt(pulseOffset % 1), [curve, pulseOffset]);

  return (
    <group>
      <mesh geometry={tubeGeo}>
        <shaderMaterial
          ref={matRef}
          vertexShader={energyStreamVertex}
          fragmentShader={energyStreamFragment}
          uniforms={initialUniforms}
          transparent
          depthWrite={false}
        />
      </mesh>
      <mesh ref={pulseRef} position={initialPoint}>
        <sphereGeometry args={[highlighted ? radius * 2.6 : radius * 1.9, 10, 10]} />
        <meshBasicMaterial color={color} transparent opacity={highlighted ? 0.95 : 0.72} />
      </mesh>
    </group>
  );
}
