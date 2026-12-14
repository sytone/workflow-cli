import { describe, expect, it } from 'vitest';
import { reconcileNodes } from './layout';
import { inspectWorkflow, parseJson } from './model';

describe('in-memory graph layout', () => {
  it('retains moved positions by surviving ID, places new nodes and forgets deleted nodes', () => {
    const first = inspectWorkflow(parseJson('{"Steps":[{"Id":"a","StepType":"X"},{"Id":"b","StepType":"X"}]}'));
    const nodes = reconcileNodes(first, []);
    nodes[0].position = { x: 523, y: -84 };
    const next = inspectWorkflow(parseJson('{"Steps":[{"Id":"b","StepType":"X"},{"Id":"a","StepType":"Changed"},{"Id":"c","StepType":"X"}]}'));
    const updated = reconcileNodes(next, nodes);
    expect(updated.find(node => node.id === 'a')?.position).toEqual({ x: 523, y: -84 });
    expect(updated.find(node => node.id === 'b')?.position).toEqual(nodes[1].position);
    expect(updated.find(node => node.id === 'c')?.position).toEqual({ x: 480, y: 0 });
    expect(String(updated.find(node => node.id === 'a')?.data.label)).toContain('Changed');
    const final = reconcileNodes(inspectWorkflow(parseJson('{"Steps":[{"Id":"c","StepType":"X"}]}')), updated);
    expect(final.map(node => node.id)).toEqual(['c']);
  });
});
