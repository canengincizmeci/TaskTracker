import { useEffect, useRef } from "react";
import { useFrame, useThree } from "@react-three/fiber";
import { OrbitControls } from "@react-three/drei";
import type { OrbitControls as OrbitControlsImpl } from "three-stdlib";
import * as THREE from "three";

export default function CameraRig({
  targetPosition,
  lookAt,
  focusTrigger,
  reduced,
  minDistance = 4,
  maxDistance = 24,
  embedded = false,
}: {
  targetPosition: [number, number, number];
  lookAt: [number, number, number];
  focusTrigger: string;
  reduced: boolean;
  minDistance?: number;
  maxDistance?: number;
  embedded?: boolean;
}) {
  const { camera } = useThree();
  const controlsRef = useRef<OrbitControlsImpl>(null);
  const animatingRef = useRef(true);
  const desiredPos = useRef(new THREE.Vector3(...targetPosition));
  const desiredLook = useRef(new THREE.Vector3(...lookAt));

  useEffect(() => {
    desiredPos.current.set(...targetPosition);
    desiredLook.current.set(...lookAt);
    if (reduced) {
      camera.position.copy(desiredPos.current);
      if (controlsRef.current) {
        controlsRef.current.target.copy(desiredLook.current);
        controlsRef.current.update();
      }
      animatingRef.current = false;
    } else {
      animatingRef.current = true;
    }
  }, [targetPosition, lookAt, focusTrigger, reduced, camera]);

  useFrame((_, delta) => {
    if (!animatingRef.current || reduced) return;
    const alpha = 1 - Math.exp(-Math.min(delta, 0.05) * 4.5);
    camera.position.lerp(desiredPos.current, alpha);
    if (controlsRef.current) {
      controlsRef.current.target.lerp(desiredLook.current, alpha);
      controlsRef.current.update();
    }
    if (
      camera.position.distanceTo(desiredPos.current) < 0.04 &&
      (!controlsRef.current || controlsRef.current.target.distanceTo(desiredLook.current) < 0.04)
    ) {
      animatingRef.current = false;
    }
  });

  return (
    <OrbitControls
      ref={controlsRef}
      enableDamping
      enablePan={!embedded}
      enableZoom={!embedded}
      dampingFactor={0.08}
      minDistance={minDistance}
      maxDistance={maxDistance}
      maxPolarAngle={Math.PI / 2.04}
      onStart={() => {
        animatingRef.current = false;
      }}
    />
  );
}
