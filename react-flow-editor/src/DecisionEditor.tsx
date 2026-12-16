import { useState } from 'react';
import { decisionTargets } from './decision';
import type { Graph, StepRef } from './model';

/** Present paired routing controls while retaining unsupported custom configurations for JSON editing. */
export default function DecisionEditor({ graph, step, disabled, onApply }: {
  /** Checked graph provides only same-scope targets. */
  graph: Graph;
  /** Selected Boolean If / else wrapper whose Expression is edited in the binding panel. */
  step: StepRef;
  /** Drafts elsewhere must be resolved before changing routing. */
  disabled: boolean;
  /** Apply both targets as one model operation. */
  onApply: (trueTarget: string, elseTarget: string) => boolean;
}) {
  const [trueTarget, setTrueTarget] = useState('');
  const [elseTarget, setElseTarget] = useState('');
  let existing: ReturnType<typeof decisionTargets>;
  try { existing = decisionTargets(step.step); }
  catch (error) {
    return <p role="status">{error instanceof Error ? error.message : String(error)}</p>;
  }
  const candidates = graph.steps.filter(item => item.scope === step.scope && item.id !== step.id);
  return <section aria-label="True and else routing">
    <h3>True / else paths</h3>
    <p>Set the Boolean Expression in Inputs below. Exactly one target runs. These are outgoing steps, not Do branches; connect each path to a shared continuation if needed.</p>
    <p>Applied: True → {existing.true || '(not set)'}; Else → {existing.else || '(not set)'}</p>
    <label>True target<select disabled={disabled} value={trueTarget} onChange={event => setTrueTarget(event.target.value)}><option value="">Choose target…</option>{candidates.map(item => <option key={item.id} value={item.id}>{item.id}</option>)}</select></label>
    <label>Else target<select disabled={disabled} value={elseTarget} onChange={event => setElseTarget(event.target.value)}><option value="">Choose target…</option>{candidates.map(item => <option key={item.id} value={item.id}>{item.id}</option>)}</select></label>
    <button disabled={disabled || !trueTarget || !elseTarget || trueTarget === elseTarget} onClick={() => {
      if (onApply(trueTarget, elseTarget)) { setTrueTarget(''); setElseTarget(''); }
    }}>Apply true/else paths</button>
  </section>;
}
