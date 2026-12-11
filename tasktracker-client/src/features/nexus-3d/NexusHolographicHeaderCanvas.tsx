import { useEffect, useMemo, useRef } from "react";
import { Canvas, useFrame } from "@react-three/fiber";
import * as THREE from "three";
import { hologramPrismFragment, hologramPrismVertex } from "./shaders";
import type { Task } from "../../types/task";

const STATUS_HEX: Record<Task["status"], [string, string]> = {
  Pending: ["#64748b", "#94a3b8"],
  InProgress: ["#0891b2", "#22d3ee"],
  InReview: ["#7c3aed", "#a78bfa"],
  Completed: ["#059669", "#34d399"],
  Cancelled: ["#be123c", "#fb7185"],
};

function StatusCrystal({
  status,
  progress,
  reduced,
}: {
  status: Task["status"];
  progress: number;
  reduced: boolean;
}) {
  const meshRef = useRef<THREE.Mesh>(null);
  const ringRef = useRef<THREE.Mesh>(null);
  const matRef = useRef<THREE.ShaderMaterial>(null);
  const [baseHex, rimHex] = STATUS_HEX[status] ?? STATUS_HEX.Pending;

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(baseHex) },
      uRimColor: { value: new THREE.Color(rimHex) },
      uOpacity: { value: 0.42 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(baseHex);
      (matRef.current.uniforms.uRimColor.value as THREE.Color).set(rimHex);
    }
  }, [baseHex, rimHex]);

  useFrame((_, delta) => {
    if (reduced) return;
    if (matRef.current) {
      matRef.current.uniforms.uTime.value += Math.min(delta, 0.05);
    }
    if (meshRef.current) {
      meshRef.current.rotation.y += delta * 0.55;
      meshRef.current.rotation.x = Math.sin((matRef.current?.uniforms.uTime.value ?? 0) * 0.8) * 0.18;
    }
    if (ringRef.current) {
      ringRef.current.rotation.z -= delta * 0.35;
    }
  });

  const arc = Math.max(0.25, Math.min(1, progress)) * Math.PI * 2;

  return (
    <>
      <ambientLight intensity={0.9} />
      <directionalLight position={[3, 4, 3]} intensity={1.1} />
      <mesh ref={meshRef}>
        <octahedronGeometry args={[0.82, 0]} />
        <shaderMaterial
          ref={matRef}
          vertexShader={hologramPrismVertex}
          fragmentShader={hologramPrismFragment}
          uniforms={initialUniforms}
          transparent
        />
      </mesh>
      <mesh ref={ringRef} rotation={[Math.PI / 2.6, 0.2, 0]}>
        <torusGeometry args={[1.22, 0.04, 12, 48, arc]} />
        <meshStandardMaterial color={rimHex} emissive={rimHex} emissiveIntensity={0.65} />
      </mesh>
    </>
  );
}

export default function NexusHolographicHeaderCanvas({
  status,
  progress,
  reduced,
}: {
  status: Task["status"];
  progress: number;
  reduced: boolean;
}) {
  return (
    <Canvas
      frameloop={reduced ? "demand" : "always"}
      dpr={[1, 1.5]}
      camera={{ position: [0, 0, 3.3], fov: 42 }}
      gl={{ alpha: true, antialias: true }}
    >
      <StatusCrystal status={status} progress={progress} reduced={reduced} />
    </Canvas>
  );
}
