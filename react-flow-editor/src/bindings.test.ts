import { describe, expect, it } from 'vitest';
import { applyBindings, createBindingDraft } from './bindings';
import { getStep, parseJson, type JsonObject } from './model';

/** Provides nested and custom bindings that must survive structured edits. */
function workflow(): JsonObject {
  return parseJson('{"Steps":[{"Id":"outer","StepType":"X","Do":[[{"Id":"child","StepType":"X","Inputs":{"Message":"data.old","Custom":{"keep":true}},"Outputs":{"data.answer":"step.Result","data.other":{"custom":true}}}]]}]}') as JsonObject;
}

describe('catalog-driven bindings', () => {
  it('updates known inputs and output destinations without losing custom fields or ordering', () => {
    const source = workflow();
    const step = getStep(source, [0, 0, 0]);
    const base = createBindingDraft(step, { Message: 'A message', Extra: 'Another input' });
    const draft = structuredClone(base);
    draft.inputs[0].value = '"data.new"';
    draft.inputs[1].enabled = true;
    draft.inputs[1].value = '42';
    draft.outputs[0].value = '"step.Other"';
    draft.outputs.push({ key: 'data.more', value: '"step.Result"' });
    const edited = getStep(applyBindings(source, [0, 0, 0], step, base, draft), [0, 0, 0]);
    expect(edited.Inputs).toEqual({ Message: 'data.new', Custom: { keep: true }, Extra: 42 });
    expect(Object.keys(edited.Inputs as JsonObject)).toEqual(['Message', 'Custom', 'Extra']);
    expect(edited.Outputs).toEqual({ 'data.answer': 'step.Other', 'data.other': { custom: true }, 'data.more': 'step.Result' });
    expect(getStep(source, [0, 0, 0])).toEqual(step);
  });
  it('removes explicitly selected bindings and preserves absent containers', () => {
    const source = workflow();
    const step = getStep(source, [0, 0, 0]);
    const base = createBindingDraft(step, { Message: 'Description' });
    const draft = structuredClone(base);
    draft.inputs[0].enabled = false;
    draft.outputs.splice(0, 1);
    const changed = getStep(applyBindings(source, [0, 0, 0], step, base, draft), [0, 0, 0]);
    expect(changed.Inputs).toEqual({ Custom: { keep: true } });
    expect(changed.Outputs).toEqual({ 'data.other': { custom: true } });
    const blank = parseJson('{"Steps":[{"Id":"a","StepType":"X"}]}') as JsonObject;
    const blankStep = getStep(blank, [0]);
    const blankDraft = createBindingDraft(blankStep, { Message: 'Description' });
    expect(getStep(applyBindings(blank, [0], blankStep, blankDraft, blankDraft), [0])).toEqual(blankStep);
  });
  it('rejects invalid values, duplicate destinations and stale drafts atomically', () => {
    const source = workflow(), step = getStep(source, [0, 0, 0]);
    const base = createBindingDraft(step, { Message: 'Description' });
    const invalid = structuredClone(base); invalid.inputs[0].value = '{"broken":';
    expect(() => applyBindings(source, [0, 0, 0], step, base, invalid)).toThrow(/Invalid JSON/);
    const duplicate = structuredClone(base); duplicate.outputs.push({ ...duplicate.outputs[0] });
    expect(() => applyBindings(source, [0, 0, 0], step, base, duplicate)).toThrow(/duplicate/i);
    const updated = workflow(); getStep(updated, [0, 0, 0]).Custom = true;
    expect(() => applyBindings(updated, [0, 0, 0], step, base, base)).toThrow(/changed/i);
    expect(source).toEqual(workflow());
  });
  it('does not replace unsupported non-object sections', () => {
    const source = parseJson('{"Steps":[{"Id":"a","StepType":"X","Inputs":"custom","Outputs":null}]}') as JsonObject;
    const step = getStep(source, [0]), draft = createBindingDraft(step, { Message: 'Description' });
    expect(draft.inputsAvailable).toBe(false); expect(draft.outputsAvailable).toBe(false);
    expect(applyBindings(source, [0], step, draft, draft)).toEqual(source);
  });
  it('treats output destinations as literal keys and enforces JSON ordering safeguards', () => {
    const source = parseJson('{"Steps":[{"Id":"a","StepType":"X","Outputs":{"__proto__":"step.Result"}}]}') as JsonObject;
    const step = getStep(source, [0]), base = createBindingDraft(step, {});
    const draft = structuredClone(base);
    draft.outputs[0].value = '"step.Other"';
    const changed = getStep(applyBindings(source, [0], step, base, draft), [0]);
    expect(Object.hasOwn(changed.Outputs as JsonObject, '__proto__')).toBe(true);
    expect((changed.Outputs as JsonObject).__proto__).toBe('step.Other');
    draft.outputs.push({ key: '12', value: '"step.Result"' });
    expect(() => applyBindings(source, [0], step, base, draft)).toThrow(/ordered/);
  });
});
