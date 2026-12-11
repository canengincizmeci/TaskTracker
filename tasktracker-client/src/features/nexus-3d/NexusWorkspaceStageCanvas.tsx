import { useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { Canvas, useFrame } from "@react-three/fiber";
import * as THREE from "three";
import { useUiText } from "../../i18n/uiText";
import { taskPriorityLabel, useTaskStatusLabel } from "../../utils/taskDisplay";
import type { Task } from "../../types/task";
import CameraRig from "./engine/CameraRig";
import WorkflowRouteMesh from "./engine/WorkflowRouteMesh";
import { hologramPrismFragment, hologramPrismVertex } from "./shaders";

const STATUS_COLORS: Record<string, string> = {
  Pending: "#94a3b8",
  InProgress: "#22d3ee",
  InReview: "#a78bfa",
  Completed: "#34d399",
  Cancelled: "#fb7185",
};

const WORKSPACE_PALETTES = [
  { primary: "#0891b2", rim: "#a78bfa" },
  { primary: "#7c3aed", rim: "#22d3ee" },
  { primary: "#0d9488", rim: "#38bdf8" },
  { primary: "#2563eb", rim: "#34d399" },
  { primary: "#db2777", rim: "#a78bfa" },
];

function WorkspaceHubCore({
  workspaceId,
  memberCount,
  reduced,
}: {
  workspaceId: number;
  memberCount: number;
  reduced: boolean;
}) {
  const coreRef = useRef<THREE.Mesh>(null);
  const ringRef = useRef<THREE.Mesh>(null);
  const matRef = useRef<THREE.ShaderMaterial>(null);

  const palette = WORKSPACE_PALETTES[Math.abs(workspaceId) % WORKSPACE_PALETTES.length];

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(palette.primary) },
      uRimColor: { value: new THREE.Color(palette.rim) },
      uOpacity: { value: 0.42 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(palette.primary);
      (matRef.current.uniforms.uRimColor.value as THREE.Color).set(palette.rim);
    }
  }, [palette.primary, palette.rim]);

  useFrame((_, delta) => {
    if (reduced) return;
    const dt = Math.min(delta, 0.05);
    if (matRef.current) matRef.current.uniforms.uTime.value += dt;
    if (coreRef.current) coreRef.current.rotation.y += dt * 0.3;
    if (ringRef.current) ringRef.current.rotation.z -= dt * 0.22;
  });

  const memberNodes = Math.min(Math.max(memberCount, 1), 12);

  return (
    <group>
      <mesh ref={coreRef}>
        <dodecahedronGeometry args={[0.92, 0]} />
        <shaderMaterial
          ref={matRef}
          vertexShader={hologramPrismVertex}
          fragmentShader={hologramPrismFragment}
          uniforms={initialUniforms}
          transparent
        />
      </mesh>
      <mesh ref={ringRef} rotation={[Math.PI / 2.2, 0, 0]}>
        <torusGeometry args={[1.5, 0.028, 10, 48]} />
        <meshStandardMaterial color="#a78bfa" emissive="#a78bfa" emissiveIntensity={0.65} />
      </mesh>
      {Array.from({ length: memberNodes }).map((_, idx) => {
        const a = (idx / memberNodes) * Math.PI * 2;
        return (
          <mesh key={idx} position={[Math.cos(a) * 1.5, Math.sin(a * 2) * 0.15, Math.sin(a) * 1.5]}>
            <sphereGeometry args={[0.09, 8, 8]} />
            <meshBasicMaterial color="#22d3ee" />
          </mesh>
        );
      })}
    </group>
  );
}

function WorkspaceScene({
  workspaceId,
  tasks,
  memberCount,
  selectedId,
  onSelect,
  reduced,
}: {
  workspaceId: number;
  tasks: Task[];
  memberCount: number;
  selectedId: number | null;
  onSelect: (id: number) => void;
  reduced: boolean;
}) {
  const [hoveredId, setHoveredId] = useState<number | null>(null);
  const geometry = useMemo(() => new THREE.IcosahedronGeometry(0.42, 0), []);

  useEffect(() => {
    return () => {
      geometry.dispose();
      document.body.style.cursor = "auto";
    };
  }, [geometry]);

  const nodes = useMemo(() => {
    return tasks.map((task, idx) => {
      const a = (idx / Math.max(tasks.length, 1)) * Math.PI * 2;
      const r = 3.5 + (idx % 2) * 0.85;
      const y = Math.sin(a * 2) * 0.5;
      return {
        task,
        pos: [Math.cos(a) * r, y, Math.sin(a) * r] as [number, number, number],
        color: STATUS_COLORS[task.status] ?? "#22d3ee",
      };
    });
  }, [tasks]);

  const selected = nodes.find((n) => n.task.id === selectedId);
  const cameraPos: [number, number, number] = selected
    ? [selected.pos[0] + 2.2, selected.pos[1] + 2.0, selected.pos[2] + 4.4]
    : [0, 4.6, 8.8];
  const lookAt: [number, number, number] = selected ? selected.pos : [0, 0, 0];

  return (
    <>
      <ambientLight intensity={0.85} />
      <directionalLight position={[6, 8, 6]} intensity={1.1} />

      <WorkspaceHubCore workspaceId={workspaceId} memberCount={memberCount} reduced={reduced} />

      {nodes.map((node, idx) => {
        const active = node.task.id === selectedId || node.task.id === hoveredId;
        return (
          <group key={node.task.id}>
            <WorkflowRouteMesh
              points={[
                [0, 0, 0],
                [node.pos[0] * 0.5, node.pos[1] + 0.6, node.pos[2] * 0.5],
                node.pos,
              ]}
              color={node.color}
              highlighted={active}
              speed={0.6}
              radius={0.024}
              reduced={reduced}
              pulseOffset={idx * 0.22}
            />
            <mesh
              geometry={geometry}
              position={node.pos}
              scale={active ? 1.25 : 1}
              onClick={(e) => {
                e.stopPropagation();
                onSelect(node.task.id);
              }}
              onPointerOver={(e) => {
                e.stopPropagation();
                setHoveredId(node.task.id);
                document.body.style.cursor = "pointer";
              }}
              onPointerOut={() => {
                setHoveredId(null);
                document.body.style.cursor = "auto";
              }}
            >
              <meshStandardMaterial
                color={node.task.id === selectedId ? "#fbbf24" : node.color}
                emissive={node.color}
                emissiveIntensity={active ? 0.7 : 0.3}
                roughness={0.25}
              />
            </mesh>
          </group>
        );
      })}

      <CameraRig
        targetPosition={cameraPos}
        lookAt={lookAt}
        focusTrigger={`${workspaceId}-${selectedId ?? "hub"}:${tasks.length}`}
        reduced={reduced}
      />
    </>
  );
}

export default function NexusWorkspaceStageCanvas({
  workspaceId,
  tasks,
  memberCount,
  selectedId,
  onSelect,
  reduced,
}: {
  workspaceId: number;
  tasks: Task[];
  memberCount: number;
  selectedId: number | null;
  onSelect: (id: number) => void;
  reduced: boolean;
}) {
  const ui = useUiText();
  const statusLabel = useTaskStatusLabel();
  const selected = tasks.find((t) => t.id === selectedId) ?? tasks[0] ?? null;

  return (
    <div className="nx-core-stage">
      <div className="nx-core-canvas-wrap">
        <Canvas
          frameloop={reduced ? "demand" : "always"}
          dpr={[1, 1.5]}
          camera={{ position: [0, 4.6, 8.8], fov: 44 }}
          gl={{ alpha: true, antialias: true }}
        >
          <WorkspaceScene
            workspaceId={workspaceId}
            tasks={tasks}
            memberCount={memberCount}
            selectedId={selected?.id ?? null}
            onSelect={onSelect}
            reduced={reduced}
          />
        </Canvas>
      </div>

      <aside className="nx-lens" aria-label={ui("universe.keyboardList")}>
        {selected ? (
          <div className="nx-lens__card">
            <span className="nx-lens__folio">{ui("notebook.folio")} #{selected.id}</span>
            <h3>{selected.title}</h3>
            {selected.description && <p>{selected.description}</p>}
            <div className="nx-lens__meta">
              <span>{statusLabel(selected.status)}</span>
              <span>{taskPriorityLabel(selected.priority, ui)}</span>
              <span>{selected.assigneeUserName ?? selected.ownerUserName}</span>
            </div>
            <Link className="primary-button" to={`/tasks/task-detail/${selected.id}`}>
              {ui("universe.openTask")} →
            </Link>
          </div>
        ) : (
          <p className="nx-lens__empty">{ui("universe.empty")}</p>
        )}

        {tasks.length > 0 && (
          <ul className="nx-lens__pills">
            {tasks.map((task) => (
              <li key={task.id}>
                <button
                  type="button"
                  className={`nx-lens__pill${selected?.id === task.id ? " nx-lens__pill--active" : ""}`}
                  onClick={() => onSelect(task.id)}
                  aria-pressed={selected?.id === task.id}
                >
                  #{task.id} · {task.title}
                </button>
              </li>
            ))}
          </ul>
        )}
      </aside>
    </div>
  );
}
