import { useEffect, useMemo, useRef, useState, type RefObject } from "react";
import { CalendarDays, ChevronLeft, ChevronRight, Orbit, Scan, Users, X } from "lucide-react";
import { formatDate } from "../../i18n/format";
import { useLocale } from "../../i18n/localeContext";
import { useVisibleMotion } from "./engine/useVisibleMotion";
import OrbitGrid from "./engine/OrbitGrid";
import { Canvas, useFrame, useThree } from "@react-three/fiber";
import * as THREE from "three";
import { useUiText } from "../../i18n/uiText";
import type { SubTask, SubTaskStatus } from "../../types/subTask";
import { assignments, subtaskColors as STATUS_COLORS } from "../../utils/subtaskLens";
import AssignmentStar, {type AssignmentFocus} from "./engine/AssignmentStar";
import { useTaskStatusLabel } from "../../utils/taskDisplay";
import { Avatar } from "../../components/TaskPeopleViews";
import CameraRig from "./engine/CameraRig";
import WorkflowRouteMesh from "./engine/WorkflowRouteMesh";
import {
  hologramPrismVertex,
  spatialRingFragment,
  spatialRingVertex,
} from "./shaders";

export type SubTaskTransitionKind = "start" | "complete" | "reopen" | "submit" | "approve";

export type SubTaskTransitionEvent = {
  subTaskId: number;
  kind: SubTaskTransitionKind;
  nonce: number;
};

const TRANSITION_COLORS: Record<SubTaskTransitionKind, string> = {
  start: "#22d3ee",
  submit: "#a78bfa",
  approve: "#34d399",
  complete: "#34d399",
  reopen: "#fbbf24",
};

function assigneeIds(item: SubTask) {
  return assignments(item).map(person=>person.userId).filter(Boolean);
}

const crystalFragment = /* glsl */ `
  uniform float uTime;
  uniform vec3 uColor;
  uniform vec3 uRimColor;
  uniform float uOpacity;
  varying vec3 vNormal;
  varying vec3 vViewPos;
  varying vec2 vUv;
  void main(){
    vec3 n = normalize(vNormal);
    vec3 v = normalize(vViewPos);
    float fresnel = pow(1.-clamp(dot(n,v),0.,1.),1.7);
    vec3 reflection = reflect(-v,n);
    float light = .56 + .44*dot(n, normalize(vec3(-.4,.7,.3)));
    float stripes = .35 + .63*smoothstep(.3,.9,sin(reflection.y*8.+uTime*.8));
    float sparkle = pow(max(0.,dot(reflection, normalize(vec3(.5,.53,.84)))),5.);
    vec3 c = mix(uColor,uRimColor,fresnel)*(.06+light*light*.93+stripes*.36);
    c += vec3(.62,.82,.94)*sparkle + fresnel*.38;
    c += vec3(.015,.036,.11)*(1.-light);
    c += .018*sin(90.*vUv.y-uTime*2.);
    gl_FragColor = vec4(c, .5 + uOpacity);
  }
`;

function isOverdueOrToday(dueDate: string | null, status: SubTaskStatus): boolean {
  if (!dueDate || status === "Completed" || status === "Cancelled") return false;
  const [y, m, d] = dueDate.slice(0, 10).split("-").map(Number);
  if (!y || !m || !d) return false;
  const now = new Date();
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  const due = new Date(y, m - 1, d);
  return due <= today;
}

function ParentAnchorCore({
  completed,
  total,
  reduced,
}: {
  completed: number;
  total: number;
  reduced: boolean;
}) {
  const meshRef = useRef<THREE.Mesh>(null);
  const prismMatRef = useRef<THREE.ShaderMaterial>(null);
  const baseMatRef = useRef<THREE.ShaderMaterial>(null);

  const ratio = total > 0 ? completed / total : 0;
  const progressArc = Math.max(0.08, ratio * Math.PI * 2);

  const initialPrismUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color("#88e9b6") },
      uRimColor: { value: new THREE.Color(ratio >= 1 ? "#c1fb68" : "#80daff") },
      uOpacity: { value: 0.48 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  const initialBaseUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color("#22d3ee") },
      uActive: { value: 1 },
    }),
    []
  );

  useEffect(() => {
    if (prismMatRef.current) {
      (prismMatRef.current.uniforms.uRimColor.value as THREE.Color).set(
        ratio >= 1 ? "#c1fb68" : "#80daff"
      );
    }
  }, [ratio]);

  useFrame((_, delta) => {
    if (reduced) return;
    const dt = Math.min(delta, 0.05);
    if (prismMatRef.current) prismMatRef.current.uniforms.uTime.value += dt;
    if (baseMatRef.current) baseMatRef.current.uniforms.uTime.value += dt;
    if (meshRef.current) meshRef.current.rotation.y += dt * 0.28;
  });

  return (
    <group position={[0, 0.15, 0]}>
      <mesh ref={meshRef}>
        <dodecahedronGeometry args={[0.88, 0]} />
        <shaderMaterial
          ref={prismMatRef}
          vertexShader={hologramPrismVertex}
          fragmentShader={crystalFragment}
          uniforms={initialPrismUniforms}
          transparent
        />
      </mesh>

      <mesh rotation={[.9, 0, -.3]}>
        <torusGeometry args={[1.12, .015, 8, 100]} />
        <meshBasicMaterial color="#c1fb68" transparent opacity={.84} />
      </mesh>

      {/* 3D Completion Progress Arc */}
      <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, -0.52, 0]}>
        <torusGeometry args={[1.15, 0.02, 8, 48]} />
        <meshBasicMaterial color="#475569" transparent opacity={0.32} />
      </mesh>
      {completed > 0 && (
        <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, -0.51, 0]}>
          <torusGeometry args={[1.15, 0.036, 10, 48, progressArc]} />
          <meshStandardMaterial color="#c1fb68" emissive="#c1fb68" emissiveIntensity={0.85} />
        </mesh>
      )}

      <mesh position={[0, -0.56, 0]} rotation={[-Math.PI / 2, 0, 0]}>
        <planeGeometry args={[3.4, 3.4]} />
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

function ConstellationBurst({
  position,
  color,
  reduced,
}: {
  position: [number, number, number];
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
    [color]
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(color);
      matRef.current.uniforms.uTime.value = 0;
    }
  }, [color]);

  useFrame((_, delta) => {
    if (reduced || !matRef.current) return;
    matRef.current.uniforms.uTime.value += Math.min(delta, 0.05) * 2.4;
  });

  return (
    <mesh position={[position[0], position[1] - 0.45, position[2]]} rotation={[-Math.PI / 2, 0, 0]}>
      <planeGeometry args={[2.1, 2.1]} />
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

function SubTaskNode3D({
  item,
  position,
  selected,
  hovered,
  geometries,
  reduced,
  onSelect,
  onHover,
}: {
  item: SubTask;
  position: [number, number, number];
  selected: boolean;
  hovered: boolean;
  geometries: {
    inProgress: THREE.BufferGeometry;
    inReview: THREE.BufferGeometry;
    completed: THREE.BufferGeometry;
    pending: THREE.BufferGeometry;
    cancelled: THREE.BufferGeometry;
  };
  reduced: boolean;
  onSelect: (id: number) => void;
  onHover: (id: number | null) => void;
}) {
  const groupRef = useRef<THREE.Group>(null);
  const ringRef = useRef<THREE.Mesh>(null);
  const matRef = useRef<THREE.ShaderMaterial>(null);
  const spawnRef = useRef(reduced ? 1 : 0.2);

  const color = STATUS_COLORS[item.status] ?? "#22d3ee";
  const active = selected || hovered;
  const urgent = isOverdueOrToday(item.dueDate, item.status);
  const prioScale = item.priority === "Critical" ? 1.22 : item.priority === "High" ? 1.1 : 1.0;

  const nodeGeo =
    item.status === "Completed"
      ? geometries.completed
      : item.status === "InReview"
        ? geometries.inReview
        : item.status === "InProgress"
          ? geometries.inProgress
          : item.status === "Cancelled"
            ? geometries.cancelled
            : geometries.pending;

  const initialUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uColor: { value: new THREE.Color(color) },
      uRimColor: { value: new THREE.Color(selected ? "#fbbf24" : urgent ? "#fb7185" : color) },
      uOpacity: { value: 0.48 },
    }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    []
  );

  useEffect(() => {
    if (matRef.current) {
      (matRef.current.uniforms.uColor.value as THREE.Color).set(color);
      (matRef.current.uniforms.uRimColor.value as THREE.Color).set(
        selected ? "#fbbf24" : urgent ? "#fb7185" : color
      );
    }
  }, [color, selected, urgent]);

  useFrame((_, delta) => {
    const dt = Math.min(delta, 0.05);
    if (matRef.current && !reduced) {
      matRef.current.uniforms.uTime.value += dt;
    }
    if (groupRef.current) {
      if (spawnRef.current < 1) {
        spawnRef.current = Math.min(1, spawnRef.current + dt * 3.5);
      }
      groupRef.current.scale.setScalar(prioScale * (active ? 1.22 : 1.0) * spawnRef.current);
      if (!reduced) {
        groupRef.current.rotation.y += dt * (active ? 0.9 : item.status === "InProgress" ? 0.55 : 0.28);
      }
    }
    if (ringRef.current && !reduced) {
      ringRef.current.rotation.z -= dt * 0.9;
    }
  });

  const participantCount = Math.min(
    item.participants?.length ?? (item.assigneeUserId != null ? 1 : 0),
    5
  );

  return (
    <group ref={groupRef} position={position}>
      <mesh
        geometry={nodeGeo}
        onClick={(e) => {
          e.stopPropagation();
          if (e.delta < 6) onSelect(item.id);
        }}
        onPointerOver={(e) => {
          e.stopPropagation();
          onHover(item.id);
        }}
        onPointerOut={() => {
          onHover(null);
        }}
      >
        <shaderMaterial
          ref={matRef}
          vertexShader={hologramPrismVertex}
          fragmentShader={crystalFragment}
          uniforms={initialUniforms}
          transparent
        />
      </mesh>

      {item.status === "InProgress" && (
        <mesh ref={ringRef} rotation={[Math.PI / 2.6, 0.25, 0]}>
          <torusGeometry args={[0.56, 0.02, 8, 32]} />
          <meshBasicMaterial color="#22d3ee" transparent opacity={0.85} />
        </mesh>
      )}

      {item.status === "InReview" && (
        <mesh rotation={[-Math.PI / 2.4, -0.25, 0]}>
          <torusGeometry args={[0.6, 0.02, 8, 32]} />
          <meshBasicMaterial color="#a78bfa" transparent opacity={0.85} />
        </mesh>
      )}

      {(selected || item.status === "Completed" || urgent) && (
        <mesh rotation={[Math.PI / 2, 0, 0]}>
          <torusGeometry args={[urgent ? 0.68 : 0.62, urgent ? 0.026 : 0.022, 8, 32]} />
          <meshBasicMaterial
            color={selected ? "#fbbf24" : urgent ? "#fb7185" : "#34d399"}
            transparent
            opacity={0.9}
          />
        </mesh>
      )}

      {Array.from({ length: participantCount }).map((_, idx) => {
        const angle = (idx / Math.max(participantCount, 1)) * Math.PI * 2;
        return (
          <mesh key={idx} position={[Math.cos(angle) * 0.66, 0.28, Math.sin(angle) * 0.66]}>
            <sphereGeometry args={[0.06, 8, 8]} />
            <meshStandardMaterial color="#38bdf8" emissive="#22d3ee" emissiveIntensity={0.8} />
          </mesh>
        );
      })}
    </group>
  );
}

function ConstellationScene({
  items,
  person,
  clearPerson,
  selectedId,
  materializedId,
  transitionEvent,
  resetKey,
  hoveredId,
  onHover,
  indexOffset,
  labels,
  linkedIds,
  onSelect,
  reduced,
}: {
  items: SubTask[];
  person?: AssignmentFocus;
  clearPerson: () => void;
  selectedId: number | null;
  materializedId: number | null;
  transitionEvent: SubTaskTransitionEvent | null;
  resetKey: number;
  hoveredId: number | null;
  onHover: (id: number | null) => void;
  indexOffset: number;
  labels: RefObject<HTMLDivElement | null>;
  linkedIds: Set<number>;
  onSelect: (id: number) => void;
  reduced: boolean;
}) {
  const { width, height } = useThree(state => state.size);
  const aspect = width / Math.max(1, height);
  const completedCount = items.filter((st) => st.status === "Completed").length;

  const geometries = useMemo(
    () => ({
      inProgress: new THREE.IcosahedronGeometry(0.38, 0),
      inReview: new THREE.OctahedronGeometry(0.4, 0),
      completed: new THREE.DodecahedronGeometry(0.38, 0),
      pending: new THREE.BoxGeometry(0.5, 0.5, 0.5),
      cancelled: new THREE.TetrahedronGeometry(0.38, 0),
    }),
    []
  );

  useEffect(() => {
    return () => {
      geometries.inProgress.dispose();
      geometries.inReview.dispose();
      geometries.completed.dispose();
      geometries.pending.dispose();
      geometries.cancelled.dispose();
    };
  }, [geometries]);

  const positioned = useMemo(() => {
    const group = items.slice(indexOffset, indexOffset + 8);
    const count = group.length;
    return group.map((item, idx) => {
      const angle = (idx / count) * Math.PI * 2 - Math.PI*.5 + (count < 3 ? Math.PI*.5 : .22);
      // Keep the back orbit clear of the center and the front orbit clear of the labels.
      const reach = Math.min(4.65, 2.63*aspect);
      return {
        item,
        position: [Math.cos(angle)*reach, .2, Math.sin(angle)*(2.7 - .5*Math.sin(angle))] as [number, number, number],
        color: STATUS_COLORS[item.status] ?? "#22d3ee",
      };
    });
  }, [items, indexOffset, aspect]);

  const projector = useMemo(() => new THREE.Vector3(), []);
  // Keep native controls aligned while the camera glides or the user drags.
  // The projection runs inside the existing render loop, without React state.
  useFrame(({ camera }) => {
    const elements = labels.current?.children;
    if (!elements) return;
    const gutter = width < 445 || positioned.length > 6 ? 24 : Math.min(69, width * .12 + 5);
    for (let i = 0; i < positioned.length; i++) {
      const label = elements[i] as HTMLElement | undefined;
      if (!label) continue;
      const p = projector.set(...positioned[i].position).project(camera);
      const x = (p.x + 1) * width * .5;
      const y = (1 - p.y) * height * .5;
      const offset = y < height*.36 ? -29 : 31;
      const left = THREE.MathUtils.clamp(x, gutter, width - gutter);
      const top = THREE.MathUtils.clamp(y + offset, 20, height - 16);
      label.style.setProperty("visibility", Math.abs(p.x) > 1 || Math.abs(p.y) > 1 ? "hidden" : "visible");
      label.style.setProperty("transform", `translate3d(${Math.round(left)}px, ${Math.round(top)}px, 0) translate(-50%, -50%)`);
    }
  });

  const selectedNode = positioned.find((p) => p.item.id === selectedId) ?? null;
  const activeNode = positioned.find(p => p.item.id === (hoveredId ?? selectedId));
  // A bright arc means the two subtasks share an assignee, even in a group assignment.
  const sharedArcs = useMemo(() => {
    if (!activeNode || !linkedIds.size) return [];
    const a = activeNode.position;
    return positioned.filter(node => linkedIds.has(node.item.id)).map(({ item, position: b }) => {
      const dx = b[0] - a[0], dz = b[2] - a[2];
      const mid: [number, number, number] = [(a[0]+b[0])*.5 - dz*.15, .98, (a[2]+b[2])*.5 + dx*.15];
      return { id: item.id, path: [a, mid, b] };
    });
  }, [activeNode, linkedIds, positioned]);
  const burstTargetId = transitionEvent?.subTaskId ?? materializedId;
  const burstNode = burstTargetId != null ? positioned.find((p) => p.item.id === burstTargetId) : null;
  const burstColor = transitionEvent
    ? TRANSITION_COLORS[transitionEvent.kind]
    : burstNode?.color ?? "#22d3ee";

  const { cameraPos, lookAt } = useMemo(() => {
    const focus = selectedNode?.position;
    const x = (focus?.[0] ?? 0)*.34;
    const z = (focus?.[2] ?? 0)*.28;
    return {
      cameraPos: [x, focus ? 6.7 : 7.9, (focus ? 5.4 : 6.4) + z] as [number, number, number],
      lookAt: [x, .07, z] as [number, number, number],
    };
  }, [selectedNode]);

  return (
    <>
      <ambientLight intensity={0.9} />
      <directionalLight position={[5, 8, 6]} intensity={1.15} />
      <pointLight position={[-5, 3, -4]} intensity={0.6} color="#a78bfa" />

      <OrbitGrid reduced={reduced} />
      {person?.id ? <AssignmentStar person={person} reduced={reduced} onReset={clearPerson}/>
        : <ParentAnchorCore completed={completedCount} total={items.length} reduced={reduced} />}

      {sharedArcs.map(arc =>
        <WorkflowRouteMesh key={arc.id} points={arc.path} highlighted color="#c1fb68"
          reduced={reduced} radius={.022} speed={.6} />)}
      {positioned.map((node, idx) => {
        const highlighted =
          node.item.id === selectedId || node.item.id === hoveredId;
        const mid: [number, number, number] = [
          node.position[0] * 0.5,
          Math.max(0.15, node.position[1]) + 0.72,
          node.position[2] * 0.5,
        ];
        return (
          <group key={node.item.id}>
            <WorkflowRouteMesh
              points={[[0, 0.15, 0], mid, node.position]}
              color={node.color}
              highlighted={highlighted}
              speed={highlighted ? 0.95 : 0.55}
              radius={0.024}
              reduced={reduced}
              pulseOffset={(idx * 0.25) % 1}
            />
            <SubTaskNode3D
              item={node.item}
              position={node.position}
              selected={node.item.id === selectedId}
              hovered={node.item.id === hoveredId}
              geometries={geometries}
              reduced={reduced}
              onSelect={onSelect}
              onHover={onHover}
            />
          </group>
        );
      })}

      {burstNode && (
        <ConstellationBurst
          key={`burst-${burstNode.item.id}-${transitionEvent?.nonce ?? "mat"}`}
          position={burstNode.position}
          color={burstColor}
          reduced={reduced}
        />
      )}

      <CameraRig
        targetPosition={cameraPos}
        lookAt={lookAt}
        focusTrigger={`${selectedId ?? "overview"}:${resetKey}:${items.length}`}
        reduced={reduced}
        embedded
        minDistance={3.2}
        maxDistance={15}
      />
    </>
  );
}

export default function SubTaskConstellationCanvas({
  items,
  person,
  clearPerson,
  selectedId,
  panelId,
  materializedId,
  transitionEvent,
  onSelect,
  listRef,
  busy,
  reduced,
}: {
  items: SubTask[];
  person?: AssignmentFocus;
  clearPerson: () => void;
  selectedId: number | null;
  panelId: string;
  materializedId: number | null;
  transitionEvent: SubTaskTransitionEvent | null;
  onSelect: (id: number | null) => void;
  listRef: RefObject<HTMLUListElement | null>;
  busy: boolean;
  reduced: boolean;
}) {
  const ui = useUiText();
  const statusLabel = useTaskStatusLabel();
  const [resetKey, setResetKey] = useState(0);
  const [hoveredId, setHoveredId] = useState<number | null>(null);
  const container = useRef<HTMLDivElement>(null);
  const motion = useVisibleMotion(container);
  const labels = useRef<HTMLDivElement>(null);
  const { language } = useLocale();
  const [anchor, setAnchor] = useState<{id:number; selection:number|null} | null>(null);
  const hoverIndex = items.findIndex(item => item.id === hoveredId);
  const selectionIndex = items.findIndex(item => item.id === selectedId);
  const focusIndex = hoverIndex >= 0 ? hoverIndex : selectionIndex;
  const anchorIndex = anchor?.selection === selectedId ? items.findIndex(item=>item.id===anchor.id) : -1;
  const indexOffset = Math.floor(Math.max(0, hoverIndex<0 && anchorIndex>=0 ? anchorIndex : focusIndex) / 8)*8;
  function browse(offset:number) {
    const next = items[indexOffset + offset*8];
    if (!next) return;
    setAnchor({id:next.id, selection:selectedId});
    setHoveredId(null);
    // Move only the index, keeping the map and keyboard focus in place.
    const list = listRef.current;
    const row = list?.querySelector<HTMLElement>(`[data-subtask="${next.id}"]`);
    if (list && row) list.scrollTop += row.getBoundingClientRect().top - list.getBoundingClientRect().top - 3;
  }
  function choose(id:number | null) {
    setAnchor(null);
    setResetKey(0);
    onSelect(id === selectedId ? null : id);
  }
  const linkedIds = useMemo(() => {
    const origin = items[focusIndex];
    const ids = new Set(origin ? assigneeIds(origin) : []);
    const links = new Set<number>();
    if (origin && ids.size && !person) {
      for (const item of items) {
        if (item.id !== origin.id && assigneeIds(item).some(id => ids.has(id))) links.add(item.id);
      }
    }
    return links;
  }, [items, focusIndex, person]);

  return (
    <div className="st-constellation" aria-label={ui("subtasks.constellationLabel")}>
      <div className="st-constellation__canvas" ref={container} data-hover={hoveredId != null}>
        <Canvas
          frameloop={reduced || !motion ? "demand" : "always"}
          dpr={[1, 1.6]}
          camera={{ position: [0, 7.9, 6.4], fov: 44 }}
          gl={{ alpha: true, antialias: true }}
        >
          <ConstellationScene
            items={items}
            person={person}
            clearPerson={clearPerson}
            selectedId={selectedId}
            materializedId={materializedId}
            transitionEvent={transitionEvent}
            resetKey={resetKey}
            hoveredId={hoveredId}
            onHover={setHoveredId}
            indexOffset={indexOffset}
            labels={labels}
            linkedIds={linkedIds}
            onSelect={choose}
            reduced={reduced || !motion}
          />
        </Canvas>
        <div ref={labels} className="st-map-labels" data-dense={items.length-indexOffset > 6}>
          {items.slice(indexOffset, indexOffset + 8).map((item, idx) =>
            <button type="button" className="st-map-label" key={item.id} data-lit={item.id === selectedId || item.id === hoveredId}
              data-linked={linkedIds.has(item.id)} tabIndex={-1} title={item.title} aria-label={item.title}
              onClick={() => choose(item.id)}
              onPointerEnter={() => setHoveredId(item.id)} onPointerLeave={() => setHoveredId(null)}>
              <span style={{ color: STATUS_COLORS[item.status] }}>{String(idx+1+indexOffset).padStart(2, "0")}</span>
              <b>{item.title}</b>
            </button>)}
        </div>
        <div className="st-constellation__overlay-top">
          {person ? <button type="button" className="st-focus-person" onClick={clearPerson}
            title={language==="tr" ? "Tüm kişilere dön" : "Show all people"}>
            <Users size={14}/><span>{person.name || (person.id ? "#"+person.id : ui("common.unassigned"))}</span><X size={14}/>
          </button> : linkedIds.size ? <span className="st-constellation__anchor-tag st-constellation__anchor-tag--linked">
            <Users size={14} aria-hidden="true" />{language==="tr" ? "Ortak kişi" : "Shared assignee"} · {linkedIds.size + 1}
          </span> : <span className="st-constellation__anchor-tag"><Orbit size={14} aria-hidden="true" />
            {ui("subtasks.viewSpatial")}
          </span>}
          <button
            type="button"
            className="secondary-button"
            onClick={() => {
              setResetKey((k) => k + 1);
              setAnchor(null);
              onSelect(null);
            }}
          >
            <Scan size={14} aria-hidden="true" />{ui("subtasks.resetConstellation")}
          </button>
        </div>
        {items.length>8 && <div className="st-map-page">
          <button type="button" aria-label={ui("dashboard.previous")} onClick={()=>browse(-1)} disabled={!indexOffset}><ChevronLeft size={14}/></button>
          <span aria-live="polite">{indexOffset+1}–{Math.min(indexOffset+8, items.length)} / {items.length}</span>
          <button type="button" aria-label={ui("dashboard.next")} onClick={()=>browse(1)} disabled={indexOffset+8>=items.length}><ChevronRight size={14}/></button>
        </div>}
      </div>

      <ul className="st-constellation__nodes" ref={listRef} aria-busy={busy}>
        {items.map((item, index) => {
          const isSelected = item.id === selectedId;
          const color = STATUS_COLORS[item.status] ?? "#22d3ee";
          return (
            <li key={item.id} data-selected={isSelected} data-lit={item.id === hoveredId} data-linked={linkedIds.has(item.id)}>
              <button
                type="button"
                className={`st-node-chip${isSelected ? " st-node-chip--active" : ""}`}
                data-subtask={item.id}
                aria-expanded={isSelected}
                onPointerEnter={() => setHoveredId(item.id)} onPointerLeave={() => setHoveredId(null)}
                onFocus={() => setHoveredId(item.id)} onBlur={() => setHoveredId(null)}
                aria-controls={isSelected ? panelId : undefined}
                onClick={() => choose(item.id)}
              >
                <span className="st-node-chip__number" aria-hidden="true"><i style={{ background: color }} />
                  {String(index + 1).padStart(2, "0")}
                </span>
                <span className="st-node-chip__body">
                  <strong title={item.title}>{item.title}</strong>
                  <small>{statusLabel(item.status)}
                    {item.dueDate && <time dateTime={item.dueDate} data-urgent={isOverdueOrToday(item.dueDate, item.status)}>
                      <CalendarDays size={12} aria-hidden="true" />
                      {formatDate(item.dueDate.slice(0, 10), { day: "numeric", month: "short" }, language)}
                    </time>}
                  </small>
                </span>
                {item.participants?.length ? (
                  <span className="st-assignee-avatars" title={item.participants.map(p => p.userName).join(", ")}>
                    {item.participants.length > 1 && <Users size={14} aria-hidden="true" />}
                    {item.participants.length === 1
                      ? <span className="st-node-chip__name">{item.participants[0].userName}</span>
                      : <span className="tw-route__sr">{item.participants.map(p => p.userName).join(", ")}</span>}
                    {item.participants.slice(0, 2).map((p) => (
                      <span key={p.assignmentId} className="st-person" data-color={p.userId%5}>
                        <Avatar name={p.userName} />
                      </span>
                    ))}
                    {item.participants.length > 2 && <span>+{item.participants.length - 2}</span>}
                  </span>
                ) : item.assigneeUserName ? (
                  <span className="st-node-chip__assignee">{item.assigneeUserName}</span>
                ) : null}
                <ChevronRight size={15} aria-hidden="true" />
              </button>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
