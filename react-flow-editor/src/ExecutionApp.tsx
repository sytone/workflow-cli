import { useEffect, useState } from 'react';
import { executionObject, executionRequest, wakeTime } from './execution';
import { parseJson, type JsonObject } from './model';
import './execution.css';

/** Native instance summaries intentionally exclude large shared data and execution trees. */
interface InstanceSummary {
  /** Durable ID used by every management operation. */
  id: string;
  /** Saved definition identity, not a local file path. */
  definitionId: string;
  /** Immutable source version selected at submission. */
  version: number;
  /** Native workflow lifecycle state. */
  status: string;
  /** UTC instance creation timestamp. */
  createTime: string;
  /** Native UTC ticks for the next eligible execution cycle. */
  nextExecution: number | null;
}
/** Persisted pointer fields required for operational progress, retries, timers and event waits. */
interface Pointer {
  /** Identifies this branch/iteration's execution pointer. */
  id: string;
  /** Native numeric step ID, resolved through the server's definition map. */
  stepId: number;
  /** Optional configured step display name. */
  stepName: string | null;
  /** Native pointer status without UI-inferred success or failure. */
  status: string;
  /** Indicates an eligible, unfinished execution pointer. */
  active: boolean;
  /** Native persisted retry counter, not a UI attempt estimate. */
  retryCount: number;
  /** UTC timer or retry deadline, when present. */
  sleepUntil: string | null;
  /** External event subscription name attached to this pointer. */
  eventName: string | null;
  /** Correlation key for an external event. */
  eventKey: string | null;
  /** Persisted UTC start time for this pointer. */
  startTime: string | null;
  /** Persisted UTC completion time; null does not imply failure. */
  endTime: string | null;
}
/** Saved source and native persistence snapshots are read-only to preserve engine invariants. */
interface Snapshot {
  /** Native instance state is displayed without making it editable. */
  instance: { id: string; workflowDefinitionId: string; version: number; status: string; nextExecution: number | null; data: unknown; executionPointers: Pointer[] };
  /** Exact source controls configuration explanations and immutable-version editing. */
  definition: JsonObject;
  /** Engine-resolved step IDs avoid guessing how nested DSL steps are numbered. */
  stepDefinitions: { id: number; externalId: string; name: string | null }[];
  /** The most recent persisted errors, bounded by the server. */
  errors: { errorTime: string; executionPointerId: string; message: string }[];
  /** Read-only subscriptions that belong to this instance. */
  subscriptions: unknown[];
}
/** Versioned definitions are discovered from server storage, not a second UI registry. */
interface Definition {
  /** Stable native definition identity. */
  id: string;
  /** Immutable registered source version. */
  version: number;
  /** Saved source used to populate the submission draft on request. */
  definition: JsonObject;
}
/** Server capability information is reflected rather than maintaining a parallel list of retry policies. */
interface Health {
  /** Name of the active durable persistence provider. */
  storage: string;
  /** Server-owned process policy; submissions cannot escalate it. */
  allowProcess: boolean;
  /** Native engine policies supported by the current server build. */
  errorBehaviors: string[];
}

/** Show structured state without interpreting it as HTML or making raw database records editable. */
function JsonView({ value }: { value: unknown }) {
  return <pre>{JSON.stringify(value, null, 2)}</pre>;
}

/** Provide a separate live execution console while leaving the definition editor read-only. */
export default function ExecutionApp() {
  const [definitionText, setDefinitionText] = useState('');
  const [dataText, setDataText] = useState('{}');
  const [reference, setReference] = useState('');
  const [referenceFilter, setReferenceFilter] = useState('');
  const [definitions, setDefinitions] = useState<Definition[]>([]);
  const [health, setHealth] = useState<Health | null>(null);
  const [instances, setInstances] = useState<InstanceSummary[]>([]);
  const [total, setTotal] = useState(0);
  const [skip, setSkip] = useState(0);
  const [selected, setSelected] = useState('');
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
  const [error, setError] = useState('');
  const [pollError, setPollError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const [revision, setRevision] = useState(0);
  const [recordKind, setRecordKind] = useState('events');
  const [recordSkip, setRecordSkip] = useState(0);
  const [records, setRecords] = useState<unknown>(null);
  const [eventName, setEventName] = useState('');
  const [eventKey, setEventKey] = useState('');
  const [eventData, setEventData] = useState('null');
  const [eventAt, setEventAt] = useState('');

  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout>;
    /** Poll sequentially so slow storage cannot create overlapping refreshes or overwrite newer selections. */
    async function refresh() {
      try {
        const [info, saved, page, detail, operational] = await Promise.all([
          executionRequest<Health>('health', undefined, controller.signal),
          executionRequest<Definition[]>('definitions', undefined, controller.signal),
          executionRequest<{ items: InstanceSummary[]; total: number }>(`instances?skip=${skip}&take=25${referenceFilter ? `&reference=${encodeURIComponent(referenceFilter)}` : ''}`, undefined, controller.signal),
          selected ? executionRequest<Snapshot>(`instances/${encodeURIComponent(selected)}`, undefined, controller.signal) : Promise.resolve(null),
          executionRequest<unknown>(`${recordKind}?skip=${recordSkip}&take=25`, undefined, controller.signal),
        ]);
        if (controller.signal.aborted) return;
        setHealth(info); setDefinitions(saved); setInstances(page.items); setTotal(page.total); setSnapshot(detail); setRecords(operational);
        setPollError('');
      } catch (failure) {
        if (!controller.signal.aborted) setPollError(`Live refresh failed; displayed state may be stale. ${failure instanceof Error ? failure.message : String(failure)}`);
      } finally {
        if (!controller.signal.aborted) timer = setTimeout(refresh, 2000);
      }
    }
    void refresh();
    return () => { controller.abort(); clearTimeout(timer); };
  }, [selected, skip, revision, recordKind, recordSkip, referenceFilter]);

  /** Centralize mutation feedback; polling never repeats a submission or control operation. */
  async function perform(action: () => Promise<void>) {
    setBusy(true); setError(''); setNotice('');
    try { await action(); setRevision(value => value + 1); }
    catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
    finally { setBusy(false); }
  }

  /** Read files locally in the browser; the server never receives arbitrary filesystem paths to read. */
  async function loadFile(file: File | undefined, target: 'definition' | 'data') {
    if (!file) return;
    await perform(async () => {
      const text = await file.text();
      executionObject(text);
      if (target === 'definition') setDefinitionText(text); else setDataText(text);
    });
  }

  let parsed: JsonObject | null = null;
  let parseError = '';
  if (definitionText.trim()) {
    try { parsed = executionObject(definitionText); }
    catch (failure) { parseError = failure instanceof Error ? failure.message : String(failure); }
  }

  /** Apply configuration to the source itself so the JSON remains the only definition of retry policy. */
  function configure(name: string, value: string) {
    if (!parsed) return;
    const next = { ...parsed };
    if (value) next[name] = value; else delete next[name];
    setDefinitionText(JSON.stringify(next, null, 2));
  }

  const current = snapshot?.instance.id === selected ? snapshot : null;
  return <div className="execution-app">
    <header><div><h1>Workflow execution console</h1><p>{health ? `${health.storage} persistence | Process execution ${health.allowProcess ? 'enabled' : 'disabled'}` : 'Connecting to server...'}</p></div><button onClick={() => setRevision(value => value + 1)}>Refresh now</button></header>
    <div className="messages" aria-live="polite">
      {pollError && <p className="error" role="alert">{pollError}</p>}
      {error && <p className="error" role="alert">{error}</p>}
      {notice && <p className="notice">{notice}</p>}
    </div>
    <main>
      <aside className="execution-submit" aria-label="Start workflow">
        <h2>Start workflow</h2>
        <p>Saved ID/version pairs are immutable. Increase Version when changing configuration.</p>
        <label>Saved definition<select value="" onChange={event => {
          const definition = definitions[Number(event.target.value)];
          if (definition && (!definitionText || globalThis.confirm('Replace the current definition draft?'))) setDefinitionText(JSON.stringify(definition.definition, null, 2));
        }}><option value="">Choose saved version...</option>{definitions.map((item, index) => <option key={`${item.id}/${item.version}`} value={index}>{item.id} v{item.version}</option>)}</select></label>
        <label>Workflow file<input type="file" accept=".json,application/json" onChange={event => void loadFile(event.currentTarget.files?.[0], 'definition')} /></label>
        <label>Definition JSON<textarea value={definitionText} onChange={event => setDefinitionText(event.target.value)} placeholder="Choose a workflow JSON file or paste a definition" /></label>
        {parseError && <p role="alert">{parseError}</p>}
        <label>Default error behavior<select disabled={!parsed} value={String(parsed?.DefaultErrorBehavior ?? '')} onChange={event => configure('DefaultErrorBehavior', event.target.value)}>
          <option value="">Server default (Retry)</option>{health?.errorBehaviors.map(policy => <option key={policy}>{policy}</option>)}
        </select></label>
        <label>Default retry interval (TimeSpan)<input disabled={!parsed} value={String(parsed?.DefaultErrorRetryInterval ?? '')} placeholder="Engine default, e.g. 00:01:00" onChange={event => configure('DefaultErrorRetryInterval', event.target.value)} /></label>
        <p>Per-step error settings in JSON override the default. Retry follows the engine's interval; Suspend waits for Resume / retry.</p>
        <label>Input data file<input type="file" accept=".json,application/json" onChange={event => void loadFile(event.currentTarget.files?.[0], 'data')} /></label>
        <label>Input data JSON<textarea className="execution-data" value={dataText} onChange={event => setDataText(event.target.value)} /></label>
        <label>Reference<input value={reference} onChange={event => setReference(event.target.value)} placeholder="Unique reference generated if empty" /></label>
        <p>A reference identifies an uncertain submission; it is not a deduplication key.</p>
        <button disabled={busy || !reference} onClick={() => { setReferenceFilter(reference); setSkip(0); }}>Find this reference</button>
        <button disabled={busy || !parsed || !health} onClick={() => void perform(async () => {
          const source = executionObject(definitionText);
          const data = executionObject(dataText);
          const submittedReference = reference || globalThis.crypto.randomUUID();
          setReference(submittedReference);
          const saved = await executionRequest<{ id: string; version: number }>('definitions', source);
          const result = await executionRequest<{ id: string }>('instances', { definitionId: saved.id, version: saved.version, data, reference: submittedReference });
          setSelected(result.id); setSkip(0); setReferenceFilter(''); setNotice(`Started instance ${result.id} (reference ${submittedReference})`);
          if (!reference) setReference('');
        })}>Start instance</button>
      </aside>
      <section className="execution-monitor" aria-label="Execution monitoring">
        <h2>Instances ({total})</h2>
        <label>Exact reference filter<input value={referenceFilter} onChange={event => { setReferenceFilter(event.target.value); setSkip(0); }} /></label>
        <div className="execution-table"><table><thead><tr><th>Workflow</th><th>Status</th><th>Created (UTC)</th><th>Next wake-up (UTC)</th></tr></thead><tbody>
          {instances.map(item => <tr key={item.id} className={selected === item.id ? 'selected' : ''}><td><button onClick={() => { setSelected(item.id); setSnapshot(null); }}>{item.definitionId} v{item.version}</button><small>{item.id}</small></td><td>{item.status}</td><td>{item.createTime}</td><td>{wakeTime(item.nextExecution, item.status)}</td></tr>)}
        </tbody></table></div>
        {!instances.length && <p>No instances on this page.</p>}
        <div className="execution-actions"><button disabled={skip === 0} onClick={() => setSkip(Math.max(0, skip - 25))}>Previous instances</button><span>{total ? skip + 1 : 0}–{Math.min(skip + 25, total)} of {total}</span><button disabled={skip + 25 >= total} onClick={() => setSkip(skip + 25)}>Next instances</button></div>
        {selected && !current && <p>Loading selected instance...</p>}
        {current && <section aria-label="Selected instance">
          <h2>{current.instance.workflowDefinitionId} v{current.instance.version}: {current.instance.status}</h2><p>{current.instance.id}</p>
          <div className="execution-actions">
            {['suspend', 'resume', 'retry', 'terminate'].map(action => <button key={action} disabled={busy || !!pollError || (action === 'suspend' ? current.instance.status !== 'Runnable' : action === 'terminate' ? !['Runnable', 'Suspended'].includes(current.instance.status) : current.instance.status !== 'Suspended')}
              onClick={() => { if (action !== 'terminate' || globalThis.confirm('Permanently terminate this instance? This cannot be resumed.')) void perform(async () => {
                await executionRequest(`instances/${encodeURIComponent(selected)}/${action}`, {});
                setNotice(`${action} accepted for ${selected}. Refreshing persisted state.`);
              }); }}>{action === 'retry' ? 'Retry suspended instance' : `${action[0].toUpperCase()}${action.slice(1)}`}</button>)}
          </div>
          <p>Controls apply between engine execution cycles; suspend/terminate do not interrupt an already-running step. Resume/retry does not reset step history or bypass a scheduled retry delay.</p>
          <h3>Step state, retries, timers and event waits</h3>
          <div className="execution-table"><table><thead><tr><th>Step / pointer</th><th>Status</th><th>Retries</th><th>Sleep until (UTC)</th><th>Event name / key</th><th>Started / finished</th></tr></thead><tbody>
            {current.instance.executionPointers.map(pointer => <tr key={pointer.id}><td>{current.stepDefinitions.find(step => step.id === pointer.stepId)?.externalId ?? pointer.stepName ?? `Step ${pointer.stepId}`}<small>{pointer.id}</small></td><td>{pointer.status}{pointer.active ? ' (active)' : ''}</td><td>{pointer.retryCount}</td><td>{pointer.sleepUntil ?? '—'}</td><td>{pointer.eventName ?? '—'} / {pointer.eventKey ?? '—'}</td><td>{pointer.startTime ?? '—'}<br />{pointer.endTime ?? '—'}</td></tr>)}
          </tbody></table></div>
          <details open><summary>Errors (latest 100)</summary>{current.errors.length ? current.errors.map((failure, index) => <article key={index}><strong>{failure.errorTime} | {failure.executionPointerId}</strong><pre>{failure.message}</pre></article>) : <p>No persisted errors.</p>}</details>
          <details open><summary>Shared workflow data</summary><JsonView value={current.instance.data} /></details>
          <details><summary>Instance subscriptions</summary><JsonView value={current.subscriptions} /></details>
          <details><summary>Effective definition and retry configuration</summary><JsonView value={current.definition} /></details>
          <details><summary>Complete native execution snapshot</summary><JsonView value={current.instance} /></details>
        </section>}
        <hr /><h2>Events and scheduling</h2>
        <div className="execution-event-form">
          <label>Event name<input value={eventName} onChange={event => setEventName(event.target.value)} /></label>
          <label>Event key<input value={eventKey} onChange={event => setEventKey(event.target.value)} /></label>
          <label>Event data (JSON)<input value={eventData} onChange={event => setEventData(event.target.value)} /></label>
          <label>Effective time (ISO-8601 with timezone, optional)<input value={eventAt} onChange={event => setEventAt(event.target.value)} placeholder="2026-12-14T20:00:00Z" /></label>
        </div>
        <button disabled={busy || !eventName || !eventKey || !health} onClick={() => void perform(async () => {
          const data = parseJson(eventData);
          if (eventAt && !/(Z|[+-]\d{2}:\d{2})$/i.test(eventAt)) throw new Error('Effective time requires a timezone.');
          await executionRequest('events', { name: eventName, key: eventKey, data, ...(eventAt ? { effectiveDate: eventAt } : {}) });
          setNotice(`Published event ${eventName} / ${eventKey}`);
        })}>Publish event</button>
        <label>Operational records<select value={recordKind} onChange={event => { setRecordKind(event.target.value); setRecordSkip(0); setRecords(null); }}>
          <option value="events">Events</option><option value="subscriptions">Subscriptions</option><option value="scheduled-commands">Scheduled engine commands</option>
        </select></label>
        <p>Read-only native records. Timer wake-ups and retry deadlines also appear on each instance's pointers above. Times named executeTime are UTC ticks.</p>
        <JsonView value={records} />
        <div className="execution-actions"><button disabled={recordSkip === 0} onClick={() => setRecordSkip(Math.max(0, recordSkip - 25))}>Previous records</button><span>Offset {recordSkip}, up to 25 records</span><button onClick={() => setRecordSkip(recordSkip + 25)}>Next records</button></div>
      </section>
    </main>
    <footer>Local trusted-code execution. Keep this capability URL private. State refreshes every two seconds; unavailable servers are reported explicitly. Restart with the same state directory to recover.</footer>
  </div>;
}
