import { useEffect, useMemo, useRef } from "react";
import { Canvas, useFrame } from "@react-three/fiber";
import * as THREE from "three";
import { auroraBackdropFragment, auroraBackdropVertex } from "./shaders";

function AuroraPlane({ isDark, mood, reduced }: { isDark: boolean; mood: number; reduced: boolean }) {
  const pointerRef = useRef(new THREE.Vector2(0, 0));
  const materialRef = useRef<THREE.ShaderMaterial>(null);

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uPointer: { value: new THREE.Vector2(0, 0) },
      uDark: { value: isDark ? 1 : 0 },
      uMood: { value: mood },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (materialRef.current) {
      materialRef.current.uniforms.uDark.value = isDark ? 1 : 0;
    }
  }, [isDark]);

  useEffect(() => {
    if (materialRef.current) {
      materialRef.current.uniforms.uMood.value = mood;
    }
  }, [mood]);

  useEffect(() => {
    if (reduced) return;
    const onMove = (e: PointerEvent) => {
      const nx = (e.clientX / Math.max(window.innerWidth, 1)) * 2 - 1;
      const ny = -(e.clientY / Math.max(window.innerHeight, 1)) * 2 + 1;
      pointerRef.current.set(nx, ny);
    };
    window.addEventListener("pointermove", onMove, { passive: true });
    return () => window.removeEventListener("pointermove", onMove);
  }, [reduced]);

  useFrame((_, delta) => {
    if (reduced || !materialRef.current) return;
    materialRef.current.uniforms.uTime.value += Math.min(delta, 0.05);
    (materialRef.current.uniforms.uPointer.value as THREE.Vector2).lerp(pointerRef.current, 0.06);
  });

  return (
    <mesh position={[0, 0, -2]}>
      <planeGeometry args={[16, 10]} />
      <shaderMaterial
        ref={materialRef}
        vertexShader={auroraBackdropVertex}
        fragmentShader={auroraBackdropFragment}
        uniforms={initialUniforms}
        depthWrite={false}
      />
    </mesh>
  );
}

function LightMotes({ isDark, reduced }: { isDark: boolean; reduced: boolean }) {
  const pointsRef = useRef<THREE.Points>(null);

  const positions = useMemo(() => {
    const count = 48;
    const arr = new Float32Array(count * 3);
    for (let i = 0; i < count; i++) {
      const angle = i * 2.39996;
      const radius = 1.2 + (i % 7) * 0.65;
      arr[i * 3] = Math.cos(angle) * radius * 1.4;
      arr[i * 3 + 1] = ((i % 9) - 4) * 0.6;
      arr[i * 3 + 2] = -0.6 - (i % 5) * 0.35;
    }
    return arr;
  }, []);

  useFrame((_, delta) => {
    if (reduced || !pointsRef.current) return;
    pointsRef.current.rotation.y += delta * 0.03;
  });

  return (
    <points ref={pointsRef}>
      <bufferGeometry>
        <bufferAttribute attach="attributes-position" args={[positions, 3]} />
      </bufferGeometry>
      <pointsMaterial
        size={0.045}
        color={isDark ? "#38bdf8" : "#0284c7"}
        transparent
        opacity={isDark ? 0.55 : 0.35}
        sizeAttenuation
      />
    </points>
  );
}

export default function NexusAmbientCanvas({
  isDark,
  mood,
  reduced,
}: {
  isDark: boolean;
  mood: number;
  reduced: boolean;
}) {
  return (
    <Canvas
      frameloop={reduced ? "demand" : "always"}
      dpr={[1, 1.25]}
      camera={{ position: [0, 0, 4.5], fov: 50 }}
      gl={{ antialias: false, powerPreference: "low-power" }}
    >
      <AuroraPlane isDark={isDark} mood={mood} reduced={reduced} />
      <LightMotes isDark={isDark} reduced={reduced} />
    </Canvas>
  );
}
