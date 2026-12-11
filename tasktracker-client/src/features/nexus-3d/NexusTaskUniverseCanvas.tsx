import { useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { Canvas, useFrame } from "@react-three/fiber";
import * as THREE from "three";
import { formatDate } from "../../i18n/format";
import { useLocale } from "../../i18n/localeContext";
import { useUiText } from "../../i18n/uiText";
import { taskPriorityLabel, useTaskStatusLabel } from "../../utils/taskDisplay";
import type { WorkTaskPriority, WorkTaskStatus } from "../../types/workDashboard";
import type { UniverseNode } from "../task-universe/types";
import CameraRig from "./engine/CameraRig";
import WorkflowRouteMesh from "./engine/WorkflowRouteMesh";
import {
  hologramPrismFragment,
  hologramPrismVertex,
  spatialRingFragment,
  spatialRingVertex,
} from "./shaders";

export type UniverseLayoutMode = "workflow" | "constellation" | "priority";
export type UniverseQuality = "high" | "lite";

const WORKFLOW_STAGES: WorkTaskStatus[] = ["Pending", "InProgress", "InReview", "Completed"];

const STAGE_X: Record<WorkTaskStatus, number> = {
  Pending: -5.4,
  InProgress: -1.8,
  InReview: 1.8,
  Completed: 5.4,
  Cancelled: 7.8,
};

const PRIORITY_Y: Record<WorkTaskPriority, number> = {
  Critical: 2.3,
  High: 1.05,
  Medium: -0.2,
  Low: -1.35,
};

const STATUS_COLORS: Record<WorkTaskStatus, string> = {
  Pending: "#94a3b8",
  InProgress: "#22d3ee",
  InReview: "#a78bfa",
  Completed: "#34d399",
  Cancelled: "#fb7185",
};

type PositionedTask = {
  node: UniverseNode;
  position: [number, number, number];
  color: string;
  scale: number;
};

function computeTaskPositions(nodes: UniverseNode[], layout: UniverseLayoutMode): PositionedTask[] {
  if (layout === "constellation") {
    const parents = nodes.filter((n) => n.subTaskId == null);
    const parentPos = new Map<number, [number, number, number]>();
    const positioned: PositionedTask[] = [];

    parents.forEach((node, idx) => {
      const angle = (idx / Math.max(parents.length, 1)) * Math.PI * 2;
      const r = 3.6 + (idx % 2) * 0.9;
      const y = Math.sin(angle * 2) * 0.55 + 0.35;
      const pos: [number, number, number] = [Math.cos(angle) * r, y, Math.sin(angle) * r];
      parentPos.set(node.taskId, pos);
      positioned.push({
        node,
        position: pos,
        color: STATUS_COLORS[node.status],
        scale: node.priority === "Critical" ? 1.24 : node.priority === "High" ? 1.12 : 1.0,
      });
    });

    const childCounters = new Map<number, number>();
    nodes
      .filter((n) => n.subTaskId != null)
      .forEach((node, idx) => {
        const cIdx = childCounters.get(node.taskId) ?? 0;
        childCounters.set(node.taskId, cIdx + 1);
        const anchor = parentPos.get(node.taskId) ?? [0, 0, 0];
        const angle = cIdx * 1.45 + idx * 0.4;
        const r = 1.65;
        const pos: [number, number, number] = [
          anchor[0] + Math.cos(angle) * r,
          anchor[1] - 0.65 - (cIdx % 2) * 0.35,
          anchor[2] + Math.sin(angle) * r,
        ];
        positioned.push({
          node,
          position: pos,
          color: STATUS_COLORS[node.status],
          scale: 0.72,
        });
      });

    return positioned;
  }

  if (layout === "priority") {
    const byPriority = new Map<WorkTaskPriority, UniverseNode[]>();
    for (const node of nodes) {
      const list = byPriority.get(node.priority) ?? [];
      list.push(node);
      byPriority.set(node.priority, list);
    }
    const positioned: PositionedTask[] = [];
    for (const [prio, list] of byPriority.entries()) {
      const y = PRIORITY_Y[prio] ?? 0;
      list.forEach((node, idx) => {
        const angle = (idx / Math.max(list.length, 1)) * Math.PI * 2;
        const r = node.subTaskId != null ? 4.4 : 2.8;
        positioned.push({
          node,
          position: [Math.cos(angle) * r, y, Math.sin(angle) * r],
          color: STATUS_COLORS[node.status],
          scale: node.subTaskId != null ? 0.72 : 1.05,
        });
      });
    }
    return positioned;
  }

  // Default: "workflow" spatial pipeline
  const byStage = new Map<WorkTaskStatus, UniverseNode[]>();
  for (const node of nodes) {
    const list = byStage.get(node.status) ?? [];
    list.push(node);
    byStage.set(node.status, list);
  }

  const positioned: PositionedTask[] = [];
  for (const [stage, list] of byStage.entries()) {
    const x = STAGE_X[stage] ?? 0;
    list.forEach((node, idx) => {
      const isChild = node.subTaskId != null;
      const colJitter = ((idx % 2) - 0.5) * 0.9;
      const z = (Math.floor(idx / 2) - (list.length - 1) / 4) * 1.75;
      const y = isChild ? 1.55 : 0.75;
      positioned.push({
        node,
        position: [x + colJitter, y, z],
        color: STATUS_COLORS[node.status],
        scale: isChild ? 0.72 : node.priority === "Critical" ? 1.24 : 1.04,
      });
    });
  }
  return positioned;
}

function StagePlatform({
  x,
  color,
  active,
  reduced,
}: {
  x: number;
  color: string;
  active: boolean;
  reduced: boolean;
}) {
  const matRef = useRef<THREE.ShaderMaterial>(null);
  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(color) },
      uActive: { value: active ? 1 : 0 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(color);
      matRef.current.uniforms.uActive.value = active ? 1 : 0;
    }
  }, [color, active]);

  useFrame((_, delta) => {
    if (reduced || !matRef.current) return;
    matRef.current.uniforms.uTime.value += Math.min(delta, 0.05);
  });

  return (
    <mesh position={[x, -0.45, 0]} rotation={[-Math.PI / 2, 0, 0]}>
      <planeGeometry args={[2.9, 2.9]} />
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

function SpatialTaskNode({
  item,
  selected,
  hovered,
  geometry,
  subGeometry,
  reduced,
  onSelect,
  onHover,
}: {
  item: PositionedTask;
  selected: boolean;
  hovered: boolean;
  geometry: THREE.BufferGeometry;
  subGeometry: THREE.BufferGeometry;
  reduced: boolean;
  onSelect: (id: string) => void;
  onHover: (id: string | null) => void;
}) {
  const groupRef = useRef<THREE.Group>(null);
  const matRef = useRef<THREE.ShaderMaterial>(null);
  const spawnRef = useRef(reduced ? 1 : 0.15);
  const isChild = item.node.subTaskId != null;
  const active = selected || hovered;

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(item.color) },
      uRimColor: { value: new THREE.Color(selected ? "#fbbf24" : "#ffffff") },
      uOpacity: { value: 0.45 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(item.color);
      (matRef.current.uniforms.uRimColor.value as THREE.Color).set(selected ? "#fbbf24" : item.color);
    }
  }, [item.color, selected]);

  useFrame((_, delta) => {
    const dt = Math.min(delta, 0.05);
    if (matRef.current && !reduced) {
      matRef.current.uniforms.uTime.value += dt;
    }
    if (groupRef.current) {
      if (spawnRef.current < 1) {
        spawnRef.current = Math.min(1, spawnRef.current + dt * 3.5);
      }
      const targetScale = item.scale * (active ? 1.2 : 1.0) * spawnRef.current;
      groupRef.current.scale.setScalar(targetScale);
      if (!reduced) {
        groupRef.current.rotation.y += dt * (active ? 0.9 : 0.35);
      }
    }
  });

  return (
    <group ref={groupRef} position={item.position}>
      <mesh
        geometry={isChild ? subGeometry : geometry}
        onClick={(e) => {
          e.stopPropagation();
          onSelect(item.node.id);
        }}
        onPointerOver={(e) => {
          e.stopPropagation();
          onHover(item.node.id);
          document.body.style.cursor = "pointer";
        }}
        onPointerOut={() => {
          onHover(null);
          document.body.style.cursor = "auto";
        }}
      >
        <shaderMaterial
          ref={matRef}
          vertexShader={hologramPrismVertex}
          fragmentShader={hologramPrismFragment}
          uniforms={initialUniforms}
          transparent
        />
      </mesh>
      {(selected || item.node.status === "Completed") && (
        <mesh rotation={[Math.PI / 2, 0, 0]}>
          <torusGeometry args={[0.72, 0.025, 8, 32]} />
          <meshBasicMaterial
            color={selected ? "#fbbf24" : "#34d399"}
            transparent
            opacity={0.85}
          />
        </mesh>
      )}
    </group>
  );
}

function AmbientParticles({ count, reduced }: { count: number; reduced: boolean }) {
  const ref = useRef<THREE.Points>(null);
  const positions = useMemo(() => {
    const arr = new Float32Array(count * 3);
    for (let i = 0; i < count; i++) {
      const a = i * 2.39996;
      const r = 2.0 + (i % 9) * 0.85;
      arr[i * 3] = Math.cos(a) * r;
      arr[i * 3 + 1] = ((i % 7) - 3) * 0.75;
      arr[i * 3 + 2] = Math.sin(a) * r;
    }
    return arr;
  }, [count]);

  useFrame((_, delta) => {
    if (reduced || !ref.current) return;
    ref.current.rotation.y += Math.min(delta, 0.05) * 0.04;
  });

  return (
    <points ref={ref}>
      <bufferGeometry>
        <bufferAttribute attach="attributes-position" args={[positions, 3]} />
      </bufferGeometry>
      <pointsMaterial size={0.055} color="#38bdf8" transparent opacity={0.45} sizeAttenuation />
    </points>
  );
}

function UniverseScene({
  nodes,
  layout,
  selectedId,
  onSelect,
  resetKey,
  quality,
  reduced,
}: {
  nodes: UniverseNode[];
  layout: UniverseLayoutMode;
  selectedId: string | null;
  onSelect: (id: string) => void;
  resetKey: number;
  quality: UniverseQuality;
  reduced: boolean;
}) {
  const [hoveredId, setHoveredId] = useState<string | null>(null);
  const positioned = useMemo(() => computeTaskPositions(nodes, layout), [nodes, layout]);
  const parentGeometry = useMemo(() => new THREE.IcosahedronGeometry(0.46, 0), []);
  const subGeometry = useMemo(() => new THREE.OctahedronGeometry(0.38, 0), []);

  useEffect(() => {
    return () => {
      parentGeometry.dispose();
      subGeometry.dispose();
      document.body.style.cursor = "auto";
    };
  }, [parentGeometry, subGeometry]);

  const selectedItem = positioned.find((p) => p.node.id === selectedId) ?? null;

  // Parent-to-subtask curved Bezier relationship routes
  const subtaskEdges = useMemo(() => {
    const parentMap = new Map<number, PositionedTask>();
    for (const p of positioned) {
      if (p.node.subTaskId == null) parentMap.set(p.node.taskId, p);
    }
    return positioned
      .filter((p) => p.node.subTaskId != null)
      .map((child, idx) => {
        const parent = parentMap.get(child.node.taskId);
        if (!parent) return null;
        const mid: [number, number, number] = [
          (parent.position[0] + child.position[0]) / 2,
          Math.max(parent.position[1], child.position[1]) + 0.95,
          (parent.position[2] + child.position[2]) / 2 + 0.45,
        ];
        const isHighlighted =
          selectedId === child.node.id ||
          selectedId === parent.node.id ||
          hoveredId === child.node.id ||
          hoveredId === parent.node.id;
        return {
          key: child.node.id,
          points: [parent.position, mid, child.position] as [number, number, number][],
          color: child.color,
          highlighted: isHighlighted,
          offset: (idx * 0.27) % 1,
        };
      })
      .filter((e): e is NonNullable<typeof e> => e !== null);
  }, [positioned, selectedId, hoveredId]);

  const cameraTarget = useMemo<{
    pos: [number, number, number];
    look: [number, number, number];
    trigger: string;
  }>(() => {
    if (selectedItem && resetKey === 0) {
      const [x, y, z] = selectedItem.position;
      return {
        pos: [x + 2.4, y + 2.2, z + 4.8],
        look: [x, y, z],
        trigger: `focus:${selectedItem.node.id}:${layout}`,
      };
    }
    if (layout === "workflow") {
      return { pos: [0, 5.2, 11.4], look: [0, 0.3, 0], trigger: `overview:${layout}:${resetKey}` };
    }
    return { pos: [0, 5.4, 10.2], look: [0, 0.2, 0], trigger: `overview:${layout}:${resetKey}` };
  }, [selectedItem, layout, resetKey]);

  return (
    <>
      <ambientLight intensity={0.85} />
      <directionalLight position={[6, 10, 8]} intensity={1.15} />
      <pointLight position={[-6, 4, -5]} intensity={0.65} color="#a78bfa" />

      <AmbientParticles count={quality === "high" ? 72 : 28} reduced={reduced} />

      {layout === "workflow" && (
        <group>
          {WORKFLOW_STAGES.map((stage) => (
            <StagePlatform
              key={stage}
              x={STAGE_X[stage]}
              color={STATUS_COLORS[stage]}
              active={selectedItem?.node.status === stage}
              reduced={reduced}
            />
          ))}
          {WORKFLOW_STAGES.slice(0, -1).map((stage, idx) => {
            const nextStage = WORKFLOW_STAGES[idx + 1];
            const x1 = STAGE_X[stage];
            const x2 = STAGE_X[nextStage];
            return (
              <WorkflowRouteMesh
                key={`${stage}-${nextStage}`}
                points={[
                  [x1, -0.35, 0],
                  [(x1 + x2) / 2, 0.15, 0.5],
                  [x2, -0.35, 0],
                ]}
                color={STATUS_COLORS[nextStage]}
                highlighted={selectedItem?.node.status === stage || selectedItem?.node.status === nextStage}
                speed={0.55}
                radius={0.036}
                reduced={reduced}
                pulseOffset={idx * 0.33}
              />
            );
          })}
        </group>
      )}

      {subtaskEdges.map((edge) => (
        <WorkflowRouteMesh
          key={edge.key}
          points={edge.points}
          color={edge.color}
          highlighted={edge.highlighted}
          speed={0.75}
          radius={0.024}
          reduced={reduced}
          pulseOffset={edge.offset}
        />
      ))}

      {positioned.map((item) => (
        <SpatialTaskNode
          key={item.node.id}
          item={item}
          selected={item.node.id === selectedId}
          hovered={item.node.id === hoveredId}
          geometry={parentGeometry}
          subGeometry={subGeometry}
          reduced={reduced}
          onSelect={onSelect}
          onHover={setHoveredId}
        />
      ))}

      <CameraRig
        targetPosition={cameraTarget.pos}
        lookAt={cameraTarget.look}
        focusTrigger={cameraTarget.trigger}
        reduced={reduced}
      />
    </>
  );
}

export default function NexusTaskUniverseCanvas({
  nodes,
  layout,
  selectedId,
  onSelect,
  resetKey,
  quality,
  reduced,
}: {
  nodes: UniverseNode[];
  layout: UniverseLayoutMode;
  selectedId: string | null;
  onSelect: (id: string) => void;
  resetKey: number;
  quality: UniverseQuality;
  reduced: boolean;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const statusLabel = useTaskStatusLabel();
  const selected = nodes.find((n) => n.id === selectedId) ?? nodes[0] ?? null;

  return (
    <div className="nx-universe-stage">
      <div className="nx-universe-canvas-wrap">
        <Canvas
          frameloop={reduced ? "demand" : "always"}
          dpr={quality === "high" ? [1, 1.75] : [1, 1]}
          camera={{ position: [0, 5.2, 11.4], fov: 44 }}
          gl={{ alpha: true, antialias: quality === "high" }}
        >
          <UniverseScene
            nodes={nodes}
            layout={layout}
            selectedId={selected?.id ?? null}
            onSelect={onSelect}
            resetKey={resetKey}
            quality={quality}
            reduced={reduced}
          />
        </Canvas>
        <div className="nx-core-legend" aria-hidden="true">
          {WORKFLOW_STAGES.map((st) => (
            <span key={st} className="nx-core-legend-item">
              <span className="nx-core-legend-dot" style={{ background: STATUS_COLORS[st] }} />
              {statusLabel(st)}
            </span>
          ))}
        </div>
      </div>

      <aside className="nx-lens" aria-label={ui("universe.keyboardList")}>
        {selected ? (
          <div className="nx-lens__card">
            <span className="nx-lens__folio">
              {ui("notebook.folio")} #{selected.taskId}
              {selected.subTaskId != null ? `.${selected.subTaskId}` : ""}
            </span>
            <h3>{selected.title}</h3>
            {selected.description && <p>{selected.description}</p>}
            <div className="nx-lens__meta">
              <span>{statusLabel(selected.status)}</span>
              <span>{taskPriorityLabel(selected.priority, ui)}</span>
              <span>{selected.assigneeName}</span>
              {selected.dueDate && (
                <span>{formatDate(selected.dueDate, { dateStyle: "medium" }, language)}</span>
              )}
            </div>
            <Link className="primary-button" to={selected.detailPath}>
              {ui("universe.openTask")} →
            </Link>
          </div>
        ) : (
          <p className="nx-lens__empty">{ui("universe.empty")}</p>
        )}

        {nodes.length > 0 && (
          <ul className="nx-lens__pills">
            {nodes.map((node) => (
              <li key={node.id}>
                <button
                  type="button"
                  className={`nx-lens__pill${selected?.id === node.id ? " nx-lens__pill--active" : ""}`}
                  onClick={() => onSelect(node.id)}
                  aria-pressed={selected?.id === node.id}
                  title={node.title}
                >
                  #{node.taskId}{node.subTaskId != null ? `.${node.subTaskId}` : ""} · {node.title}
                </button>
              </li>
            ))}
          </ul>
        )}
      </aside>
    </div>
  );
}
