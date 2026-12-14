import { parseTree, type Node as JsonNode, type ParseError } from 'jsonc-parser';

/** JSON is kept as ordinary objects so unknown Workflow Core extensions survive edits. */
export type JsonObject = Record<string, unknown>;
/** A step's index path alternates between step and Do branch indexes. */
export type StepPath = number[];
/** Identifies a step without assuming IDs are globally unique before validation. */
export interface StepRef {
  /** Workflow Core identifier used by incoming and outgoing links. */
  id: string;
  /** Structural location through the root and any enclosing Do branches. */
  path: StepPath;
  /** Editor-local key identifying the containing branch. */
  scope: string;
  /** Original step properties, including extensions unknown to the editor. */
  step: JsonObject;
}
/** Describes an existing, ordered Workflow Core connection. */
export interface Link {
  /** Identifier of the step that schedules this connection. */
  source: string;
  /** Identifier of the step reached by this connection. */
  target: string;
  /** Distinguishes an unconditional link from a conditional selection. */
  kind: 'next' | 'select';
  /** Original conditional value, retained without evaluating it. */
  expression?: unknown;
}
/** A branch scope into which a new step may be appended. */
export interface Scope {
  /** Stable editor-local identity derived from the structural branch path. */
  key: string;
  /** Human-readable description of the enclosing branches. */
  label: string;
  /** Path of the enclosing step, absent for the workflow root. */
  parent?: StepPath;
  /** Zero-based Do branch index, absent for the workflow root. */
  branch?: number;
}
/** A checked representation for rendering and safe mutations. */
export interface Graph {
  /** Steps in traversal order, including nested branches. */
  steps: StepRef[];
  /** Explicit next and conditional connections in source order. */
  links: Link[];
  /** Root and nested scopes available to the editor. */
  scopes: Scope[];
}

/** Exclude arrays and null when testing for an editable JSON object. */
const isObject = (value: unknown): value is JsonObject => value !== null && typeof value === 'object' && !Array.isArray(value);
/** Identify keys JavaScript may reorder as array indices during serialization. */
const isIndexKey = (key: string) => /^(0|[1-9]\d*)$/.test(key) && Number(key) < 4294967295;

/** Normalize decimal notation without losing precision, for comparison with JS numbers. */
function decimalParts(raw: string): string {
  const match = /^(-?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/.exec(raw);
  if (!match) throw new Error('Invalid JSON number');
  let digits = (match[2] + (match[3] ?? '')).replace(/^0+/, '');
  if (!digits) return '0';
  let exponent = BigInt(match[4] ?? '0') - BigInt((match[3] ?? '').length);
  while (digits.endsWith('0')) { digits = digits.slice(0, -1); exponent++; }
  return `${match[1]}${digits}e${exponent}`;
}

/** Parse strictly, refusing duplicate keys, numeric-key reordering and lossy numbers. */
export function parseJson(text: string): unknown {
  const errors: ParseError[] = [];
  const tree = parseTree(text, errors, { allowTrailingComma: false, disallowComments: true });
  if (!tree || errors.length) throw new Error(`Invalid JSON near character ${errors[0]?.offset ?? 0}.`);
  /** Inspect the original tokens before JSON.parse can discard precision or duplicate keys. */
  function inspect(node: JsonNode): void {
    if (node.type === 'number') {
      const raw = text.slice(node.offset, node.offset + node.length);
      if (!Number.isFinite(node.value) || Object.is(node.value, -0) || decimalParts(raw) !== decimalParts(JSON.stringify(node.value))) {
        throw new Error(`Number ${raw} cannot be preserved exactly by this editor.`);
      }
    }
    if (node.type === 'object') {
      const keys = new Set<string>();
      for (const property of node.children ?? []) {
        const key = property.children?.[0]?.value as string;
        if (keys.has(key)) throw new Error(`Duplicate JSON property ${JSON.stringify(key)} cannot be preserved.`);
        if (isIndexKey(key)) throw new Error(`Numeric property ${JSON.stringify(key)} cannot be safely ordered by this editor.`);
        keys.add(key);
      }
    }
    node.children?.forEach(inspect);
  }
  inspect(tree);
  return JSON.parse(text);
}

/** Validate graph shape without dropping unknown properties or interpreting expressions. */
export function inspectWorkflow(value: unknown): Graph {
  if (!isObject(value) || !Array.isArray(value.Steps)) throw new Error('Workflow must be an object with a Steps array.');
  const graph: Graph = { steps: [], links: [], scopes: [{ key: 'root', label: 'Workflow root' }] };
  const ids = new Set<string>();
  /** Traverse each scope in source order while collecting its steps and connections. */
  function visit(steps: unknown[], prefix: number[], scope: string): void {
    steps.forEach((value, index) => {
      if (!isObject(value) || typeof value.Id !== 'string' || !value.Id.trim() || typeof value.StepType !== 'string' || !value.StepType.trim()) {
        throw new Error(`Each step in ${scope} needs a nonempty string Id and StepType.`);
      }
      if (ids.has(value.Id)) throw new Error(`Duplicate step ID ${JSON.stringify(value.Id)} is ambiguous.`);
      ids.add(value.Id);
      const path = [...prefix, index];
      graph.steps.push({ id: value.Id, path, scope, step: value });
      if ('NextStepId' in value) {
        if (typeof value.NextStepId !== 'string' || !value.NextStepId) throw new Error(`${value.Id}: NextStepId must be a nonempty string.`);
        graph.links.push({ source: value.Id, target: value.NextStepId, kind: 'next' });
      }
      if ('SelectNextStep' in value) {
        if (!isObject(value.SelectNextStep)) throw new Error(`${value.Id}: SelectNextStep must be an object.`);
        for (const [target, expression] of Object.entries(value.SelectNextStep)) {
          if (!target) throw new Error(`${value.Id}: conditional target cannot be empty.`);
          graph.links.push({ source: value.Id, target, kind: 'select', expression });
        }
      }
      if ('Do' in value) {
        if (!Array.isArray(value.Do)) throw new Error(`${value.Id}: Do must be an array of step arrays.`);
        value.Do.forEach((branch, branchIndex) => {
          if (!Array.isArray(branch)) throw new Error(`${value.Id}: Do branch ${branchIndex + 1} must be an array.`);
          const key = JSON.stringify([...path, branchIndex]);
          const parentLabel = graph.scopes.find(item => item.key === scope)?.label ?? scope;
          graph.scopes.push({ key, label: `${parentLabel} / ${value.Id} branch ${branchIndex + 1}`, parent: path, branch: branchIndex });
          visit(branch, [...path, branchIndex], key);
        });
      }
    });
  }
  visit(value.Steps, [], 'root');
  for (const link of graph.links) if (!ids.has(link.target)) throw new Error(`${link.source}: connection references missing step ${JSON.stringify(link.target)}.`);
  return graph;
}

/** Read a step by structural path. */
export function getStep(workflow: JsonObject, path: StepPath): JsonObject {
  let steps = workflow.Steps as JsonObject[];
  let step = steps[path[0]];
  for (let i = 1; i < path.length; i += 2) {
    steps = (step.Do as JsonObject[][])[path[i]];
    step = steps[path[i + 1]];
  }
  return step;
}

/** Commit only mutations that still have an unambiguous graph. */
export function mutate(workflow: JsonObject, edit: (copy: JsonObject) => void): JsonObject {
  const copy = structuredClone(workflow);
  edit(copy);
  parseJson(JSON.stringify(copy));
  inspectWorkflow(copy);
  return copy;
}

/** Append a step to one explicitly chosen scope. */
export function addStep(workflow: JsonObject, scope: Scope, step: JsonObject): JsonObject {
  return mutate(workflow, copy => {
    const list = scope.parent ? (getStep(copy, scope.parent).Do as JsonObject[][])[scope.branch!] : copy.Steps as JsonObject[];
    list.push(step);
  });
}

/** Replace a step, preserving its identity so incoming links cannot silently change. */
export function replaceStep(workflow: JsonObject, path: StepPath, replacement: unknown): JsonObject {
  if (!isObject(replacement)) throw new Error('Step must be a JSON object.');
  return mutate(workflow, copy => {
    const old = getStep(copy, path);
    if (replacement.Id !== old.Id) throw new Error('Changing step IDs is disabled: incoming links may otherwise change.');
    const parent = path.length === 1 ? copy.Steps as JsonObject[] : (getStep(copy, path.slice(0, -2)).Do as JsonObject[][])[path[path.length - 2]];
    parent[path[path.length - 1]] = replacement;
  });
}

/** Add an unconditional or conditional connection without replacing existing data. */
export function addLink(workflow: JsonObject, source: string, target: string, kind: Link['kind'], expression?: unknown): JsonObject {
  const graph = inspectWorkflow(workflow);
  const from = graph.steps.find(s => s.id === source);
  const to = graph.steps.find(s => s.id === target);
  if (!from || !to) throw new Error('Connection endpoint no longer exists.');
  if (from.scope !== to.scope) throw new Error('New cross-scope connections are disabled because their semantics may be ambiguous.');
  return mutate(workflow, copy => {
    const step = getStep(copy, from.path);
    if (kind === 'next') {
      if ('NextStepId' in step) throw new Error('This step already has a NextStepId; reconnect or remove it first.');
      step.NextStepId = target;
    } else {
      if (!('SelectNextStep' in step)) step.SelectNextStep = {};
      const select = step.SelectNextStep as JsonObject;
      if (Object.hasOwn(select, target)) throw new Error('A conditional connection to that target already exists.');
      Object.defineProperty(select, target, { value: expression, writable: true, enumerable: true, configurable: true });
    }
  });
}

/** Remove or retarget one connection, retaining conditional ordering and expression. */
export function changeLink(workflow: JsonObject, link: Link, target: string | null): JsonObject {
  const graph = inspectWorkflow(workflow);
  const from = graph.steps.find(s => s.id === link.source);
  const to = graph.steps.find(s => s.id === target);
  if (!from || !graph.links.some(l => l.source === link.source && l.target === link.target && l.kind === link.kind)) throw new Error('Connection no longer exists.');
  if (target !== null && (!to || from.scope !== to.scope)) throw new Error('Reconnect to a step in the same scope.');
  return mutate(workflow, copy => {
    const step = getStep(copy, from.path);
    if (link.kind === 'next') {
      if (target === null) delete step.NextStepId;
      else step.NextStepId = target;
    } else {
      const select = step.SelectNextStep as JsonObject;
      if (target !== null && target !== link.target && Object.hasOwn(select, target)) throw new Error('A conditional connection to that target already exists.');
      const replacement: JsonObject = {};
      for (const [key, expression] of Object.entries(select)) {
        if (key === link.target && target === null) continue;
        Object.defineProperty(replacement, key === link.target ? target! : key, { value: expression, enumerable: true, writable: true, configurable: true });
      }
      step.SelectNextStep = replacement;
    }
  });
}

/** Delete only isolated leaf steps, never silently deleting links or branches. */
export function removeStep(workflow: JsonObject, id: string): JsonObject {
  const graph = inspectWorkflow(workflow);
  const step = graph.steps.find(s => s.id === id);
  if (!step) throw new Error('Step no longer exists.');
  if (graph.links.some(l => l.source === id || l.target === id)) throw new Error('Remove all incoming and outgoing links before deleting this step.');
  if ('Do' in step.step) throw new Error('Remove the Do property explicitly in the JSON editor before deleting this step.');
  return mutate(workflow, copy => {
    const path = step.path;
    const list = path.length === 1 ? copy.Steps as JsonObject[] : (getStep(copy, path.slice(0, -2)).Do as JsonObject[][])[path[path.length - 2]];
    list.splice(path[path.length - 1], 1);
  });
}
