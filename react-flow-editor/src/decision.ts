import { getStep, inspectWorkflow, mutate, type JsonObject, type Link } from './model';

/** Match the saved Boolean outcome instead of re-evaluating a condition after data changes. */
export const decisionConditions = {
  true: 'Convert.ToBoolean(outcome)',
  else: '!Convert.ToBoolean(outcome)',
} as const;

/** Recognize only the canonical routing expressions, leaving advanced mappings untouched. */
export function decisionPath(expression: unknown): 'true' | 'else' | undefined {
  if (expression === decisionConditions.true) return 'true';
  if (expression === decisionConditions.else) return 'else';
  return undefined;
}

/** Read the paired targets only when no custom or unconditional routing would be overwritten. */
export function decisionTargets(step: JsonObject): { true: string; else: string } {
  if (Object.hasOwn(step, 'NextStepId')) throw new Error('Remove NextStepId in JSON before using true/else routing; it would always run.');
  if (Object.hasOwn(step, 'Do')) throw new Error('If / else uses outgoing targets, not Do branches. Remove Do in JSON first.');
  const targets = { true: '', else: '' };
  if (!Object.hasOwn(step, 'SelectNextStep')) return targets;
  const links = step.SelectNextStep;
  if (!links || typeof links !== 'object' || Array.isArray(links)) throw new Error('SelectNextStep must be an object; edit it in JSON.');
  for (const [target, expression] of Object.entries(links)) {
    const path = decisionPath(expression);
    if (!path || targets[path]) throw new Error('Custom decision routing is preserved. Edit it in JSON before using paired true/else routing.');
    targets[path] = target;
  }
  return targets;
}

/** Commit both mutually exclusive routes atomically without replacing unknown configuration. */
export function setDecisionTargets(workflow: JsonObject, id: string, trueTarget: string, elseTarget: string): JsonObject {
  const graph = inspectWorkflow(workflow);
  const source = graph.steps.find(step => step.id === id);
  if (!source) throw new Error('Decision step no longer exists.');
  decisionTargets(source.step);
  if (!trueTarget || !elseTarget || trueTarget === elseTarget) throw new Error('Choose two distinct true and else targets.');
  for (const id of [trueTarget, elseTarget]) {
    const target = graph.steps.find(step => step.id === id);
    if (!target || target.scope !== source.scope) throw new Error('Decision targets must exist in the same scope.');
    if (id === source.id) throw new Error('A decision cannot target itself in paired routing.');
  }
  return mutate(workflow, copy => {
    getStep(copy, source.path).SelectNextStep = Object.fromEntries([
      [trueTarget, decisionConditions.true], [elseTarget, decisionConditions.else],
    ]);
  });
}

/** Render canonical decision links as true/else without guessing other expression semantics. */
export function decisionLinkLabel(link: Link): string {
  const path = decisionPath(link.expression);
  return link.kind === 'select' && path ? (path === 'true' ? 'True' : 'Else (false)') : `Select: ${JSON.stringify(link.expression)}`;
}
