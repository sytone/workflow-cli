import { describe, expect, it } from 'vitest';
import { decisionConditions, decisionTargets, setDecisionTargets } from './decision';
import type { JsonObject } from './model';

/** A nested target guards against accidentally creating cross-scope execution links. */
function workflow(): JsonObject {
  return { Steps: [{ Id: 'decide', StepType: 'Decide', Inputs: { Expression: 'data["ready"]' }, Custom: 1 }, { Id: 'yes', StepType: 'X' }, { Id: 'no', StepType: 'X', Do: [[{ Id: 'child', StepType: 'X' }]] }] };
}

describe('true/else routing', () => {
  it('sets complementary outcome routes and preserves configuration and source', () => {
    const source = workflow();
    const next = setDecisionTargets(source, 'decide', 'yes', 'no');
    const step = (next.Steps as JsonObject[])[0];
    expect(step.SelectNextStep).toEqual({ yes: decisionConditions.true, no: decisionConditions.else });
    expect(step.Inputs).toEqual({ Expression: 'data["ready"]' });
    expect(step.Custom).toBe(1);
    expect(decisionTargets(step)).toEqual({ true: 'yes', else: 'no' });
    expect(source).toEqual(workflow());
  });
  it('rejects duplicate, missing, self and cross-scope targets atomically', () => {
    for (const [yes, no] of [['yes', 'yes'], ['missing', 'no'], ['decide', 'no'], ['child', 'no']]) {
      const source = workflow();
      expect(() => setDecisionTargets(source, 'decide', yes, no)).toThrow();
      expect(source).toEqual(workflow());
    }
  });
  it('refuses to overwrite advanced routing or misrepresent container steps', () => {
    for (const extra of [{ NextStepId: 'yes' }, { Do: [] }, { SelectNextStep: { yes: 'data["custom"]' } }]) {
      const source = workflow();
      Object.assign((source.Steps as JsonObject[])[0], extra);
      expect(() => setDecisionTargets(source, 'decide', 'yes', 'no')).toThrow();
    }
  });
});
