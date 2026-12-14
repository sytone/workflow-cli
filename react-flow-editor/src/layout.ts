import dagre from '@dagrejs/dagre';
import type { Node } from '@xyflow/react';
import type { Graph, Scope, StepPath } from './model';
import { branchLabel, controlPreview, type ControlFlow } from './explain';

/** Arrange steps by their connections and branch scopes without changing workflow JSON. */
export function autoLayout(graph: Graph, nodes: Node[]): Node[] {
  if (!nodes.length) return [];
  const layout = new dagre.graphlib.Graph();
  layout.setGraph({ rankdir: 'TB', nodesep: 70, ranksep: 65, edgesep: 25 });
  layout.setDefaultEdgeLabel(() => ({}));
  const nodeIds = new Set(nodes.map(node => node.id));
  for (const node of nodes) {
    layout.setNode(node.id, { width: node.measured?.width || node.width || 200, height: node.measured?.height || node.height || 100 });
  }
  for (const link of graph.links) {
    if (nodeIds.has(link.source) && nodeIds.has(link.target)) layout.setEdge(link.source, link.target);
  }
  const stepsByPath = new Map(graph.steps.map(step => [JSON.stringify(step.path), step]));
  const childScopes = new Map<string, Scope[]>();
  for (const scope of graph.scopes) {
    if (!scope.parent) continue;
    const owner = stepsByPath.get(JSON.stringify(scope.parent));
    if (owner) childScopes.set(owner.id, [...(childScopes.get(owner.id) ?? []), scope]);
  }
  /** Find reachable branch endpoints, including nested branches, for layout-only join edges. */
  const branchExits = (scope: Scope): string[] => {
    const steps = graph.steps.filter(step => step.scope === scope.key);
    if (!steps.length) return [];
    const ids = new Set(steps.map(step => step.id));
    const reachable = new Set<string>(), pending = [steps[0].id];
    while (pending.length) {
      const current = pending.pop()!;
      if (reachable.has(current)) continue;
      reachable.add(current);
      pending.push(...graph.links.filter(link => link.source === current && ids.has(link.target)).map(link => link.target));
    }
    return steps.filter(step => reachable.has(step.id) && !graph.links.some(link => link.source === step.id && ids.has(link.target)))
      .flatMap(step => [step.id, ...(childScopes.get(step.id) ?? []).flatMap(branchExits)]);
  };
  for (const [ownerId, scopes] of childScopes) {
    for (const scope of scopes) {
      const entry = graph.steps.find(step => step.scope === scope.key);
      if (!entry || !nodeIds.has(ownerId) || !nodeIds.has(entry.id)) continue;
      layout.setEdge(ownerId, entry.id);
      for (const link of graph.links.filter(link => link.source === ownerId && nodeIds.has(link.target))) {
        for (const exit of branchExits(scope)) if (nodeIds.has(exit)) layout.setEdge(exit, link.target);
      }
    }
  }
  dagre.layout(layout);
  return nodes.map(node => {
    const positioned = layout.node(node.id);
    return { ...node, position: { x: positioned.x - positioned.width / 2, y: positioned.y - positioned.height / 2 } };
  });
}

/** Describe a real Do branch by its enclosing steps rather than its internal key. */
export function scopeLabel(graph: Graph, scope: Scope, kinds: ReadonlyMap<string, ControlFlow> = new Map()): string {
  if (!scope.parent) return 'Workflow root';
  const parent = graph.steps.find(step => JSON.stringify(step.path) === JSON.stringify(scope.parent));
  const enclosing = graph.scopes.find(item => item.key === parent?.scope);
  const kind = parent ? kinds.get(String(parent.step.StepType)) : undefined;
  return `${enclosing ? scopeLabel(graph, enclosing, kinds) : 'Workflow root'} / ${parent?.id ?? 'Unknown step'} ${branchLabel(kind, scope.branch ?? 0)}`;
}

/** Locate a newly created Do branch by its structural owner and branch index. */
export function findBranchScope(graph: Graph, parent: StepPath, branch: number): Scope | undefined {
  return graph.scopes.find(scope => scope.branch === branch && JSON.stringify(scope.parent) === JSON.stringify(parent));
}

/** Wait for the requested node's actual measured dimensions before focusing it. */
export function focusableNode(nodes: Node[], id: string | null): Node | undefined {
  if (id === null) return undefined;
  return nodes.find(node => node.id === id && (node.measured?.width ?? 0) > 0 && (node.measured?.height ?? 0) > 0);
}

/** Keep surviving node positions while refreshing labels and assigning new defaults. */
export function reconcileNodes(graph: Graph, previous: Node[], typeLabels: ReadonlyMap<string, string> = new Map(), kinds: ReadonlyMap<string, ControlFlow> = new Map()): Node[] {
  const existing = new Map(previous.map(node => [node.id, node]));
  const scopeCounts = new Map<string, number>();
  const occupied = previous.filter(node => graph.steps.some(step => step.id === node.id)).map(node => node.position);
  return graph.steps.map(step => {
    const index = scopeCounts.get(step.scope) ?? 0;
    scopeCounts.set(step.scope, index + 1);
    const lane = graph.scopes.findIndex(scope => scope.key === step.scope);
    const old = existing.get(step.id);
    let position = old?.position ?? { x: index * 240, y: lane * 160 };
    if (!old) {
      while (occupied.some(point => Math.abs(point.x - position.x) < 220 && Math.abs(point.y - position.y) < 120)) {
        position = { x: position.x + 240, y: position.y };
      }
      occupied.push(position);
    }
    const type = String(step.step.StepType);
    const typeLabel = typeLabels.get(type) ?? type.split(',')[0].split('.').pop() ?? type;
    const summary = controlPreview(step.step, kinds.get(type));
    return {
      ...old,
      id: step.id,
      type: 'workflowStep',
      position,
      data: { label: typeLabel, id: step.id, name: typeof step.step.Name === 'string' ? step.step.Name : '', ...(summary ? { summary } : {}) },
    };
  });
}
