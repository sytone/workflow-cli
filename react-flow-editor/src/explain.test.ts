import { describe, expect, it } from 'vitest';
import { branchLabel, controlDetails, controlPreview, explainStep, isControlFlow, nextLinkLabel } from './explain';
import { reconcileNodes, scopeLabel } from './layout';
import { inspectWorkflow } from './model';
import { decisionConditions } from './decision';

describe('step explanations', () => {
  it('explains saved-outcome routing without inventing Do branches for the If / else wrapper', () => {
    const graph = inspectWorkflow({ Steps: [
      { Id: 'gate', StepType: 'IfElseType', Inputs: { Expression: 'data["ready"]' }, SelectNextStep: { yes: decisionConditions.true, no: decisionConditions.else } },
      { Id: 'yes', StepType: 'X' }, { Id: 'no', StepType: 'X' },
    ] });
    const explanation = explainStep(graph, graph.steps[0], 'decision').join(' ');
    expect(explanation).toContain('evaluates Expression once');
    expect(explanation).toContain('True path: yes');
    expect(explanation).toContain('Else (false) path: no');
    expect(explanation).not.toContain('No Do branches are configured');
    expect(controlPreview(graph.steps[0].step, 'decision')).toContain('data["ready"]');
  });

  it('distinguishes native multi-way Decide from paired Boolean routing', () => {
    const graph = inspectWorkflow({ Steps: [
      { Id: 'route', StepType: 'NativeDecide', Inputs: { Expression: 'data["route"]' }, SelectNextStep: { build: 'Convert.ToString(outcome) == "build"', review: 'Convert.ToString(outcome) == "review"', other: 'Convert.ToString(outcome) != "build" && Convert.ToString(outcome) != "review"' } },
      { Id: 'build', StepType: 'X' }, { Id: 'review', StepType: 'X' }, { Id: 'other', StepType: 'X' },
    ] });
    const text = explainStep(graph, graph.steps[0], 'decide').join(' ');
    expect(isControlFlow('decide')).toBe(true);
    expect(text).toContain('Native Decide evaluates Expression once');
    expect(text).toContain('Each matching path can run');
    expect(text).toContain('no implicit default');
    expect(text).toContain('Convert.ToString(outcome) == "review"');
    expect(text).not.toContain('True path:');
    expect(text).not.toContain('No Do branches are configured');
    expect(controlPreview(graph.steps[0].step, 'decide')).toBe('Decide: data["route"]');
  });

  it('does not present a second If branch as an else', () => {
    const graph = inspectWorkflow({ Steps: [{ Id: 'gate', StepType: 'IfType', Inputs: { Condition: 'data["ready"]' }, Do: [[{ Id: 'a', StepType: 'X' }], [{ Id: 'b', StepType: 'X' }]], NextStepId: 'done' }, { Id: 'done', StepType: 'X' }] });
    const step = graph.steps[0];
    expect(branchLabel('if', 1)).toBe('True branch 2');
    expect(nextLinkLabel('if')).toBe('After If (true or false)');
    const explanation = explainStep(graph, step, 'if');
    expect(explanation.join(' ')).toContain('no implicit else');
    expect(explanation.join(' ')).toContain('data["ready"]');
    expect(explanation.join(' ')).toContain('True branch 2: b');
    expect(explanation.join(' ')).toContain('done');
    const kinds = new Map([['IfType', 'if' as const]]);
    expect(scopeLabel(graph, graph.scopes[2], kinds)).toContain('True branch 2');
    expect(reconcileNodes(graph, [], new Map(), kinds)[0].data.summary).toContain('data["ready"]');
  });

  it('explains independent Sequence branches and explicit step links', () => {
    const graph = inspectWorkflow({ Steps: [{ Id: 'fork', StepType: 'SequenceType', Do: [[{ Id: 'a', StepType: 'X' }], [{ Id: 'b', StepType: 'X' }]] }] });
    const explanation = explainStep(graph, graph.steps[0], 'sequence').join(' ');
    expect(explanation).toContain('not one after another');
    expect(explanation).toContain('NextStepId');
    expect(explanation).toContain('Parallel branch 1: a');
    expect(explanation).toContain('Parallel branch 2: b');
    expect(nextLinkLabel('sequence')).toBe('After branches');
  });

  it('reports loop configuration without evaluating expressions', () => {
    const step = { Id: 'loop', StepType: 'X', Inputs: { Collection: 'data["items"]', RunParallel: 'data["parallel"]' } };
    const text = controlDetails(step, 'foreach').join(' ');
    expect(text).toContain('data["items"]');
    expect(text).toContain('data["parallel"]');
    expect(text).toContain('context.Item');
    expect(controlDetails({ Id: 'loop', StepType: 'X' }, 'foreach').join(' ')).toContain('default: true');
    expect(controlDetails({ Id: 'gate', StepType: 'X' }, 'while').join(' ')).toContain('default: false');
    expect(controlPreview(step, 'foreach')).toContain('data["items"]');
    expect(controlPreview(step, 'foreach')).toContain('data["parallel"]');
  });

  it('preserves unknown configuration without guessing custom step semantics', () => {
    const graph = inspectWorkflow({ Steps: [{ Id: 'custom', StepType: 'External', Inputs: { Value: 'data["x"]' }, Outputs: { result: 'step.Value' }, Do: [[]], NextStepId: 'done', SelectNextStep: { done: 'data["ready"]' } }, { Id: 'done', StepType: 'X' }] });
    const text = explainStep(graph, graph.steps[0], undefined).join(' ');
    expect(text).toContain('data["x"]');
    expect(text).toContain('step.Value');
    expect(text).toContain('unknown');
    expect(text).toContain('empty');
    expect(text).toContain('unconditional NextStepId also runs');
    expect(branchLabel(undefined, 0)).toBe('Do branch 1');
  });
});
