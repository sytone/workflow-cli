import { parseJson, type JsonObject } from './model';

/** Require object-shaped workflow/data files without losing duplicate keys or numeric precision. */
export function executionObject(text: string): JsonObject {
  const value = parseJson(text);
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('Expected a JSON object.');
  return value as JsonObject;
}

/** Convert engine UTC ticks to a display timestamp without writing rounded values back to the engine. */
export function wakeTime(ticks: number | null, status?: string): string {
  if (status === 'Suspended') return 'Suspended (resume required)';
  if (status === 'Complete' || status === 'Terminated') return 'Finished';
  if (ticks === null) return 'Waiting for an event / no scheduled wake-up';
  if (ticks === 0) return 'Ready for scheduling';
  const date = new Date(ticks / 10000 - 62135596800000);
  return Number.isNaN(date.valueOf()) ? `Unknown timestamp: ${ticks}` : date.toISOString();
}

/** Use one explicit error contract for browser management operations and never silently retry mutations. */
export async function executionRequest<T>(path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  let response: Response | undefined;
  try {
    response = await fetch(`api/${path}`, {
      method: body === undefined ? 'GET' : 'POST',
      headers: body === undefined ? {} : { 'Content-Type': 'application/json', 'X-WorkflowCli': '1' },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal,
      redirect: 'error',
    });
    if (!response.ok) {
      const text = await response.text();
      throw new Error(`${response.status} ${response.statusText}: ${text}`);
    }
    return await response.json() as T;
  } catch (failure) {
    if (body === undefined || signal?.aborted || response?.ok === false) throw failure;
    throw new Error('Operation outcome is unknown; it may have succeeded. Refresh persisted state before repeating it. ' +
      (failure instanceof Error ? failure.message : String(failure)));
  }
}
