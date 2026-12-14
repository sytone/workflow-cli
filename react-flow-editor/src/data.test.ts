import { describe, expect, it } from 'vitest';
import { addDataField, availableDataKeys, dataExpression, safeOutputKey, usesDictionaryData } from './data';
import { inspectWorkflow, parseJson, type JsonObject } from './model';

describe('shared workflow data', () => {
  it('suggests only connected predecessors, without treating step order as execution order', () => {
    const graph = inspectWorkflow(parseJson('{"Steps":[{"Id":"first","StepType":"X","Outputs":{"result":"step.Result","not.a.key":"step.Result","Count":"step.Result"},"NextStepId":"second"},{"Id":"unrelated","StepType":"X","Outputs":{"unrelated":"step.Result"}},{"Id":"second","StepType":"X","Outputs":{"secondResult":"step.Result"},"NextStepId":"third"},{"Id":"third","StepType":"X"}]}'));
    expect(availableDataKeys({ name: 'world', result: '' }, graph, ['Count'], 'first')).toEqual([
      { key: 'name', sources: ['input data'] },
      { key: 'result', sources: ['input data'] },
    ]);
    expect(availableDataKeys({ name: 'world' }, graph, ['Count'], 'third')).toEqual([
      { key: 'name', sources: ['input data'] },
      { key: 'result', sources: ['first'] },
      { key: 'secondResult', sources: ['second'] },
    ]);
    expect(availableDataKeys({}, graph, ['Count'], 'unrelated')).toEqual([]);
  });
  it('suggests predecessors in enclosing scopes but not the branch owner or sibling branches', () => {
    const graph = inspectWorkflow(parseJson('{"Steps":[{"Id":"start","StepType":"X","Outputs":{"startValue":"step.Result"},"NextStepId":"gate"},{"Id":"gate","StepType":"X","Outputs":{"gateValue":"step.Result"},"Do":[[{"Id":"inside","StepType":"X","Outputs":{"insideValue":"step.Result"},"NextStepId":"last"},{"Id":"last","StepType":"X"}],[{"Id":"sibling","StepType":"X","Outputs":{"siblingValue":"step.Result"}}]],"NextStepId":"after"},{"Id":"after","StepType":"X"}]}'));
    expect(availableDataKeys({}, graph, [], 'last')).toEqual([
      { key: 'startValue', sources: ['start'] },
      { key: 'insideValue', sources: ['inside'] },
    ]);
    expect(availableDataKeys({}, graph, [], 'after')).toEqual([
      { key: 'startValue', sources: ['start'] },
      { key: 'gateValue', sources: ['gate'] },
    ]);
  });
  it('allows reachable predecessors through conditional links and cycles without suggesting the current step output', () => {
    const graph = inspectWorkflow(parseJson('{"Steps":[{"Id":"first","StepType":"X","Outputs":{"firstResult":"step.Result"},"SelectNextStep":{"second":"true"}},{"Id":"second","StepType":"X","Outputs":{"secondResult":"step.Result"},"NextStepId":"first"}]}'));
    expect(availableDataKeys({}, graph, [], 'first')).toEqual([
      { key: 'secondResult', sources: ['second'] },
    ]);
    expect(availableDataKeys({}, graph, [], 'second')).toEqual([
      { key: 'firstResult', sources: ['first'] },
    ]);
  });
  it('only constructs bindings for safe dictionary keys and the standard data type', () => {
    expect(dataExpression('greeting')).toBe('data["greeting"]');
    expect(() => dataExpression('nested.property')).toThrow();
    expect(usesDictionaryData({ Steps: [] })).toBe(true);
    expect(usesDictionaryData({ DataType: 'WorkflowCli.WorkflowData, WorkflowCli' })).toBe(true);
    expect(usesDictionaryData({ DataType: 'Other.Type, Other' })).toBe(false);
    expect(safeOutputKey('Count', ['Count', 'Keys'])).toBe(false);
    expect(safeOutputKey('count', ['Count', 'Keys'])).toBe(true);
    expect(safeOutputKey('output.value', [])).toBe(false);
  });
  it('adds fields without mutating data or silently overwriting existing fields', () => {
    const original = parseJson('{"name":"old"}') as JsonObject;
    expect(addDataField(original, 'greeting', '"hello"')).toEqual({ name: 'old', greeting: 'hello' });
    expect(original).toEqual({ name: 'old' });
    expect(() => addDataField(original, 'name', '"new"')).toThrow(/already exists/);
    expect(() => addDataField(original, 'new', '{"a":1,"a":2}')).toThrow(/Duplicate/);
    expect(() => addDataField(original, '2', '1')).toThrow(/ordered/);
  });
});
