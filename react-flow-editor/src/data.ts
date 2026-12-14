import { parseJson, type Graph, type JsonObject } from './model';

/** A dictionary field and the inputs or steps that may provide it at runtime. */
export interface DataKey {
  /** Literal workflow data key, not an expression or object path. */
  key: string;
  /** Initial input or step identifiers that can populate the key. */
  sources: string[];
}

/** Limit generated bindings to simple keys whose DSL behavior is unambiguous. */
const simpleKey = (key: string) => /^[A-Za-z_][A-Za-z0-9_]*$/.test(key);
/** Workflow Core treats matching data properties and dotted paths differently from dictionary keys. */
export const safeOutputKey = (key: string, dataProperties: string[]) => simpleKey(key) && !dataProperties.includes(key);
/** Automatic dictionary expressions do not apply to a custom workflow data type. */
export function usesDictionaryData(workflow: JsonObject): boolean {
  return !Object.hasOwn(workflow, 'DataType') || workflow.DataType === 'WorkflowCli.WorkflowData, WorkflowCli';
}

/** Find connected predecessors, including enclosing-scope predecessors but not branch owners. */
function possiblePredecessors(graph: Graph, selectedId: string): Set<string> {
  const steps = new Map(graph.steps.map(step => [step.id, step]));
  const forward = new Map<string, string[]>(), reverse = new Map<string, string[]>();
  for (const link of graph.links) {
    if (steps.get(link.source)?.scope !== steps.get(link.target)?.scope) continue;
    forward.set(link.source, [...(forward.get(link.source) ?? []), link.target]);
    reverse.set(link.target, [...(reverse.get(link.target) ?? []), link.source]);
  }
  /** Follow explicit links in either direction without looping indefinitely. */
  const walk = (start: string, links: Map<string, string[]>): Set<string> => {
    const visited = new Set<string>(), pending = [start];
    while (pending.length) {
      const current = pending.pop()!;
      if (visited.has(current)) continue;
      visited.add(current);
      pending.push(...(links.get(current) ?? []));
    }
    return visited;
  };
  const result = new Set<string>();
  let target = steps.get(selectedId);
  while (target) {
    const entry = graph.steps.find(step => step.scope === target!.scope);
    if (!entry) return new Set();
    const reachable = walk(entry.id, forward);
    if (!reachable.has(target.id)) return new Set();
    for (const id of walk(target.id, reverse)) {
      if (id !== target.id && reachable.has(id)) result.add(id);
    }
    const scope = graph.scopes.find(item => item.key === target!.scope);
    if (!scope?.parent) break;
    const parentPath = JSON.stringify(scope.parent);
    target = graph.steps.find(step => JSON.stringify(step.path) === parentPath);
    if (!target) return new Set();
  }
  return result;
}

/** List possible fields, optionally limiting output sources to a step's connected predecessors. */
export function availableDataKeys(data: JsonObject, graph: Graph, dataProperties: string[], selectedId?: string): DataKey[] {
  const keys = new Map<string, DataKey>();
  const predecessors = selectedId === undefined ? null : possiblePredecessors(graph, selectedId);
  const add = (key: string, source: string) => {
    if (!simpleKey(key)) return;
    let field = keys.get(key);
    if (!field) { field = { key, sources: [] }; keys.set(key, field); }
    if (!field.sources.includes(source)) field.sources.push(source);
  };
  Object.keys(data).forEach(key => add(key, 'input data'));
  for (const step of graph.steps) {
    if (predecessors && !predecessors.has(step.id)) continue;
    const outputs = step.step.Outputs;
    if (outputs && typeof outputs === 'object' && !Array.isArray(outputs)) {
      Object.keys(outputs).filter(key => safeOutputKey(key, dataProperties)).forEach(key => add(key, step.id));
    }
  }
  return [...keys.values()];
}

/** Construct the CLI's dictionary access syntax only for safe, simple keys. */
export function dataExpression(key: string): string {
  if (!simpleKey(key)) throw new Error('Automatic bindings require a simple data key.');
  return `data[${JSON.stringify(key)}]`;
}

/** Add a field to an initial-data object without overwriting existing values. */
export function addDataField(data: JsonObject, key: string, value: string): JsonObject {
  if (!key.trim()) throw new Error('Field name cannot be empty.');
  if (Object.hasOwn(data, key)) throw new Error(`Field ${JSON.stringify(key)} already exists.`);
  const copy = structuredClone(data);
  Object.defineProperty(copy, key, { value: parseJson(value), writable: true, enumerable: true, configurable: true });
  parseJson(JSON.stringify(copy));
  return copy;
}

/** Initial data must be an object and satisfy the editor's lossless JSON rules. */
export function parseData(text: string): JsonObject {
  const value = parseJson(text);
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('Input data must be a JSON object.');
  return value as JsonObject;
}
