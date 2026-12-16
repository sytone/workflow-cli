import { describe, expect, it, vi, afterEach } from 'vitest';
import { executionObject, executionRequest, wakeTime } from './execution';

afterEach(() => vi.unstubAllGlobals());

describe('execution management', () => {
  it('retains object-shaped files and refuses lossy definition edits', () => {
    expect(executionObject('{"Id":"Workflow","Version":1}')).toEqual({ Id: 'Workflow', Version: 1 });
    expect(() => executionObject('[]')).toThrow('object');
    expect(() => executionObject('{"Version":1,"Version":2}')).toThrow();
    expect(() => executionObject('{"value":9007199254740993}')).toThrow();
  });
  it('distinguishes scheduled timestamps, runnable work and event waits', () => {
    expect(wakeTime(null)).toContain('event');
    expect(wakeTime(0)).toContain('Ready');
    expect(wakeTime(621355968000000000)).toBe('1970-01-01T00:00:00.000Z');
    expect(wakeTime(0, 'Suspended')).toContain('resume required');
    expect(wakeTime(0, 'Complete')).toBe('Finished');
  });
  it('sends explicit mutation headers and surfaces server failures without resubmitting', async () => {
    const fetch = vi.fn().mockResolvedValue(new Response('{"error":"conflict"}', { status: 409 }));
    vi.stubGlobal('fetch', fetch);
    await expect(executionRequest('instances/id/retry', {})).rejects.toThrow('409');
    expect(fetch).toHaveBeenCalledOnce();
    expect(fetch.mock.calls[0][1].headers).toEqual({ 'Content-Type': 'application/json', 'X-WorkflowCli': '1' });
  });
  it.each(['connection lost', 'response lost'])('reports an unknown mutation outcome for %s without replaying it', async mode => {
    const fetch = vi.fn();
    if (mode === 'connection lost') fetch.mockRejectedValue(new TypeError('Network failure'));
    else fetch.mockResolvedValue(new Response('{"id":'));
    vi.stubGlobal('fetch', fetch);
    await expect(executionRequest('instances', { reference: 'unique-submission' })).rejects.toThrow('outcome is unknown');
    expect(fetch).toHaveBeenCalledOnce();
  });
});
