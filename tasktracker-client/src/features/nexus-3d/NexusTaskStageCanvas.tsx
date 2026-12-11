import { useEffect, useMemo, useRef, useState } from "react";
import { Canvas, useFrame } from "@react-three/fiber";
import * as THREE from "three";
import { useUiText } from "../../i18n/uiText";
import { useTaskStatusLabel } from "../../utils/taskDisplay";
import type { SubTask } from "../../types/subTask";
import type { Task } from "../../types/task";
import CameraRig from "./engine/CameraRig";
import WorkflowRouteMesh from "./engine/WorkflowRouteMesh";
import { hologramPrismFragment, hologramPrismVertex, spatialRingFragment, spatialRingVertex } from "./shaders";

const STAGES: Array<Task["status"]> = ["Pending", "InProgress", "InReview", "Completed"];
const STAGE_X: Record<string, number> = {
  Pending: -4.2,
  InProgress: -1.4,
  InReview: 1.4,
  Completed: 4.2,
  Cancelled: 4.2,
};
const STAGE_COLORS: Record<string, string> = {
  Pending: "#94a3b8",
  InProgress: "#22d3ee",
  InReview: "#a78bfa",
  Completed: "#34d399",
  Cancelled: "#fb7185",
};

function StageNode({
  x,
  color,
  isCurrent,
  isPassed,
  reduced,
}: {
  x: number;
  color: string;
  isCurrent: boolean;
  isPassed: boolean;
  reduced: boolean;
}) {
  const meshRef = useRef<THREE.Mesh>(null);
  const matRef = useRef<THREE.ShaderMaterial>(null);

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(color) },
      uRimColor: { value: new THREE.Color(isCurrent ? "#ffffff" : color) },
      uOpacity: { value: isCurrent ? 0.58 : isPassed ? 0.38 : 0.16 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(color);
      (matRef.current.uniforms.uRimColor.value as THREE.Color).set(isCurrent ? "#fbbf24" : color);
      matRef.current.uniforms.uOpacity.value = isCurrent ? 0.58 : isPassed ? 0.38 : 0.18;
    }
  }, [color, isCurrent, isPassed]);

  useFrame((_, delta) => {
    if (reduced) return;
    if (matRef.current) matRef.current.uniforms.uTime.value += Math.min(delta, 0.05);
    if (meshRef.current) meshRef.current.rotation.y += Math.min(delta, 0.05) * (isCurrent ? 0.75 : 0.25);
  });

  return (
    <group position={[x, 0.35, 0]}>
      <mesh ref={meshRef} scale={isCurrent ? 1.24 : 0.88}>
        <octahedronGeometry args={[0.45, 0]} />
        <shaderMaterial
          ref={matRef}
          vertexShader={hologramPrismVertex}
          fragmentShader={hologramPrismFragment}
          uniforms={initialUniforms}
          transparent
        />
      </mesh>
      {isCurrent && (
        <mesh rotation={[Math.PI / 2, 0, 0]}>
          <torusGeometry args={[0.72, 0.025, 10, 36]} />
          <meshBasicMaterial color={color} transparent opacity={0.85} />
        </mesh>
      )}
    </group>
  );
}

function SubTaskBranchNode({
  subTask,
  position,
  selected,
  onSelect,
  reduced,
}: {
  subTask: SubTask;
  position: [number, number, number];
  selected: boolean;
  onSelect: (id: number) => void;
  reduced: boolean;
}) {
  const ref = useRef<THREE.Mesh>(null);
  const [hovered, setHovered] = useState(false);
  const color = STAGE_COLORS[subTask.status] ?? "#22d3ee";

  useFrame((_, delta) => {
    if (reduced || !ref.current) return;
    ref.current.rotation.y += Math.min(delta, 0.05) * 0.6;
  });

  return (
    <mesh
      ref={ref}
      position={position}
      scale={selected || hovered ? 1.22 : 0.92}
      onClick={(e) => {
        e.stopPropagation();
        onSelect(subTask.id);
      }}
      onPointerOver={(e) => {
        e.stopPropagation();
        setHovered(true);
        document.body.style.cursor = "pointer";
      }}
      onPointerOut={() => {
        setHovered(false);
        document.body.style.cursor = "auto";
      }}
    >
      <tetrahedronGeometry args={[0.28, 0]} />
      <meshStandardMaterial
        color={selected ? "#fbbf24" : color}
        emissive={color}
        emissiveIntensity={selected || hovered ? 0.75 : 0.35}
        roughness={0.25}
      />
    </mesh>
  );
}

function StageTransitionBurst({
  x,
  color,
  reduced,
}: {
  x: number;
  color: string;
  reduced: boolean;
}) {
  const matRef = useRef<THREE.ShaderMaterial>(null);
  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(color) },
      uActive: { value: 1 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(color);
      matRef.current.uniforms.uTime.value = 0;
    }
  }, [color, x]);

  useFrame((_, delta) => {
    if (reduced || !matRef.current) return;
    matRef.current.uniforms.uTime.value += Math.min(delta, 0.05) * 2.4;
  });

  return (
    <mesh position={[x, -0.32, 0]} rotation={[-Math.PI / 2, 0, 0]}>
      <planeGeometry args={[2.3, 2.3]} />
      <shaderMaterial
        ref={matRef}
        vertexShader={spatialRingVertex}
        fragmentShader={spatialRingFragment}
        uniforms={initialUniforms}
        transparent
        depthWrite={false}
      />
    </mesh>
  );
}

function ParticipantOrbitals({
  x,
  count,
  reduced,
}: {
  x: number;
  count: number;
  reduced: boolean;
}) {
  const groupRef = useRef<THREE.Group>(null);
  const clamped = Math.min(Math.max(count, 0), 8);

  useFrame((_, delta) => {
    if (reduced || !groupRef.current) return;
    groupRef.current.rotation.y += Math.min(delta, 0.05) * 0.65;
  });

  if (clamped === 0) return null;

  return (
    <group ref={groupRef} position={[x, 0.35, 0]}>
      {Array.from({ length: clamped }).map((_, idx) => {
        const angle = (idx / clamped) * Math.PI * 2;
        const r = 0.98;
        return (
          <mesh key={idx} position={[Math.cos(angle) * r, Math.sin(angle * 2) * 0.14, Math.sin(angle) * r]}>
            <sphereGeometry args={[0.075, 10, 10]} />
            <meshStandardMaterial color="#38bdf8" emissive="#22d3ee" emissiveIntensity={0.85} />
          </mesh>
        );
      })}
    </group>
  );
}

function TaskStageScene({
  status,
  subTasks,
  participants,
  selectedSubTaskId,
  onSelectSubTask,
  reduced,
}: {
  status: Task["status"];
  subTasks: SubTask[];
  participants: Array<{ label: string }>;
  selectedSubTaskId: number | null;
  onSelectSubTask: (id: number) => void;
  reduced: boolean;
}) {
  const activeIdx = STAGES.indexOf(status);
  const currentStageX = STAGE_X[status] ?? -1.4;
  const prevStatusRef = useRef(status);
  const [burstKey, setBurstKey] = useState(0);

  useEffect(() => {
    if (prevStatusRef.current !== status) {
      prevStatusRef.current = status;
      setBurstKey((k) => k + 1);
    }
  }, [status]);

  const branchNodes = useMemo(() => {
    return subTasks.map((st, idx) => {
      const spread = (idx - (subTasks.length - 1) / 2) * 1.15;
      const pos: [number, number, number] = [currentStageX + spread, -0.75, 1.35 + (idx % 2) * 0.35];
      return { subTask: st, pos };
    });
  }, [subTasks, currentStageX]);

  const selectedBranch = branchNodes.find((b) => b.subTask.id === selectedSubTaskId) ?? null;
  const cameraTarget: [number, number, number] = selectedBranch
    ? [selectedBranch.pos[0] + 0.8, selectedBranch.pos[1] + 1.5, selectedBranch.pos[2] + 3.8]
    : [currentStageX * 0.35, 1.4, 7.6];
  const cameraLookAt: [number, number, number] = selectedBranch
    ? selectedBranch.pos
    : [currentStageX * 0.2, 0, 0.3];

  useEffect(() => {
    return () => {
      document.body.style.cursor = "auto";
    };
  }, []);

  return (
    <>
      <ambientLight intensity={0.9} />
      <directionalLight position={[4, 6, 5]} intensity={1.1} />

      {STAGES.map((stage, idx) => (
        <StageNode
          key={stage}
          x={STAGE_X[stage]}
          color={STAGE_COLORS[stage]}
          isCurrent={stage === status}
          isPassed={activeIdx >= 0 && idx < activeIdx}
          reduced={reduced}
        />
      ))}

      <StageTransitionBurst
        key={`${status}-${burstKey}`}
        x={currentStageX}
        color={STAGE_COLORS[status] ?? "#22d3ee"}
        reduced={reduced}
      />

      <ParticipantOrbitals x={currentStageX} count={participants.length} reduced={reduced} />

      {STAGES.slice(0, -1).map((stage, idx) => {
        const next = STAGES[idx + 1];
        const x1 = STAGE_X[stage];
        const x2 = STAGE_X[next];
        const active = activeIdx > idx;
        return (
          <WorkflowRouteMesh
            key={`${stage}-${next}`}
            points={[
              [x1, 0.35, 0],
              [(x1 + x2) / 2, 0.72, 0.3],
              [x2, 0.35, 0],
            ]}
            color={STAGE_COLORS[next]}
            highlighted={active}
            speed={active ? 0.85 : 0.4}
            radius={0.028}
            reduced={reduced}
            pulseOffset={idx * 0.3}
          />
        );
      })}

      {branchNodes.map(({ subTask, pos }, idx) => (
        <group key={subTask.id}>
          <WorkflowRouteMesh
            points={[
              [currentStageX, 0.35, 0],
              [(currentStageX + pos[0]) / 2, -0.1, pos[2] * 0.5],
              pos,
            ]}
            color={STAGE_COLORS[subTask.status] ?? "#22d3ee"}
            highlighted={subTask.id === selectedSubTaskId}
            speed={0.65}
            radius={0.02}
            reduced={reduced}
            pulseOffset={idx * 0.25}
          />
          <SubTaskBranchNode
            subTask={subTask}
            position={pos}
            selected={subTask.id === selectedSubTaskId}
            onSelect={onSelectSubTask}
            reduced={reduced}
          />
        </group>
      ))}

      <CameraRig
        targetPosition={cameraTarget}
        lookAt={cameraLookAt}
        focusTrigger={`${status}:${selectedSubTaskId ?? "overview"}`}
        reduced={reduced}
        minDistance={3.2}
        maxDistance={14}
      />
    </>
  );
}

export default function NexusTaskStageCanvas({
  status,
  subTasks,
  participants,
  selectedSubTaskId,
  onSelectSubTask,
  onClearSubTaskFocus,
  reduced,
}: {
  status: Task["status"];
  subTasks: SubTask[];
  participants: Array<{ label: string }>;
  selectedSubTaskId: number | null;
  onSelectSubTask: (id: number) => void;
  onClearSubTaskFocus?: () => void;
  reduced: boolean;
}) {
  const ui = useUiText();
  const statusLabel = useTaskStatusLabel();

  return (
    <div className="nx-task-stage">
      <div className="nx-task-stage__canvas">
        <Canvas
          frameloop={reduced ? "demand" : "always"}
          dpr={[1, 1.5]}
          camera={{ position: [0, 1.4, 7.6], fov: 40 }}
          gl={{ alpha: true, antialias: true }}
        >
          <TaskStageScene
            status={status}
            subTasks={subTasks}
            participants={participants}
            selectedSubTaskId={selectedSubTaskId}
            onSelectSubTask={onSelectSubTask}
            reduced={reduced}
          />
        </Canvas>
      </div>
      <div className="nx-task-stage__hud">
        <span className="nx-task-stage__label">{ui("nexus.workflowHighway")}</span>
        <div className="nx-task-stage__stages">
          {STAGES.map((st) => (
            <span
              key={st}
              className={`nx-stage-pill${st === status ? " nx-stage-pill--current" : ""}`}
            >
              {statusLabel(st)}
            </span>
          ))}
        </div>
        {participants.length > 0 && (
          <div className="nx-task-stage__branches">
            <span className="nx-task-stage__label">{ui("nexus.participants")}:</span>
            {participants.slice(0, 5).map((p) => (
              <span key={p.label} className="nx-stage-pill">
                {p.label}
              </span>
            ))}
          </div>
        )}
        {subTasks.length > 0 && (
          <div className="nx-task-stage__branches">
            <span className="nx-task-stage__label">{ui("nexus.subtaskBranches")}:</span>
            {subTasks.map((st) => (
              <button
                key={st.id}
                type="button"
                className={`nx-lens__pill${selectedSubTaskId === st.id ? " nx-lens__pill--active" : ""}`}
                onClick={() => onSelectSubTask(st.id)}
              >
                {st.title}
              </button>
            ))}
            {selectedSubTaskId != null && onClearSubTaskFocus && (
              <button
                type="button"
                className="secondary-button"
                onClick={onClearSubTaskFocus}
              >
                {ui("nexus.focusOverview")}
              </button>
            )}
          </div>
        )}
      </div>
    </div>
  );
}
