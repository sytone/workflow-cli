import type { Graph, JsonObject, StepRef } from './model';
import { decisionPath } from './decision';

/** Identifies framework container behavior supplied by the reflected CLI catalog. */
export type ControlFlow = 'if' | 'while' | 'foreach' | 'sequence' | 'decision' | 'decide';

/** Reject unrecognized host metadata instead of assigning it invented semantics. */
export function isControlFlow(value: unknown): value is ControlFlow {
  return value === 'if' || value === 'while' || value === 'foreach' || value === 'sequence' || value === 'decision' || value === 'decide';
}

/** Display a configured expression literally rather than trying to execute it. */
function configured(value: unknown): string {
  return typeof value === 'string' ? value : JSON.stringify(value);
}

/** Return a named input or explicitly describe an absent or malformed input section. */
function input(step: JsonObject, name: string, missing: string): string {
  if (!Object.hasOwn(step, 'Inputs')) return missing;
  if (!step.Inputs || typeof step.Inputs !== 'object' || Array.isArray(step.Inputs)) return 'unavailable: Inputs is not an object';
  const inputs = step.Inputs as JsonObject;
  return Object.hasOwn(inputs, name) ? configured(inputs[name]) : missing;
}

/** Label each real Do branch without suggesting it is an else or ordered branch. */
export function branchLabel(kind: ControlFlow | undefined, index: number): string {
  const number = index + 1;
  switch (kind) {
    case 'if': return `True branch ${number}`;
    case 'sequence': return `Parallel branch ${number}`;
    case 'while': return `Loop branch ${number}`;
    case 'foreach': return `Per-item branch ${number}`;
    default: return `Do branch ${number}`;
  }
}

/** Distinguish continuation after a container from its nested branch edges. */
export function nextLinkLabel(kind: ControlFlow | undefined): string {
  switch (kind) {
    case 'if': return 'After If (true or false)';
    case 'sequence': return 'After branches';
    case 'while': return 'After loop';
    case 'foreach': return 'After all items';
    default: return 'NextStepId';
  }
}

/** Explain framework control behavior using the applied input expressions only. */
export function controlDetails(step: JsonObject, kind: ControlFlow | undefined): string[] {
  switch (kind) {
    case 'decision':
      return [`Expression: ${input(step, 'Expression', 'not configured')}.`, 'The If / else wrapper evaluates Expression once as a Boolean using native Decide. Paired true/else connections test the saved outcome, so only one path runs. No Do branches are used.'];
    case 'decide':
      return [`Expression: ${input(step, 'Expression', 'not configured')}.`, 'Native Decide evaluates Expression once and saves its value as outcome. The outcome can be text, a number, a Boolean or another value. Add SelectNextStep conditions against outcome using Connections or JSON. Each matching path can run; use mutually exclusive conditions for a single choice. There is no implicit default or else path, and no Do branches are used.'];
    case 'if':
      return [`Condition: ${input(step, 'Condition', 'not configured (default: false)')}.`, 'When true, all Do branches start independently and the step waits for them. When false, they are skipped. There is no implicit else branch.', 'Separate true/false paths can use complementary conditional connections. They are evaluated after this step completes, so its branches may have changed the data.'];
    case 'sequence':
      return ['All Do branches start independently, not one after another. They may interleave; simultaneous execution is not guaranteed. The step waits for all branches before continuing.'];
    case 'while':
      return [`Condition: ${input(step, 'Condition', 'not configured (default: false)')}.`, 'While true, all Do branches start independently; after they finish, the condition is checked again. When false, the loop continues past this step.'];
    case 'foreach':
      return [`Collection: ${input(step, 'Collection', 'not configured')}.`, `RunParallel: ${input(step, 'RunParallel', 'not configured (default: true)')}.`, 'Each item starts all Do branches; the item is available as context.Item. RunParallel controls whether items can run concurrently; false processes items one at a time. An empty collection skips the branches.'];
    default:
      return [];
  }
}

/** Put the controlling input on the canvas without evaluating workflow expressions. */
export function controlPreview(step: JsonObject, kind: ControlFlow | undefined): string | undefined {
  switch (kind) {
    case 'decision': return `If / else: ${input(step, 'Expression', 'expression not set')}`;
    case 'decide': return `Decide: ${input(step, 'Expression', 'expression not set')}`;
    case 'if': return `If: ${input(step, 'Condition', 'not set (false)')}`;
    case 'while': return `While: ${input(step, 'Condition', 'not set (false)')}`;
    case 'foreach': return `For each: ${input(step, 'Collection', 'collection not set')}\nRunParallel: ${input(step, 'RunParallel', 'true (default)')}`;
    case 'sequence': return 'Branches run independently';
    default: return undefined;
  }
}

/** Summarize configured bindings, branches and outgoing links without evaluating them. */
export function explainStep(graph: Graph, ref: StepRef, kind: ControlFlow | undefined): string[] {
  const lines = [...controlDetails(ref.step, kind)];
  for (const section of ['Inputs', 'Outputs'] as const) {
    const value = ref.step[section];
    if (value === undefined) lines.push(`${section}: none configured.`);
    else if (!value || typeof value !== 'object' || Array.isArray(value)) lines.push(`${section}: not an object; inspect the JSON.`);
    else {
      const entries = Object.entries(value);
      if (!entries.length) lines.push(`${section}: none configured.`);
      for (const [name, expression] of entries) lines.push(`${section === 'Inputs' ? 'Input' : 'Output destination'} ${name}: ${configured(expression)}.`);
    }
  }
  const branches = graph.scopes.filter(scope => scope.parent && JSON.stringify(scope.parent) === JSON.stringify(ref.path));
  if (branches.length && !kind) lines.push('The execution semantics of this step’s Do branches are unknown.');
  for (const branch of branches) {
    const entry = graph.steps.find(step => step.scope === branch.key);
    lines.push(`${branchLabel(kind, branch.branch!)}: ${entry ? `${entry.id} is the entry step` : 'empty; no entry step'}.`);
  }
  if (kind && kind !== 'decision' && kind !== 'decide' && branches.length === 0) lines.push('No Do branches are configured.');
  if (branches.length) lines.push('Within a branch, steps follow explicit NextStepId or SelectNextStep links, not array order.');
  const links = graph.links.filter(link => link.source === ref.id);
  if (!links.length) lines.push('No outgoing connection is configured.');
  for (const link of links) lines.push(link.kind === 'next'
    ? `After this step completes, NextStepId points to ${link.target}.`
    : kind === 'decision' && decisionPath(link.expression)
      ? `${decisionPath(link.expression) === 'true' ? 'True' : 'Else (false)'} path: ${link.target}.`
      : `After this step completes, the conditional connection to ${link.target} uses ${configured(link.expression)}.`);
  if (links.some(link => link.kind === 'select')) lines.push('Each matching conditional connection can run; an unconditional NextStepId also runs if present.');
  lines.push('Expressions are shown as configured, not evaluated; validation and runtime behavior may differ.');
  return lines;
}
