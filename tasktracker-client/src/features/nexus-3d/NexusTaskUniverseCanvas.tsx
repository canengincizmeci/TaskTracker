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

function isOverdueOrToday(dueDate: string | null, status: WorkTaskStatus): boolean {
  if (!dueDate || status === "Completed" || status === "Cancelled") return false;
  const [year, month, day] = dueDate.split("-").map(Number);
  if (!year || !month || !day) return false;
  const today = new Date();
  const localToday = new Date(today.getFullYear(), today.getMonth(), today.getDate());
  const due = new Date(year, month - 1, day);
  return due <= localToday;
}

function MaterializationBurst({
  position,
  color,
  reduced,
}: {
  position: [number, number, number];
  color: string;
  reduced: boolean;
}) {
  const meshRef = useRef<THREE.Mesh>(null);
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

  useFrame((_, delta) => {
    if (reduced) return;
    const dt = Math.min(delta, 0.05);
    if (matRef.current) matRef.current.uniforms.uTime.value += dt * 2.2;
    if (meshRef.current) {
      const s = 1 + Math.sin(matRef.current ? matRef.current.uniforms.uTime.value * 2.4 : 0) * 0.25;
      meshRef.current.scale.set(s, s, 1);
    }
  });

  return (
    <mesh ref={meshRef} position={[position[0], position[1] - 0.5, position[2]]} rotation={[-Math.PI / 2, 0, 0]}>
      <planeGeometry args={[2.6, 2.6]} />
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
  hasChildren,
  geometries,
  reduced,
  onSelect,
  onHover,
}: {
  item: PositionedTask;
  selected: boolean;
  hovered: boolean;
  hasChildren: boolean;
  geometries: {
    inProgress: THREE.BufferGeometry;
    inReview: THREE.BufferGeometry;
    completed: THREE.BufferGeometry;
    pending: THREE.BufferGeometry;
    sub: THREE.BufferGeometry;
  };
  reduced: boolean;
  onSelect: (id: string) => void;
  onHover: (id: string | null) => void;
}) {
  const groupRef = useRef<THREE.Group>(null);
  const energyRingRef = useRef<THREE.Mesh>(null);
  const matRef = useRef<THREE.ShaderMaterial>(null);
  const spawnRef = useRef(reduced ? 1 : 0.15);
  const isChild = item.node.subTaskId != null;
  const active = selected || hovered;
  const urgent = isOverdueOrToday(item.node.dueDate, item.node.status);
  const highPrio = item.node.priority === "Critical" || item.node.priority === "High";

  const nodeGeo = isChild
    ? geometries.sub
    : item.node.status === "Completed"
      ? geometries.completed
      : item.node.status === "InReview"
        ? geometries.inReview
        : item.node.status === "InProgress"
          ? geometries.inProgress
          : geometries.pending;

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(item.color) },
      uRimColor: { value: new THREE.Color(selected ? "#fbbf24" : urgent ? "#fb7185" : "#ffffff") },
      uOpacity: { value: highPrio ? 0.56 : 0.45 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(item.color);
      (matRef.current.uniforms.uRimColor.value as THREE.Color).set(
        selected ? "#fbbf24" : urgent ? "#fb7185" : item.color
      );
      matRef.current.uniforms.uOpacity.value = highPrio ? 0.56 : 0.45;
    }
  }, [item.color, selected, urgent, highPrio]);

  useFrame((_, delta) => {
    const dt = Math.min(delta, 0.05);
    if (matRef.current && !reduced) {
      matRef.current.uniforms.uTime.value += dt;
    }
    if (groupRef.current) {
      if (spawnRef.current < 1) {
        spawnRef.current = Math.min(1, spawnRef.current + dt * 3.5);
      }
      const prioBoost = item.node.priority === "Critical" ? 1.15 : item.node.priority === "High" ? 1.07 : 1.0;
      const targetScale = item.scale * prioBoost * (active ? 1.2 : 1.0) * spawnRef.current;
      groupRef.current.scale.setScalar(targetScale);
      if (!reduced) {
        groupRef.current.rotation.y += dt * (active ? 0.9 : item.node.status === "InProgress" ? 0.55 : 0.28);
      }
    }
    if (energyRingRef.current && !reduced) {
      energyRingRef.current.rotation.z -= dt * 1.1;
    }
  });

  return (
    <group ref={groupRef} position={item.position}>
      <mesh
        geometry={nodeGeo}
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

      {item.node.status === "InProgress" && !isChild && (
        <mesh ref={energyRingRef} rotation={[Math.PI / 2.6, 0.3, 0]}>
          <torusGeometry args={[0.68, 0.022, 8, 36]} />
          <meshBasicMaterial color="#22d3ee" transparent opacity={0.85} />
        </mesh>
      )}

      {item.node.status === "InReview" && !isChild && (
        <mesh rotation={[-Math.PI / 2.4, -0.3, 0]}>
          <torusGeometry args={[0.74, 0.022, 8, 36]} />
          <meshBasicMaterial color="#a78bfa" transparent opacity={0.88} />
        </mesh>
      )}

      {(selected || item.node.status === "Completed" || urgent) && (
        <mesh rotation={[Math.PI / 2, 0, 0]}>
          <torusGeometry args={[urgent ? 0.82 : 0.72, urgent ? 0.03 : 0.024, 8, 32]} />
          <meshBasicMaterial
            color={selected ? "#fbbf24" : urgent ? "#fb7185" : "#34d399"}
            transparent
            opacity={0.88}
          />
        </mesh>
      )}

      {hasChildren && !isChild && (
        <mesh position={[0, -0.62, 0]} rotation={[Math.PI / 2, 0, 0]}>
          <torusGeometry args={[0.56, 0.016, 6, 24]} />
          <meshBasicMaterial color="#38bdf8" transparent opacity={0.6} />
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
  materializedId,
  collapsedParents,
  onSelect,
  resetKey,
  quality,
  reduced,
}: {
  nodes: UniverseNode[];
  layout: UniverseLayoutMode;
  selectedId: string | null;
  materializedId: string | null;
  collapsedParents: Set<number>;
  onSelect: (id: string) => void;
  resetKey: number;
  quality: UniverseQuality;
  reduced: boolean;
}) {
  const [hoveredId, setHoveredId] = useState<string | null>(null);
  const visibleNodes = useMemo(
    () => nodes.filter((n) => n.subTaskId == null || !collapsedParents.has(n.taskId)),
    [nodes, collapsedParents]
  );
  const parentChildCounts = useMemo(() => {
    const counts = new Map<number, number>();
    for (const n of nodes) {
      if (n.subTaskId != null) {
        counts.set(n.taskId, (counts.get(n.taskId) ?? 0) + 1);
      }
    }
    return counts;
  }, [nodes]);

  const positioned = useMemo(() => computeTaskPositions(visibleNodes, layout), [visibleNodes, layout]);
  const geometries = useMemo(
    () => ({
      inProgress: new THREE.IcosahedronGeometry(0.46, 0),
      inReview: new THREE.OctahedronGeometry(0.48, 0),
      completed: new THREE.DodecahedronGeometry(0.46, 0),
      pending: new THREE.BoxGeometry(0.62, 0.62, 0.62),
      sub: new THREE.TetrahedronGeometry(0.36, 0),
    }),
    []
  );

  useEffect(() => {
    return () => {
      geometries.inProgress.dispose();
      geometries.inReview.dispose();
      geometries.completed.dispose();
      geometries.pending.dispose();
      geometries.sub.dispose();
      document.body.style.cursor = "auto";
    };
  }, [geometries]);

  const selectedItem = positioned.find((p) => p.node.id === selectedId) ?? null;
  const materializedItem = materializedId ? positioned.find((p) => p.node.id === materializedId) ?? null : null;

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

      {materializedItem && (
        <MaterializationBurst
          position={materializedItem.position}
          color={materializedItem.color}
          reduced={reduced}
        />
      )}

      {positioned.map((item) => (
        <SpatialTaskNode
          key={item.node.id}
          item={item}
          selected={item.node.id === selectedId}
          hovered={item.node.id === hoveredId}
          hasChildren={(parentChildCounts.get(item.node.taskId) ?? 0) > 0}
          geometries={geometries}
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
  materializedId,
  activeStatus,
  onStatusFilter,
  onSelect,
  resetKey,
  quality,
  reduced,
}: {
  nodes: UniverseNode[];
  layout: UniverseLayoutMode;
  selectedId: string | null;
  materializedId?: string | null;
  activeStatus?: WorkTaskStatus | "";
  onStatusFilter?: (status: WorkTaskStatus | "") => void;
  onSelect: (id: string) => void;
  resetKey: number;
  quality: UniverseQuality;
  reduced: boolean;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const statusLabel = useTaskStatusLabel();
  const [collapsedParents, setCollapsedParents] = useState<Set<number>>(() => new Set());
  const selected = nodes.find((n) => n.id === selectedId) ?? nodes[0] ?? null;

  const selectedChildCount = selected
    ? nodes.filter((n) => n.taskId === selected.taskId && n.subTaskId != null).length
    : 0;
  const isParentCollapsed = selected ? collapsedParents.has(selected.taskId) : false;

  const toggleParentBranches = (taskId: number) => {
    setCollapsedParents((prev) => {
      const next = new Set(prev);
      if (next.has(taskId)) next.delete(taskId);
      else next.add(taskId);
      return next;
    });
  };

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
            materializedId={materializedId ?? null}
            collapsedParents={collapsedParents}
            onSelect={onSelect}
            resetKey={resetKey}
            quality={quality}
            reduced={reduced}
          />
        </Canvas>
        <div className="nx-core-legend">
          {onStatusFilter ? (
            <div className="nx-stage-filter-row" role="group" aria-label={ui("common.status")}>
              <button
                type="button"
                className={`nx-stage-pill${activeStatus === "" ? " nx-stage-pill--current" : ""}`}
                aria-pressed={activeStatus === ""}
                onClick={() => onStatusFilter("")}
              >
                {ui("work.allStatuses")}
              </button>
              {WORKFLOW_STAGES.map((st) => (
                <button
                  key={st}
                  type="button"
                  className={`nx-stage-pill${activeStatus === st ? " nx-stage-pill--current" : ""}`}
                  aria-pressed={activeStatus === st}
                  onClick={() => onStatusFilter(st)}
                >
                  <span className="nx-core-legend-dot" style={{ background: STATUS_COLORS[st] }} aria-hidden="true" />
                  {statusLabel(st)}
                </button>
              ))}
            </div>
          ) : (
            WORKFLOW_STAGES.map((st) => (
              <span key={st} className="nx-core-legend-item">
                <span className="nx-core-legend-dot" style={{ background: STATUS_COLORS[st] }} />
                {statusLabel(st)}
              </span>
            ))
          )}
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
            <div className="nx-lens__actions">
              <Link className="primary-button" to={selected.detailPath}>
                {ui("universe.openTask")} →
              </Link>
              {selected.subTaskId == null && selectedChildCount > 0 && (
                <button
                  type="button"
                  className="secondary-button"
                  aria-expanded={!isParentCollapsed}
                  onClick={() => toggleParentBranches(selected.taskId)}
                >
                  {isParentCollapsed
                    ? ui("nexus.expandBranches")
                    : ui("nexus.collapseBranches")} ({selectedChildCount})
                </button>
              )}
            </div>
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
