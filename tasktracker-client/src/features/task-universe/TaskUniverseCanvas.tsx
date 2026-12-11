import { useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import { Canvas, useThree } from "@react-three/fiber";
import { Line, OrbitControls } from "@react-three/drei";
import * as THREE from "three";
import { formatDate } from "../../i18n/format";
import { useLocale } from "../../i18n/localeContext";
import { useUiText } from "../../i18n/uiText";
import { taskPriorityLabel, useTaskStatusLabel } from "../../utils/taskDisplay";
import type { WorkTaskStatus } from "../../types/workDashboard";
import type { UniverseNode } from "./types";

const STATUS_COLUMNS: Record<WorkTaskStatus, number> = {
  Pending: -4.2,
  InProgress: -1.4,
  InReview: 1.4,
  Completed: 4.2,
  Cancelled: 6.4,
};

const STATUS_COLORS: Record<WorkTaskStatus, string> = {
  Pending: "#7a736a",
  InProgress: "#1f5c4d",
  InReview: "#6741a8",
  Completed: "#1f6b48",
  Cancelled: "#b82c2c",
};

type PositionedNode = {
  node: UniverseNode;
  position: [number, number, number];
  color: string;
  scale: number;
};

function computeLayout(nodes: UniverseNode[]): PositionedNode[] {
  const byStatus = new Map<WorkTaskStatus, UniverseNode[]>();
  for (const node of nodes) {
    const list = byStatus.get(node.status) ?? [];
    list.push(node);
    byStatus.set(node.status, list);
  }

  const positioned: PositionedNode[] = [];
  for (const [status, list] of byStatus.entries()) {
    const baseX = STATUS_COLUMNS[status] ?? 0;
    list.forEach((node, idx) => {
      const row = Math.floor(idx / 2);
      const colOffset = (idx % 2 === 0 ? -0.45 : 0.45);
      const y = node.subTaskId != null ? -0.35 : 0.25;
      const z = (row - (list.length - 1) / 4) * 1.9;
      const scale = node.priority === "Critical" ? 1.18 : node.priority === "High" ? 1.08 : 0.96;
      positioned.push({
        node,
        position: [baseX + colOffset, y, z],
        color: STATUS_COLORS[status],
        scale,
      });
    });
  }
  return positioned;
}

function InvalidateOnChange({ trigger }: { trigger: string | null }) {
  const { invalidate } = useThree();
  useEffect(() => {
    invalidate();
  }, [trigger, invalidate]);
  return null;
}

function FolioNodeMesh({
  item,
  selected,
  hovered,
  geometry,
  onSelect,
  onHover,
}: {
  item: PositionedNode;
  selected: boolean;
  hovered: boolean;
  geometry: THREE.BoxGeometry;
  onSelect: (id: string) => void;
  onHover: (id: string | null) => void;
}) {
  const active = selected || hovered;
  return (
    <group position={item.position}>
      <mesh
        geometry={geometry}
        scale={active ? item.scale * 1.12 : item.scale}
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
        <meshStandardMaterial
          color={selected ? "#c2542d" : item.color}
          roughness={0.55}
          metalness={0.08}
          emissive={active ? item.color : "#000000"}
          emissiveIntensity={active ? 0.22 : 0}
        />
      </mesh>
    </group>
  );
}

function TaskUniverseScene({
  nodes,
  selectedId,
  onSelect,
}: {
  nodes: UniverseNode[];
  selectedId: string | null;
  onSelect: (id: string) => void;
}) {
  const [hoveredId, setHoveredId] = useState<string | null>(null);
  const positioned = useMemo(() => computeLayout(nodes), [nodes]);
  const sharedGeometry = useMemo(() => new THREE.BoxGeometry(1.15, 0.16, 1.45), []);

  useEffect(() => {
    return () => {
      sharedGeometry.dispose();
      document.body.style.cursor = "auto";
    };
  }, [sharedGeometry]);

  const edges = useMemo(() => {
    const parentPositions = new Map<number, [number, number, number]>();
    for (const p of positioned) {
      if (p.node.subTaskId == null) {
        parentPositions.set(p.node.taskId, p.position);
      }
    }
    const links: Array<{ key: string; points: [[number, number, number], [number, number, number]] }> = [];
    for (const p of positioned) {
      if (p.node.subTaskId != null) {
        const parentPos = parentPositions.get(p.node.taskId);
        if (parentPos) {
          links.push({ key: p.node.id, points: [parentPos, p.position] });
        }
      }
    }
    return links;
  }, [positioned]);

  return (
    <>
      <ambientLight intensity={0.85} />
      <directionalLight position={[6, 10, 8]} intensity={0.9} />
      <gridHelper args={[18, 18, "#8c8478", "#d6cfc2"]} position={[0, -0.7, 0]} />
      <InvalidateOnChange trigger={`${selectedId ?? ""}:${hoveredId ?? ""}:${nodes.length}`} />

      {edges.map((edge) => (
        <Line
          key={edge.key}
          points={edge.points}
          color="#8a8175"
          lineWidth={1.25}
          dashed
          dashSize={0.18}
          gapSize={0.12}
        />
      ))}

      {positioned.map((item) => (
        <FolioNodeMesh
          key={item.node.id}
          item={item}
          selected={item.node.id === selectedId}
          hovered={item.node.id === hoveredId}
          geometry={sharedGeometry}
          onSelect={onSelect}
          onHover={setHoveredId}
        />
      ))}

      <OrbitControls
        enableDamping={false}
        minDistance={5}
        maxDistance={22}
        maxPolarAngle={Math.PI / 2.15}
      />
    </>
  );
}

export default function TaskUniverseCanvas({
  nodes,
  selectedId,
  onSelect,
}: {
  nodes: UniverseNode[];
  selectedId: string | null;
  onSelect: (id: string) => void;
}) {
  const ui = useUiText();
  const { language } = useLocale();
  const statusLabel = useTaskStatusLabel();
  const selected = nodes.find((n) => n.id === selectedId) ?? nodes[0] ?? null;

  if (nodes.length === 0) {
    return (
      <div className="tu-empty" role="status">
        <p>{ui("universe.empty")}</p>
      </div>
    );
  }

  return (
    <div className="tu-stage">
      <div className="tu-canvas-wrap" aria-label={ui("universe.title")}>
        <Canvas
          frameloop="demand"
          dpr={[1, 2]}
          camera={{ position: [0, 5.5, 11.5], fov: 42 }}
        >
          <TaskUniverseScene
            nodes={nodes}
            selectedId={selected?.id ?? null}
            onSelect={onSelect}
          />
        </Canvas>
        <div className="tu-canvas-legend" aria-hidden="true">
          {(["Pending", "InProgress", "InReview", "Completed"] as WorkTaskStatus[]).map((st) => (
            <span key={st} className="tu-legend-item">
              <span className="tu-legend-dot" style={{ background: STATUS_COLORS[st] }} />
              {statusLabel(st)}
            </span>
          ))}
        </div>
      </div>

      <aside className="tu-inspector" aria-label={ui("universe.keyboardList")}>
        {selected ? (
          <div className="tu-inspector__card">
            <span className="tu-inspector__folio">
              {ui("notebook.folio")} #{selected.taskId}
              {selected.subTaskId != null ? `.${selected.subTaskId}` : ""}
            </span>
            <h3>{selected.title}</h3>
            {selected.description && <p>{selected.description}</p>}
            <div className="tu-inspector__meta">
              <span>{statusLabel(selected.status)}</span>
              <span>{taskPriorityLabel(selected.priority, ui)}</span>
              <span>{selected.assigneeName}</span>
              {selected.dueDate && (
                <span>{formatDate(selected.dueDate, { dateStyle: "medium" }, language)}</span>
              )}
            </div>
            <Link className="tt-btn tt-btn--primary tt-btn--sm" to={selected.detailPath}>
              {ui("universe.openTask")} →
            </Link>
          </div>
        ) : (
          <p className="tu-inspector__hint">{ui("universe.selectHint")}</p>
        )}

        <h3 className="tu-index-title">{ui("universe.keyboardList")} ({nodes.length})</h3>
        <ul className="tu-index-list">
          {nodes.map((node) => (
            <li key={node.id}>
              <button
                type="button"
                className={`tu-index-btn${selected?.id === node.id ? " tu-index-btn--active" : ""}`}
                onClick={() => onSelect(node.id)}
                aria-pressed={selected?.id === node.id}
              >
                <span>{node.title}</span>
                <small>#{node.taskId}{node.subTaskId != null ? `.${node.subTaskId}` : ""}</small>
              </button>
            </li>
          ))}
        </ul>
      </aside>
    </div>
  );
}
