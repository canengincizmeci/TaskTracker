import type { UniverseNode } from "../../task-universe/types";
import type { WorkTaskPriority, WorkTaskStatus } from "../../../types/workDashboard";

export const stages: WorkTaskStatus[] = ["Pending", "InProgress", "InReview", "Completed", "Cancelled"];
export const priorities: WorkTaskPriority[] = ["Low", "Medium", "High", "Critical"];
export type MapMode = "workflow" | "priority" | "links";
export type MapGroup = WorkTaskPriority | WorkTaskStatus;
export const pigments: Record<MapGroup,string> = {
  Pending: "#ffab67", InProgress: "#55dfff", InReview: "#b29aff", Completed: "#b9fc67", Cancelled: "#b0b5c9",
  Low: "#55dfff", Medium: "#b29aff", High: "#ffab67", Critical: "#ff647e",
};
export type Point = {x: number; y: number};
type Axis = {rx: number; ry: number};
export type World = Point & { group: MapGroup; radius: number; total: number; orbits: Axis[] };
export type Satellite = Point & { node: UniverseNode; color: string };
export type Route = {from: Point; to: Point; color: string; related?: string[]; step?:number};
export type WorkMap = {
  width: number;
  height: number;
  worlds: World[];
  satellites: Satellite[];
  routes: Route[];
  cardWidth: number;
  minHeight?: number;
  zoom?: {
    groups: {key: MapGroup; tasks: UniverseNode[]}[];
    tasks: UniverseNode[];
    first: number;
    limit: number;
  };
  family?: {
    parent?: UniverseNode;
    branches: UniverseNode[];
    first: number;
    contacts: (Point & { node: UniverseNode; role: "owner" | "assignee" })[];
  };
};

export function orbitPoint(center: Point, axis: Axis, angle: number): Point {
  return {
    x: center.x + axis.rx * Math.cos(angle),
    y: center.y + axis.ry * Math.sin(angle),
  };
}

const sparseAngles = [3.47, 5.85, 4.71, 0.47, 2.66];
const tau = Math.PI * 2;
const radiusByIndex = [34, 50, 40, 36, 29];

// The lower sector belongs to the planet label. Give dense groups their own
// space before distributing the remaining width, never stack a second hit area.
function bandLayout(count: number, radius: number, halfWidth: number) {
  const double = count > 8;
  const innerX = Math.min(halfWidth-14-(double ? 32 : 0), Math.max(double ? 72 : 53, radius+30));
  const innerY = Math.max(count > 5 ? 49 : 36, radius+18);
  const axes = [{rx:innerX, ry:innerY}];
  if (double) axes.push({rx:innerX+32,ry:innerY+32});
  return axes;
}

function satellitePosition(world: World, index: number) {
  const ring = index < 8 ? 0 : 1;
  const count = ring === 0 ? Math.min(8, world.total) : world.total - 8;
  // Start left of the planet and proceed clockwise, leaving the label free.
  const angle = count <= 5 ? sparseAngles[index % 8]
    : Math.PI - .50 + (Math.PI+1) * (index-ring*8) / (count-1);
  return orbitPoint(world, world.orbits[ring], angle);
}

export const familyPageSize = 3;

function branchLayout(nodes: UniverseNode[], current: UniverseNode, width: number, height: number, first: number): WorkMap {
  const family = nodes.filter(n => n.taskId === current.taskId);
  const parent = family.find(n => n.subTaskId == null);
  const branches = family.filter(n => n.subTaskId != null);
  const satellites: Satellite[] = [], routes: Route[] = [];
  const contacts: NonNullable<WorkMap["family"]>["contacts"] = [];
  const compact = width < 650;
  const cardWidth = Math.min(352, compact ? width - 46 : width*.34);
  const radius = Math.min(compact ? 34 : 65, height * .212);
  const group = parent?.status ?? current.status;
  const world = {
    x: compact || !branches.length ? width * .5 : width * .185,
    y: compact ? branches.length ? 56 : height*.29 : height*.405,
    group, radius, total: family.length,
    orbits: [{rx:radius*1.58, ry:radius*1.23}],
  };
  if (branches.length) {
    const slice = branches.slice(first,first+familyPageSize);
    const top = compact ? 142 : 0;
    const gap = Math.min((height-top)/slice.length, 82);
    slice.forEach((node,index) => {
      const x = compact ? width/2 : width*.565;
      const y = top + (height-top)/2 + (index-(slice.length-1)/2)*gap;
      const color = pigments[node.status];
      const related = [node.id, ...(parent ? [parent.id] : [])];
      const pin = {x:x-cardWidth/2+15,y};
      satellites.push({node,x,y,color});
      routes.push({from:world,to:pin,color,related});
      if (!compact) {
        const person = {node, x:width*.88,y,role:"assignee" as const};
        contacts.push(person);
        routes.push({from:{x:x+cardWidth/2,y},to:person,color,related});
      }
    });
  } else {
    const y = compact ? height*.773 : world.y;
    const owner = {node:current,x:width*(compact ? .25 : .16),y,role:"owner" as const};
    const assignee = {node:current,x:width-owner.x,y,role:"assignee" as const};
    contacts.push(owner,assignee);
    const color = pigments[group], related = [current.id];
    routes.push({from:owner,to:world,color,related},{from:world,to:assignee,color,related});
  }
  return {width,height,worlds:[world],satellites,routes,cardWidth,family:{parent,branches,first,contacts}};
}

// Open a single orbit into two banks of named tasks. Every card has a
// distinct endpoint, so even a group filling the whole page is traversable.
export function zoomLayout(nodes: UniverseNode[], mode: "workflow" | "priority", group: MapGroup,
  width: number, height: number, first: number): WorkMap {
  const groups = (mode === "workflow" ? stages : priorities).map(key => ({
    key, tasks:nodes.filter(node => (mode === "workflow" ? node.status : node.priority) === key),
  })).filter(entry => entry.tasks.length);
  const tasks = groups.find(entry => entry.key === group)!.tasks;
  const compact = width < 720;
  const limit = compact ? 3 : 8;
  const visible = tasks.slice(first,first+limit);
  const radius = compact ? 55 : Math.min(height*.296,width*.105,145);
  const world = {
    group,x:width/2,y:compact ? 82 : height*.435,radius,total:tasks.length,
    orbits:[{rx:radius*1.36,ry:radius*1.18}],
  };
  const cardWidth = compact ? Math.min(width-46,435) : Math.min(343,width*.265);
  const satellites: Satellite[] = [];
  const routes: Route[] = [];
  visible.forEach((node,i) => {
    const side = compact ? 0 : i%2===0 ? -1 : 1;
    const bankSize = compact ? visible.length : Math.floor((visible.length+(side<0 ? 1 : 0))/2);
    const position = compact ? i : Math.floor(i/2);
    const offset = position-(bankSize-1)/2;
    const y = compact ? 202+(height-202)/2+offset*74 : height*.50+offset*Math.min(height/4,92);
    const x = compact ? width/2 : world.x+side*(width*.322+.008*width*(1-Math.abs(offset)));
    const color = pigments[node.status];
    satellites.push({node,x,y,color});
    const tip = {x:x+(side<0 ? 1 : -1)*(cardWidth/2-15),y};
    const rim = (y-world.y)/height;
    const from = compact ? world : {x:world.x+side*radius*.72,y:world.y+radius*rim*1.55};
    routes.push({from,to:tip,color,related:[node.id]});
  });
  return {width,height,worlds:[world],satellites,routes,cardWidth,zoom:{groups,tasks,first,limit}};
}

export function layoutWorkMap(nodes: UniverseNode[], mode: MapMode, width: number, height: number,
  includeCancelled: boolean, familyId?: number, first = 0): WorkMap {
  const satellites: Satellite[] = [], routes: Route[] = [], worlds: World[] = [];
  if (mode === "links") {
    const current = nodes.find(n => n.taskId === familyId) ?? nodes[0];
    if (current) return branchLayout(nodes,current,width,height,first);
    return { width,height,worlds,satellites,routes,cardWidth:0 };
  }

  const groups = mode === "priority" ? priorities : includeCancelled ? stages : stages.slice(0,4);
  const data = groups.map((group,i) => {
    const members = nodes.filter(n => (mode === "priority" ? n.priority : n.status) === group);
    return { group, i, members, minWidth: members.length > 8 ? 240 : 134 };
  });
  const rows: (typeof data)[] = [];
  for (const group of data) {
    const last = rows.at(-1);
    if (!last || last.length >= (width < 630 ? 2 : 5)
      || last.reduce((sum,entry) => sum+entry.minWidth,0)+group.minWidth > width) {
      rows.push([group]);
    } else last.push(group);
  }
  const minimums = rows.map(row => row.some(entry => entry.members.length > 8) ? 208 : 156);
  const minHeight = minimums.reduce((sum,h) => sum+h,0);
  const extra = Math.max(0,height-minHeight)/rows.length;
  let top = 0;
  rows.forEach((row,r) => {
    const band = minimums[r]+extra;
    let left = 0;
    let available = width;
    const sizes = new Map<number, number>();
    for (const entry of [...row].sort((a,b) => b.minWidth-a.minWidth)) {
      const cell = Math.max(entry.minWidth, available/(row.length-sizes.size));
      sizes.set(entry.i,cell);
      available -= cell;
    }
    row.forEach(({group, i, members}) => {
      const cell = sizes.get(i)!;
      const scale = Math.min(1.45, cell / 244, band / 224);
      const radius = Math.min(radiusByIndex[i]*scale, members.length > 8 ? (band-112)/2 : (band-82)/2);
      const orbits = bandLayout(members.length,radius,cell/2);
      const desired = rows.length > 1 ? .44 : [.51,.38,.51,.38,.51][i];
      const y = Math.min(band-radius-49,Math.max(orbits.at(-1)!.ry+15,band*desired));
      const world = {x:left+cell/2, y:top+y, radius, group, total:members.length,orbits};
      if (i) routes.push({from:worlds[i-1],to:world,color:pigments[group]});
      worlds.push(world);
      members.forEach((node,j) => {
        satellites.push({node, color:pigments[group], ...satellitePosition(world,j)});
      });
      left += cell;
    });
    top += band;
  });
  for (const satellite of satellites) {
    if (satellite.node.subTaskId == null) continue;
    const parent = satellites.find(s => s.node.taskId === satellite.node.taskId && s.node.subTaskId == null);
    if (parent) routes.push({from:parent, to:satellite, color:satellite.color, related:[parent.node.id, satellite.node.id]});
  }
  return { width, height:Math.round(top), minHeight, worlds, satellites, routes, cardWidth:0 };
}

// One curve definition is shared by the Three renderer and the SVG fallback.
export function routeControls({from,to,related}: Route, map: WorkMap, strand: number) {
  const dx = to.x-from.x;
  const dy = to.y-from.y;
  const bend = related ? (map.family || map.zoom) ? 0 : Math.sign(dx || 1)*Math.min(56, Math.hypot(dx,dy)*.24) : strand*10;
  const limit = (y: number) => Math.max(8, Math.min(map.height-8, y-bend));
  const compact = map.zoom ? map.width < 720 : map.family && map.width < 650 && map.family.branches.length;
  const x = compact ? 8 : from.x+dx*.43;
  return [{x,y:limit(from.y+dy*.05)}, {x:compact ? 8 : to.x-dx*.43,y:limit(to.y-dy*.05)}];
}

export function mapAngle(index: number, divisions: number) {
  return index * tau / divisions;
}
