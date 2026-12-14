import { describe, expect, it } from 'vitest';
import { autoLayout, findBranchScope, focusableNode, reconcileNodes, scopeLabel } from './layout';
import { addStep, getStep, inspectWorkflow, mutate, parseJson, type JsonObject } from './model';

describe('in-memory graph layout', () => {
  it('retains moved positions by surviving ID, places new nodes and forgets deleted nodes', () => {
    const first = inspectWorkflow(parseJson('{"Steps":[{"Id":"a","StepType":"X"},{"Id":"b","StepType":"X"}]}'));
    const nodes = reconcileNodes(first, []);
    nodes[0].position = { x: 523, y: -84 };
    const next = inspectWorkflow(parseJson('{"Steps":[{"Id":"b","StepType":"X"},{"Id":"a","StepType":"Changed"},{"Id":"c","StepType":"X"}]}'));
    const updated = reconcileNodes(next, nodes);
    expect(updated.find(node => node.id === 'a')?.position).toEqual({ x: 523, y: -84 });
    expect(updated.find(node => node.id === 'b')?.position).toEqual(nodes[1].position);
    expect(updated.find(node => node.id === 'c')?.position).toEqual({ x: 960, y: 0 });
    expect(String(updated.find(node => node.id === 'a')?.data.label)).toContain('Changed');
    const final = reconcileNodes(inspectWorkflow(parseJson('{"Steps":[{"Id":"c","StepType":"X"}]}')), updated);
    expect(final.map(node => node.id)).toEqual(['c']);
  });

  it('uses catalog labels and avoids placing a new node over a moved node', () => {
    const graph = inspectWorkflow(parseJson('{"Steps":[{"Id":"a","StepType":"Acme.One, Assembly"},{"Id":"b","Name":"Friendly","StepType":"Acme.Two, Assembly"}]}'));
    const nodes = reconcileNodes(graph, [{ id: 'a', position: { x: 240, y: 0 }, data: {} }], new Map([['Acme.Two, Assembly', 'Two from catalog']]));
    expect(nodes[0].position).toEqual({ x: 240, y: 0 });
    expect(nodes[1].position).toEqual({ x: 480, y: 0 });
    expect(nodes[1].data).toEqual({ id: 'b', name: 'Friendly', label: 'Two from catalog' });
    expect(nodes[0].data.label).toBe('One');
  });

  it('only considers the requested measured node ready for viewport focus', () => {
    const nodes = [
      { id: 'ready', position: { x: 0, y: 0 }, data: {}, measured: { width: 200, height: 78 } },
      { id: 'waiting', position: { x: 1, y: 0 }, data: {}, measured: { width: 200, height: 0 } },
    ];
    expect(focusableNode(nodes, 'ready')?.id).toBe('ready');
    expect(focusableNode(nodes, 'waiting')).toBeUndefined();
    expect(focusableNode(nodes, 'missing')).toBeUndefined();
    expect(focusableNode(nodes, null)).toBeUndefined();
  });

  it('finds and labels a newly created nested Do branch and inserts into it', () => {
    const workflow = parseJson('{"Steps":[{"Id":"outer","StepType":"X","Do":[[{"Id":"inner","StepType":"X"}]]}]}') as JsonObject;
    const path = inspectWorkflow(workflow).steps.find(step => step.id === 'inner')!.path;
    const updated = mutate(workflow, copy => { getStep(copy, path).Do = [[]]; });
    const graph = inspectWorkflow(updated);
    const branch = findBranchScope(graph, path, 0)!;
    expect(scopeLabel(graph, branch)).toBe('Workflow root / outer Do branch 1 / inner Do branch 1');
    expect(findBranchScope(graph, path, 1)).toBeUndefined();
    expect(inspectWorkflow(addStep(updated, branch, { Id: 'child', StepType: 'X' })).steps.find(step => step.id === 'child')?.scope).toBe(branch.key);
    expect(getStep(workflow, path).Do).toBeUndefined();
  });

  it('lays out connected branches before their continuation without overlapping nodes', () => {
    const graph = inspectWorkflow(parseJson('{"Steps":[{"Id":"start","StepType":"X","NextStepId":"fork"},{"Id":"fork","StepType":"X","Do":[[{"Id":"left","StepType":"X"}],[{"Id":"right","StepType":"X"}]],"NextStepId":"finish"},{"Id":"finish","StepType":"X"}]}'));
    const previous = reconcileNodes(graph, []);
    const laidOut = autoLayout(graph, previous);
    const position = (id: string) => laidOut.find(node => node.id === id)!.position;
    expect(position('fork').y).toBeGreaterThan(position('start').y);
    expect(position('left').y).toBeGreaterThan(position('fork').y);
    expect(position('right').y).toBeGreaterThan(position('fork').y);
    expect(position('finish').y).toBeGreaterThan(position('left').y);
    expect(position('finish').y).toBeGreaterThan(position('right').y);
    expect(Math.abs(position('left').x - position('right').x)).toBeGreaterThanOrEqual(200);
    expect(previous[0].position).toEqual({ x: 0, y: 0 });
  });

  it('is deterministic for cycles, disconnected steps and measured node sizes', () => {
    const graph = inspectWorkflow(parseJson('{"Steps":[{"Id":"a","StepType":"X","NextStepId":"b"},{"Id":"b","StepType":"X","NextStepId":"a"},{"Id":"isolated","StepType":"X"}]}'));
    const previous = reconcileNodes(graph, []).map((node, index) => ({ ...node, measured: { width: 200, height: index === 1 ? 220 : 80 } }));
    const first = autoLayout(graph, previous);
    expect(autoLayout(graph, previous)).toEqual(first);
    expect(first.map(node => node.id)).toEqual(['a', 'b', 'isolated']);
    for (const [index, node] of first.entries()) for (const other of first.slice(index + 1)) {
      const overlapX = node.position.x < other.position.x + (other.measured?.width ?? 0) && node.position.x + (node.measured?.width ?? 0) > other.position.x;
      const overlapY = node.position.y < other.position.y + (other.measured?.height ?? 0) && node.position.y + (node.measured?.height ?? 0) > other.position.y;
      expect(overlapX && overlapY).toBe(false);
    }
  });

  it('places a continuation after nested branch endpoints without editing the workflow', () => {
    const source = parseJson('{"Steps":[{"Id":"outer","StepType":"X","Do":[[{"Id":"inner","StepType":"X","Do":[[{"Id":"leaf","StepType":"X"}]]}]],"NextStepId":"done"},{"Id":"done","StepType":"X"}]}') as JsonObject;
    const original = structuredClone(source);
    const graph = inspectWorkflow(source);
    const laidOut = autoLayout(graph, reconcileNodes(graph, []));
    const position = (id: string) => laidOut.find(node => node.id === id)!.position;
    expect(position('done').y).toBeGreaterThan(position('leaf').y);
    expect(source).toEqual(original);
  });
});
