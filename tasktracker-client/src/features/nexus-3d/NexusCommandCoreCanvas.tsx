import { useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { Canvas, useFrame, useThree } from "@react-three/fiber";
import { Line, OrbitControls } from "@react-three/drei";
import * as THREE from "three";
import { formatDate } from "../../i18n/format";
import { useLocale } from "../../i18n/localeContext";
import { useUiText } from "../../i18n/uiText";
import { taskPriorityLabel, useTaskStatusLabel } from "../../utils/taskDisplay";
import type { WorkTaskStatus } from "../../types/workDashboard";
import type { UniverseNode } from "../task-universe/types";
import { hologramPrismFragment, hologramPrismVertex } from "./shaders";

const STATUS_COLORS: Record<WorkTaskStatus, string> = {
  Pending: "#94a3b8",
  InProgress: "#22d3ee",
  InReview: "#a78bfa",
  Completed: "#34d399",
  Cancelled: "#fb7185",
};

type Satellite = {
  node: UniverseNode;
  position: [number, number, number];
  color: string;
  scale: number;
};

function computeOrbitalLayout(nodes: UniverseNode[]): Satellite[] {
  const count = Math.max(nodes.length, 1);
  return nodes.map((node, index) => {
    const angle = (index / count) * Math.PI * 2;
    const isSubtask = node.subTaskId != null;
    const radius = isSubtask ? 4.35 : 3.05;
    const y = isSubtask ? 0.55 * Math.sin(angle * 2) - 0.3 : 0.4 * Math.cos(angle * 2) + 0.15;
    const scale = node.priority === "Critical" ? 1.2 : node.priority === "High" ? 1.08 : 0.94;
    return {
      node,
      position: [Math.cos(angle) * radius, y, Math.sin(angle) * radius],
      color: STATUS_COLORS[node.status] ?? "#22d3ee",
      scale,
    };
  });
}

function CentralNexusCore({ completionRatio, reduced }: { completionRatio: number; reduced: boolean }) {
  const coreRef = useRef<THREE.Mesh>(null);
  const ringRef = useRef<THREE.Mesh>(null);
  const matRef = useRef<THREE.ShaderMaterial>(null);

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color("#0891b2") },
      uRimColor: { value: new THREE.Color("#22d3ee") },
      uOpacity: { value: 0.36 },
    }),
    []
  );

  useFrame((_, delta) => {
    if (reduced) return;
    if (matRef.current) {
      matRef.current.uniforms.uTime.value += Math.min(delta, 0.05);
    }
    const t = matRef.current?.uniforms.uTime.value ?? 0;
    if (coreRef.current) {
      coreRef.current.rotation.y += delta * 0.25;
      coreRef.current.rotation.x = Math.sin(t * 0.5) * 0.12;
    }
    if (ringRef.current) {
      ringRef.current.rotation.z += delta * 0.18;
    }
  });

  const arc = Math.max(0.2, Math.min(1, completionRatio)) * Math.PI * 2;

  return (
    <group>
      <mesh ref={coreRef}>
        <icosahedronGeometry args={[1.05, 1]} />
        <shaderMaterial
          ref={matRef}
          vertexShader={hologramPrismVertex}
          fragmentShader={hologramPrismFragment}
          uniforms={initialUniforms}
          transparent
        />
      </mesh>
      <mesh ref={ringRef} rotation={[Math.PI / 2.2, 0.1, 0]}>
        <torusGeometry args={[1.65, 0.035, 12, 64, arc]} />
        <meshStandardMaterial color="#22d3ee" emissive="#22d3ee" emissiveIntensity={0.7} />
      </mesh>
      <mesh rotation={[Math.PI / 2, 0, 0]}>
        <torusGeometry args={[3.05, 0.012, 8, 72]} />
        <meshBasicMaterial color="#38bdf8" transparent opacity={0.22} />
      </mesh>
    </group>
  );
}

function InvalidateOnChange({ trigger }: { trigger: string }) {
  const { invalidate } = useThree();
  useEffect(() => {
    invalidate();
  }, [trigger, invalidate]);
  return null;
}

function CommandCoreScene({
  nodes,
  selectedId,
  onSelect,
  reduced,
}: {
  nodes: UniverseNode[];
  selectedId: string | null;
  onSelect: (id: string) => void;
  reduced: boolean;
}) {
  const [hoveredId, setHoveredId] = useState<string | null>(null);
  const satellites = useMemo(() => computeOrbitalLayout(nodes), [nodes]);
  const sharedGeometry = useMemo(() => new THREE.BoxGeometry(0.74, 0.14, 0.96), []);

  useEffect(() => {
    return () => {
      sharedGeometry.dispose();
      document.body.style.cursor = "auto";
    };
  }, [sharedGeometry]);

  const completedCount = nodes.filter((n) => n.status === "Completed").length;
  const completionRatio = nodes.length > 0 ? completedCount / nodes.length : 0.25;

  const edges = useMemo(() => {
    const parentPos = new Map<number, [number, number, number]>();
    for (const sat of satellites) {
      if (sat.node.subTaskId == null) parentPos.set(sat.node.taskId, sat.position);
    }
    const links: Array<{ key: string; points: [[number, number, number], [number, number, number]] }> = [];
    for (const sat of satellites) {
      if (sat.node.subTaskId != null) {
        const p = parentPos.get(sat.node.taskId);
        if (p) links.push({ key: sat.node.id, points: [p, sat.position] });
      }
    }
    return links;
  }, [satellites]);

  return (
    <>
      <ambientLight intensity={0.8} />
      <directionalLight position={[6, 8, 6]} intensity={1.1} />
      <pointLight position={[-4, 3, -4]} intensity={0.6} color="#a78bfa" />
      <InvalidateOnChange trigger={`${selectedId ?? ""}:${hoveredId ?? ""}:${nodes.length}`} />

      <CentralNexusCore completionRatio={completionRatio} reduced={reduced} />

      {edges.map((edge) => (
        <Line
          key={edge.key}
          points={edge.points}
          color="#38bdf8"
          lineWidth={1.3}
          transparent
          opacity={0.55}
        />
      ))}

      {satellites.map((sat) => {
        const active = sat.node.id === selectedId || sat.node.id === hoveredId;
        return (
          <mesh
            key={sat.node.id}
            geometry={sharedGeometry}
            position={sat.position}
            scale={active ? sat.scale * 1.18 : sat.scale}
            onClick={(e) => {
              e.stopPropagation();
              onSelect(sat.node.id);
            }}
            onPointerOver={(e) => {
              e.stopPropagation();
              setHoveredId(sat.node.id);
              document.body.style.cursor = "pointer";
            }}
            onPointerOut={() => {
              setHoveredId(null);
              document.body.style.cursor = "auto";
            }}
          >
            <meshStandardMaterial
              color={sat.node.id === selectedId ? "#f59e0b" : sat.color}
              roughness={0.25}
              metalness={0.35}
              emissive={sat.color}
              emissiveIntensity={active ? 0.65 : 0.25}
            />
          </mesh>
        );
      })}

      <OrbitControls
        enableDamping={false}
        minDistance={4.5}
        maxDistance={15}
        maxPolarAngle={Math.PI / 2.05}
      />
    </>
  );
}

export default function NexusCommandCoreCanvas({
  nodes,
  selectedId,
  onSelect,
  expanded,
  reduced,
}: {
  nodes: UniverseNode[];
  selectedId: string | null;
  onSelect: (id: string) => void;
  expanded: boolean;
  reduced: boolean;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const statusLabel = useTaskStatusLabel();
  const selected = nodes.find((n) => n.id === selectedId) ?? nodes[0] ?? null;

  return (
    <div className="nx-core-stage">
      <div className={`nx-core-canvas-wrap${expanded ? " nx-core-canvas-wrap--expanded" : ""}`}>
        <Canvas
          frameloop={reduced ? "demand" : "always"}
          dpr={[1, 1.5]}
          camera={{ position: [0, 4.4, 8.6], fov: 44 }}
          gl={{ alpha: true, antialias: true }}
        >
          <CommandCoreScene
            nodes={nodes}
            selectedId={selected?.id ?? null}
            onSelect={onSelect}
            reduced={reduced}
          />
        </Canvas>
        <div className="nx-core-legend" aria-hidden="true">
          {(["Pending", "InProgress", "InReview", "Completed"] as WorkTaskStatus[]).map((st) => (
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
