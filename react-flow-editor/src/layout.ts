import type { Node } from '@xyflow/react';
import type { Graph } from './model';

/** Keep surviving node positions while refreshing labels and assigning new defaults. */
export function reconcileNodes(graph: Graph, previous: Node[]): Node[] {
  const existing = new Map(previous.map(node => [node.id, node]));
  const scopeCounts = new Map<string, number>();
  return graph.steps.map(step => {
    const index = scopeCounts.get(step.scope) ?? 0;
    scopeCounts.set(step.scope, index + 1);
    const lane = graph.scopes.findIndex(scope => scope.key === step.scope);
    const old = existing.get(step.id);
    return {
      ...old,
      id: step.id,
      position: old?.position ?? { x: index * 240, y: lane * 160 },
      data: { label: `${step.id}\n${String(step.step.StepType).split(',')[0].split('.').pop()}\n${graph.scopes[lane]?.label ?? step.scope}` },
      style: { whiteSpace: 'pre-line', minWidth: 180 },
    };
  });
}
