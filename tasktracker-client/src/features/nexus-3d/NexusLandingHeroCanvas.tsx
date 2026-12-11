import { useMemo, useRef } from "react";
import { Canvas, useFrame } from "@react-three/fiber";
import * as THREE from "three";
import { hologramPrismFragment, hologramPrismVertex } from "./shaders";

function HolographicNotebookArtifact({ isDark, reduced }: { isDark: boolean; reduced: boolean }) {
  const groupRef = useRef<THREE.Group>(null);
  const ringRef = useRef<THREE.Mesh>(null);
  const matRef = useRef<THREE.ShaderMaterial>(null);

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(isDark ? "#0891b2" : "#0284c7") },
      uRimColor: { value: new THREE.Color(isDark ? "#22d3ee" : "#38bdf8") },
      uOpacity: { value: 0.34 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useFrame((_, delta) => {
    if (reduced) return;
    if (matRef.current) {
      matRef.current.uniforms.uTime.value += Math.min(delta, 0.05);
    }
    const t = matRef.current?.uniforms.uTime.value ?? 0;
    if (groupRef.current) {
      groupRef.current.rotation.y = Math.sin(t * 0.45) * 0.28 + 0.35;
      groupRef.current.rotation.x = Math.cos(t * 0.35) * 0.08 + 0.22;
      groupRef.current.position.y = Math.sin(t * 0.9) * 0.12;
    }
    if (ringRef.current) {
      ringRef.current.rotation.z += delta * 0.28;
    }
  });

  const shards: Array<[number, number, number, string]> = [
    [-2.1, 0.85, 0.4, "#22d3ee"],
    [2.15, -0.55, 0.6, "#a78bfa"],
    [-1.6, -1.05, -0.3, "#34d399"],
    [1.75, 1.1, -0.2, "#fbbf24"],
  ];

  return (
    <>
      <ambientLight intensity={0.9} />
      <directionalLight position={[4, 6, 5]} intensity={1.15} />
      <pointLight position={[-4, -2, 3]} intensity={0.7} color="#a78bfa" />

      <group ref={groupRef}>
        {/* Back glass folio layer */}
        <mesh position={[-0.14, -0.06, -0.28]}>
          <boxGeometry args={[2.5, 3.1, 0.06]} />
          <meshStandardMaterial color={isDark ? "#1e293b" : "#cbd5e1"} transparent opacity={0.45} roughness={0.2} metalness={0.4} />
        </mesh>

        {/* Middle holographic layer */}
        <mesh position={[0, 0, 0]}>
          <boxGeometry args={[2.55, 3.15, 0.06]} />
          <shaderMaterial
            ref={matRef}
            vertexShader={hologramPrismVertex}
            fragmentShader={hologramPrismFragment}
            uniforms={initialUniforms}
            transparent
          />
        </mesh>

        {/* Front luminous binding bar */}
        <mesh position={[-1.24, 0, 0.06]}>
          <boxGeometry args={[0.1, 3.15, 0.14]} />
          <meshStandardMaterial color="#22d3ee" emissive="#22d3ee" emissiveIntensity={0.85} />
        </mesh>

        {/* Orbital progress halo */}
        <mesh ref={ringRef} rotation={[Math.PI / 2.4, 0.25, 0]}>
          <torusGeometry args={[2.15, 0.032, 12, 64]} />
          <meshStandardMaterial color="#a78bfa" emissive="#a78bfa" emissiveIntensity={0.65} />
        </mesh>
      </group>

      {shards.map(([x, y, z, color], idx) => (
        <mesh key={idx} position={[x, y, z]} rotation={[0.4, 0.6, 0.2]}>
          <octahedronGeometry args={[0.24, 0]} />
          <meshStandardMaterial color={color} emissive={color} emissiveIntensity={0.55} roughness={0.2} />
        </mesh>
      ))}
    </>
  );
}

export default function NexusLandingHeroCanvas({ isDark, reduced }: { isDark: boolean; reduced: boolean }) {
  return (
    <Canvas
      frameloop={reduced ? "demand" : "always"}
      dpr={[1, 1.5]}
      camera={{ position: [0, 0.2, 6.2], fov: 42 }}
      gl={{ alpha: true, antialias: true }}
    >
      <HolographicNotebookArtifact isDark={isDark} reduced={reduced} />
    </Canvas>
  );
}
