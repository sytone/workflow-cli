import { getStep, mutate, parseJson, type JsonObject, type StepPath } from './model';

/** One catalog input and its optional JSON-valued expression. */
export interface InputDraft {
  /** Catalog property name used as the Inputs key. */
  name: string;
  /** CLI-provided explanation shown alongside the input. */
  description: string;
  /** Whether the input is present in the step's bindings. */
  enabled: boolean;
  /** JSON representation of the input value, including any expression string. */
  value: string;
}
/** Workflow Core output keys are data destinations, not step property names. */
export interface OutputDraft {
  /** Data destination receiving the output value. */
  key: string;
  /** JSON representation of the expression or other output value. */
  value: string;
}
/** Editable bindings and section availability without normalizing unsupported content. */
export interface BindingDraft {
  /** Whether Inputs is absent or an object that can be edited without replacement. */
  inputsAvailable: boolean;
  /** Whether Outputs is absent or an object that can be edited without replacement. */
  outputsAvailable: boolean;
  /** Catalog-known inputs, including currently absent bindings. */
  inputs: InputDraft[];
  /** Existing or newly added destination-to-value bindings in display order. */
  outputs: OutputDraft[];
}

/** Determine whether a binding container can be edited as a JSON object. */
const isObject = (value: unknown): value is JsonObject => value !== null && typeof value === 'object' && !Array.isArray(value);
/** Encode binding values for loss-aware editing and draft comparisons. */
const json = (value: unknown) => JSON.stringify(value);

/** Prepare controls only for catalog inputs; retain every existing output destination. */
export function createBindingDraft(step: JsonObject, inputs: Record<string, unknown>): BindingDraft {
  const inputsAvailable = !Object.hasOwn(step, 'Inputs') || isObject(step.Inputs);
  const outputsAvailable = !Object.hasOwn(step, 'Outputs') || isObject(step.Outputs);
  const existingInputs = isObject(step.Inputs) ? step.Inputs : {};
  const existingOutputs = isObject(step.Outputs) ? step.Outputs : {};
  return {
    inputsAvailable,
    outputsAvailable,
    inputs: Object.entries(inputs).map(([name, description]) => ({
      name, description: typeof description === 'string' ? description : '',
      enabled: Object.hasOwn(existingInputs, name),
      value: Object.hasOwn(existingInputs, name) ? json(existingInputs[name]) : '""',
    })),
    outputs: Object.entries(existingOutputs).map(([key, value]) => ({ key, value: json(value) })),
  };
}

/** Apply only deliberate changes, preserving unknown bindings and detecting stale drafts. */
export function applyBindings(workflow: JsonObject, path: StepPath, originalStep: JsonObject, base: BindingDraft, draft: BindingDraft): JsonObject {
  return mutate(workflow, copy => {
    const step = getStep(copy, path);
    if (json(step) !== json(originalStep)) throw new Error('The step changed since this binding draft was created. Discard and retry.');
    if (json(base.inputs) !== json(draft.inputs)) {
      if (!base.inputsAvailable) throw new Error('Inputs is not an object; edit it in the JSON editor instead.');
      const inputs = isObject(step.Inputs) ? step.Inputs : {};
      for (const [index, field] of draft.inputs.entries()) {
        const previous = base.inputs[index];
        if (!previous || previous.name !== field.name) throw new Error('Input metadata changed; discard this binding draft.');
        if (previous.enabled === field.enabled && previous.value === field.value) continue;
        if (field.enabled) Object.defineProperty(inputs, field.name, { value: parseJson(field.value), writable: true, enumerable: true, configurable: true });
        else delete inputs[field.name];
      }
      if (Object.keys(inputs).length || Object.hasOwn(step, 'Inputs')) step.Inputs = inputs;
    }
    if (json(base.outputs) !== json(draft.outputs)) {
      if (!base.outputsAvailable) throw new Error('Outputs is not an object; edit it in the JSON editor instead.');
      const outputs: JsonObject = {};
      const keys = new Set<string>();
      for (const field of draft.outputs) {
        if (!field.key.trim()) throw new Error('Output destination cannot be empty.');
        if (keys.has(field.key)) throw new Error(`Duplicate output destination ${JSON.stringify(field.key)}.`);
        keys.add(field.key);
        Object.defineProperty(outputs, field.key, { value: parseJson(field.value), writable: true, enumerable: true, configurable: true });
      }
      if (Object.keys(outputs).length || Object.hasOwn(step, 'Outputs')) step.Outputs = outputs;
    }
  });
}
