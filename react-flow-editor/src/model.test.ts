import { describe, expect, it } from 'vitest';
import { addLink, addStep, changeLink, getStep, inspectWorkflow, parseJson, removeStep, replaceStep, type JsonObject } from './model';

/** Builds nested workflows with extension data and deliberately ordered conditions. */
function sample(): JsonObject {
  return parseJson(`{
    "Id":"flow", "Version":1, "Extension":{"a":"keep"},
    "Steps":[
      {"Id":"container","StepType":"Container, Assembly","Custom":{"x":1},
        "Do":[[{"Id":"inner1","StepType":"X","NextStepId":"inner2"},{"Id":"inner2","StepType":"X"}],[]],
        "SelectNextStep":{"end":"data[\\"ready\\"]","other":"data[\\"fallback\\"]"}},
      {"Id":"end","StepType":"X"},{"Id":"other","StepType":"X"}
    ]
  }`) as JsonObject;
}

describe('faithful JSON parsing', () => {
  it('rejects duplicate keys at any depth and precision loss before parsing', () => {
    expect(() => parseJson('{"x":{"a":1,"a":2}}')).toThrow(/Duplicate/);
    expect(() => parseJson('{"x":9007199254740993}')).toThrow(/preserved exactly/);
    expect(() => parseJson('{"x":1.234567890123456789}')).toThrow(/preserved exactly/);
    expect(() => parseJson('{"x":1e999}')).toThrow(/preserved exactly/);
    expect(() => parseJson('{"x":-0}')).toThrow(/preserved exactly/);
    expect(() => parseJson('{"0":"value"}')).toThrow(/ordered/);
    expect(parseJson('{"x":1.23e2}')).toEqual({ x: 123 });
  });
  it('rejects comments, trailing commas, and malformed input', () => {
    for (const json of ['{"a":1,}', '{"a":/* x */1}', '{"a":']) expect(() => parseJson(json)).toThrow();
  });
});

describe('workflow model', () => {
  it('round-trips nested scopes, unknown fields, condition order and values', () => {
    const workflow = sample();
    const graph = inspectWorkflow(workflow);
    expect(graph.scopes).toHaveLength(3);
    expect(graph.steps.map(s => s.id)).toEqual(['container', 'inner1', 'inner2', 'end', 'other']);
    expect(graph.links.map(l => [l.source, l.target, l.expression])).toEqual([
      ['container', 'end', 'data["ready"]'], ['container', 'other', 'data["fallback"]'], ['inner1', 'inner2', undefined],
    ]);
    expect(parseJson(JSON.stringify(workflow))).toEqual(workflow);
  });
  it('rejects ambiguous IDs, missing targets and malformed branches', () => {
    expect(() => inspectWorkflow(parseJson('{"Steps":[{"Id":"a","StepType":"X"},{"Id":"a","StepType":"X"}]}'))).toThrow(/Duplicate/);
    expect(() => inspectWorkflow(parseJson('{"Steps":[{"Id":"a","StepType":"X","NextStepId":"missing"}]}'))).toThrow(/missing step/);
    expect(() => inspectWorkflow(parseJson('{"Steps":[{"Id":"a","StepType":"X","Do":[{}]}]}'))).toThrow(/branch/);
  });
  it('adds a step in the selected nested branch without changing other fields', () => {
    const original = sample();
    const scope = inspectWorkflow(original).scopes[2];
    const updated = addStep(original, scope, { Id: 'new', StepType: 'X', Custom: true });
    expect(inspectWorkflow(updated).steps.find(s => s.id === 'new')?.scope).toBe(scope.key);
    expect(original).toEqual(sample());
    expect(updated.Extension).toEqual({ a: 'keep' });
    expect(() => addStep(original, scope, { Id: 'end', StepType: 'X' })).toThrow(/Duplicate/);
  });
  it('prevents silent link and branch deletion and changing IDs', () => {
    const original = sample();
    expect(() => removeStep(original, 'inner2')).toThrow(/links/);
    expect(() => removeStep(original, 'container')).toThrow(/links/);
    expect(() => replaceStep(original, [0], { Id: 'renamed', StepType: 'X' })).toThrow(/IDs/);
    expect(original).toEqual(sample());
    const leaf = parseJson('{"Steps":[{"Id":"a","StepType":"X","Do":[]}]}') as JsonObject;
    expect(() => removeStep(leaf, 'a')).toThrow(/Do/);
  });
  it('preserves expressions and ordering when reconnecting conditional links', () => {
    const workflow = sample();
    const link = inspectWorkflow(workflow).links[0];
    const result = changeLink(workflow, link, 'container');
    expect(Object.keys(getStep(result, [0]).SelectNextStep as JsonObject)).toEqual(['container', 'other']);
    expect((getStep(result, [0]).SelectNextStep as JsonObject).container).toBe('data["ready"]');
    expect(() => changeLink(workflow, link, 'other')).toThrow(/already exists/);
    expect(() => changeLink(workflow, link, 'inner1')).toThrow(/same scope/);
    const removed = changeLink(result, { ...link, target: 'container' }, null);
    expect(Object.keys(getStep(removed, [0]).SelectNextStep as JsonObject)).toEqual(['other']);
  });
  it('safely adds next and conditional edges, rejecting duplicates and cross-scope links', () => {
    const workflow = sample();
    const next = addLink(workflow, 'end', 'other', 'next');
    expect(getStep(next, [1]).NextStepId).toBe('other');
    expect(() => addLink(next, 'end', 'container', 'next')).toThrow(/already/);
    expect(() => addLink(workflow, 'end', 'inner1', 'select', 'true')).toThrow(/cross-scope/);
    expect(() => addLink(workflow, 'container', 'end', 'select', 'true')).toThrow(/already/);
    const conditional = addLink(workflow, 'end', 'container', 'select', 'data.ok');
    expect((getStep(conditional, [1]).SelectNextStep as JsonObject).container).toBe('data.ok');
  });
});
