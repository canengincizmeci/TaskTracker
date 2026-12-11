import { useEffect, useMemo, useRef } from "react";
import { Canvas, useFrame } from "@react-three/fiber";
import * as THREE from "three";
import { formatDate } from "../../i18n/format";
import { useLocale } from "../../i18n/localeContext";
import { useUiText } from "../../i18n/uiText";
import type { TaskPriority } from "../../types/CreateTaskRequest";
import type { TaskCreationFormValue } from "../../types/taskCreationForm";
import { taskPriorityLabel } from "../../utils/taskDisplay";
import CameraRig from "./engine/CameraRig";
import { hologramPrismFragment, hologramPrismVertex, spatialRingFragment, spatialRingVertex } from "./shaders";

const PRIORITY_COLORS: Record<TaskPriority, { primary: string; rim: string; scale: number }> = {
  Low: { primary: "#64748b", rim: "#94a3b8", scale: 0.86 },
  Medium: { primary: "#0891b2", rim: "#22d3ee", scale: 1.0 },
  High: { primary: "#7c3aed", rim: "#a78bfa", scale: 1.15 },
  Critical: { primary: "#e11d48", rim: "#fb7185", scale: 1.28 },
};

function isUrgentDue(dueDate: string | null): boolean {
  if (!dueDate) return false;
  const [y, m, d] = dueDate.split("-").map(Number);
  if (!y || !m || !d) return false;
  const due = new Date(y, m - 1, d);
  const now = new Date();
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  const diffDays = (due.getTime() - today.getTime()) / (1000 * 60 * 60 * 24);
  return diffDays <= 3;
}

function ForgeCore({
  priority,
  readiness,
  hasCategory,
  hasDueDate,
  urgentDue,
  mlConsentGranted,
  submitting,
  reduced,
}: {
  priority: TaskPriority;
  readiness: number;
  hasCategory: boolean;
  hasDueDate: boolean;
  urgentDue: boolean;
  mlConsentGranted: boolean;
  submitting: boolean;
  reduced: boolean;
}) {
  const groupRef = useRef<THREE.Group>(null);
  const crystalRef = useRef<THREE.Mesh>(null);
  const outerRingRef = useRef<THREE.Mesh>(null);
  const innerRingRef = useRef<THREE.Mesh>(null);
  const baseMatRef = useRef<THREE.ShaderMaterial>(null);
  const prismMatRef = useRef<THREE.ShaderMaterial>(null);

  const spec = PRIORITY_COLORS[priority];

  const octaGeo = useMemo(() => new THREE.OctahedronGeometry(0.9, 0), []);
  const icoGeo = useMemo(() => new THREE.IcosahedronGeometry(0.94, 0), []);
  const dodecaGeo = useMemo(() => new THREE.DodecahedronGeometry(0.96, 0), []);

  useEffect(() => {
    return () => {
      octaGeo.dispose();
      icoGeo.dispose();
      dodecaGeo.dispose();
    };
  }, [octaGeo, icoGeo, dodecaGeo]);

  const activeGeo = priority === "Low" ? octaGeo : priority === "Medium" ? icoGeo : dodecaGeo;

  const initialPrismUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(spec.primary) },
      uRimColor: { value: new THREE.Color(spec.rim) },
      uOpacity: { value: 0.35 + readiness * 0.35 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  const initialBaseUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(spec.rim) },
      uActive: { value: 1 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (prismMatRef.current) {
      (prismMatRef.current.uniforms.uColor.value as THREE.Color).set(spec.primary);
      (prismMatRef.current.uniforms.uRimColor.value as THREE.Color).set(spec.rim);
      prismMatRef.current.uniforms.uOpacity.value = 0.32 + readiness * 0.42;
    }
    if (baseMatRef.current) {
      (baseMatRef.current.uniforms.uColor.value as THREE.Color).set(spec.rim);
    }
  }, [spec.primary, spec.rim, readiness]);

  useFrame((state, delta) => {
    const dt = Math.min(delta, 0.05);
    const speedMult = submitting ? 3.2 : priority === "Critical" ? 1.55 : priority === "High" ? 1.25 : 0.85;

    if (!reduced) {
      if (prismMatRef.current) prismMatRef.current.uniforms.uTime.value += dt * speedMult;
      if (baseMatRef.current) baseMatRef.current.uniforms.uTime.value += dt * speedMult;

      if (crystalRef.current) {
        crystalRef.current.rotation.y += dt * 0.55 * speedMult;
        crystalRef.current.rotation.x = Math.sin(state.clock.elapsedTime * 0.7) * 0.14;
      }
      if (outerRingRef.current) {
        outerRingRef.current.rotation.z += dt * 0.45 * speedMult;
      }
      if (innerRingRef.current) {
        innerRingRef.current.rotation.z -= dt * 0.65 * speedMult;
      }
      if (groupRef.current) {
        const surge = submitting ? 1.16 : spec.scale * (0.9 + readiness * 0.14);
        groupRef.current.scale.lerp(new THREE.Vector3(surge, surge, surge), dt * 6);
        groupRef.current.position.y = submitting
          ? Math.sin(state.clock.elapsedTime * 8) * 0.12 + 0.35
          : Math.sin(state.clock.elapsedTime * 1.4) * 0.08 + 0.15;
      }
    }
  });

  const ringColor = urgentDue ? "#fb7185" : hasDueDate ? "#fbbf24" : spec.rim;

  return (
    <group>
      <group ref={groupRef} scale={spec.scale}>
        <mesh ref={crystalRef} geometry={activeGeo}>
          <shaderMaterial
            ref={prismMatRef}
            vertexShader={hologramPrismVertex}
            fragmentShader={hologramPrismFragment}
            uniforms={initialPrismUniforms}
            transparent
          />
        </mesh>

        {(hasCategory || priority === "High" || priority === "Critical") && (
          <mesh ref={outerRingRef} rotation={[Math.PI / 2.2, 0.25, 0]}>
            <torusGeometry args={[1.45, 0.024, 12, 56]} />
            <meshStandardMaterial
              color={spec.rim}
              emissive={spec.rim}
              emissiveIntensity={hasCategory ? 0.85 : 0.45}
            />
          </mesh>
        )}

        {(hasDueDate || priority === "Critical") && (
          <mesh ref={innerRingRef} rotation={[-Math.PI / 2.8, 0.4, 0]}>
            <torusGeometry args={[1.72, urgentDue ? 0.032 : 0.02, 12, 64]} />
            <meshStandardMaterial
              color={ringColor}
              emissive={ringColor}
              emissiveIntensity={urgentDue ? 1.1 : 0.7}
            />
          </mesh>
        )}

        {mlConsentGranted && (
          <mesh position={[0, 1.35, 0]}>
            <octahedronGeometry args={[0.14, 0]} />
            <meshStandardMaterial color="#34d399" emissive="#34d399" emissiveIntensity={0.9} />
          </mesh>
        )}
      </group>

      <mesh position={[0, -1.35, 0]} rotation={[-Math.PI / 2, 0, 0]}>
        <planeGeometry args={[4.4, 4.4]} />
        <shaderMaterial
          ref={baseMatRef}
          vertexShader={spatialRingVertex}
          fragmentShader={spatialRingFragment}
          uniforms={initialBaseUniforms}
          transparent
          depthWrite={false}
        />
      </mesh>
    </group>
  );
}

export default function NexusTaskForgeCanvas({
  draft,
  submitting,
  reduced,
}: {
  draft: TaskCreationFormValue;
  submitting: boolean;
  reduced: boolean;
}) {
  const ui = useUiText();
  const { language } = useLocale();

  const hasTitle = draft.title.trim().length > 0;
  const hasDesc = draft.description.trim().length > 0;
  const hasCategory = draft.category.trim().length > 0;
  const hasDueDate = Boolean(draft.dueDate);
  const urgentDue = isUrgentDue(draft.dueDate);
  const filledSteps = [hasTitle, hasDesc, hasCategory].filter(Boolean).length;
  const readiness = filledSteps / 3;
  const readinessPct = Math.round(readiness * 100);

  return (
    <div className="nx-forge-stage" aria-label={ui("nexus.forgePreview")}>
      <div className="nx-forge-canvas-wrap">
        <Canvas
          dpr={[1, 1.6]}
          camera={{ position: [0, 1.4, 5.2], fov: 42 }}
          gl={{ alpha: true, antialias: true, powerPreference: "high-performance" }}
        >
          <ambientLight intensity={0.85} />
          <directionalLight position={[4, 6, 5]} intensity={1.15} />
          <ForgeCore
            priority={draft.priority}
            readiness={readiness}
            hasCategory={hasCategory}
            hasDueDate={hasDueDate}
            urgentDue={urgentDue}
            mlConsentGranted={draft.mlConsentGranted}
            submitting={submitting}
            reduced={reduced}
          />
          <CameraRig
            targetPosition={[0, 1.25, 5.1]}
            lookAt={[0, 0, 0]}
            focusTrigger={draft.priority}
            reduced={reduced}
            minDistance={3.2}
            maxDistance={9}
          />
        </Canvas>
      </div>

      <div className="nx-forge-readout">
        <div className="nx-forge-readout__header">
          <span className="nx-core-eyebrow">
            <span className="nx-core-pulse" aria-hidden="true" />
            {ui("nexus.forgeBlueprint")}
          </span>
          <span className="nx-forge-readout__pct">{readinessPct}%</span>
        </div>

        <h2 className="nx-forge-readout__title">
          {hasTitle ? draft.title.trim() : ui("nexus.forgeUntitled")}
        </h2>

        <div className="nx-forge-readout__chips">
          <span className="nx-stage-pill nx-stage-pill--current">
            {ui("common.priority")}: {taskPriorityLabel(draft.priority, ui)}
          </span>
          <span className="nx-stage-pill">
            {ui("common.category")}: {hasCategory ? draft.category.trim() : "—"}
          </span>
          <span className="nx-stage-pill">
            {ui("common.due")}: {draft.dueDate ? formatDate(draft.dueDate, { dateStyle: "medium" }, language) : "—"}
          </span>
        </div>
      </div>
    </div>
  );
}
