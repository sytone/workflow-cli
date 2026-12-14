import { useCallback, useEffect, useMemo, useRef, useState, type CSSProperties, type KeyboardEvent, type PointerEvent } from 'react';
import { Background, Controls, MiniMap, ReactFlow, useNodesState, type Connection, type Edge, type Node, type ReactFlowInstance } from '@xyflow/react';
import { addLink, addStep, changeLink, getStep, inspectWorkflow, mutate, parseJson, removeStep, replaceStep, type JsonObject, type Link } from './model';
import { applyBindings, createBindingDraft, type BindingDraft } from './bindings';
import { autoLayout, findBranchScope, focusableNode, reconcileNodes, scopeLabel } from './layout';
import WorkflowStepNode from './WorkflowStepNode';
import DataEditor from './DataEditor';
import { availableDataKeys, dataExpression, safeOutputKey, usesDictionaryData } from './data';
import { clampPanelWidth } from './panels';
import { branchLabel, controlDetails, explainStep, isControlFlow, nextLinkLabel, type ControlFlow } from './explain';
import DecisionEditor from './DecisionEditor';
import { decisionLinkLabel, setDecisionTargets } from './decision';

const nodeTypes = { workflowStep: WorkflowStepNode };

/** Metadata is supplied by the CLI, not duplicated in the frontend. */
interface CatalogStep {
  /** Assembly-qualified type serialized when adding the step. */
  type: string;
  /** Human-readable name shown in the palette. */
  label: string;
  /** CLI-provided explanation of the step's purpose. */
  description: string;
  /** Input names and descriptions used to construct binding controls. */
  inputs: Record<string, unknown>;
  /** Output property names and descriptions used as binding guidance. */
  outputs: Record<string, unknown>;
  /** Whether the catalog allows creating a nested Do branch. */
  supportsBranches: boolean;
  /** Known framework control behavior used to describe nested branches. */
  controlFlow?: ControlFlow | null;
}
/** The current details panel target, independent of graph layout. */
type Selection =
  | {
    /** Distinguishes step selection from other detail targets. */
    kind: 'step';
    /** Workflow Core identifier of the selected step. */
    id: string;
  }
  | {
    /** Distinguishes connection selection from other detail targets. */
    kind: 'link';
    /** Selected semantic connection, excluding visual branch connectors. */
    link: Link;
  }
  | {
    /** Selects workflow metadata instead of a graph element. */
    kind: 'workflow';
  };
const empty: JsonObject = { Id: 'NewWorkflow', Version: 1, Steps: [] };
/** Format model values for review and editing without changing their meaning. */
const pretty = (value: unknown) => JSON.stringify(value, null, 2);
/** Derive an unambiguous React Flow edge key from its semantic endpoints. */
const linkId = (link: Link) => JSON.stringify([link.kind, link.source, link.target]);
/** Present thrown values in the editor's visible error area. */
const message = (error: unknown) => error instanceof Error ? error.message : String(error);
const emptyMetadata: Record<string, unknown> = {};
/** Check that catalog metadata can be safely enumerated as an object. */
const record = (value: unknown): value is Record<string, unknown> => value !== null && typeof value === 'object' && !Array.isArray(value);

/** Expression strings are edited naturally; other JSON values remain editable as JSON. */
function bindingText(value: string): {
  /** Text presented in the binding control without JSON quoting for strings. */
  text: string;
  /** Whether edits should be encoded as a string expression. */
  expression: boolean;
} {
  try {
    const parsed = parseJson(value);
    if (typeof parsed === 'string') return { text: parsed, expression: true };
  } catch { /* Keep incomplete JSON visible until it is corrected. */ }
  return { text: value, expression: false };
}

/** The local editor never sends workflow data to the server. */
export default function App() {
  const [workflow, setWorkflow] = useState<JsonObject>(empty);
  const [fileName, setFileName] = useState('workflow.json');
  const [modified, setModified] = useState(false);
  const [catalog, setCatalog] = useState<CatalogStep[]>([]);
  const [dataProperties, setDataProperties] = useState<string[] | null>(null);
  const [inputData, setInputData] = useState<JsonObject>({});
  const [dataUnsaved, setDataUnsaved] = useState(false);
  const [loading, setLoading] = useState(true);
  const [catalogStatus, setCatalogStatus] = useState('Loading step catalog…');
  const [selection, setSelection] = useState<Selection>({ kind: 'workflow' });
  const [draft, setDraft] = useState('');
  const [originalDraft, setOriginalDraft] = useState('');
  const [bindingDraft, setBindingDraft] = useState<BindingDraft | null>(null);
  const [bindingBase, setBindingBase] = useState<BindingDraft | null>(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [scopeKey, setScopeKey] = useState('root');
  const [selectedType, setSelectedType] = useState('');
  const [stepId, setStepId] = useState('');
  const [target, setTarget] = useState('');
  const [expression, setExpression] = useState('"true"');
  const [nodes, setNodes, onNodesChange] = useNodesState<Node>([]);
  const [flow, setFlow] = useState<ReactFlowInstance | null>(null);
  const [pendingFocus, setPendingFocus] = useState<string | null>(null);
  const [layoutOnLoad, setLayoutOnLoad] = useState(false);
  const [pendingMeasuredLayout, setPendingMeasuredLayout] = useState(false);
  const [pendingLayoutView, setPendingLayoutView] = useState(false);
  const [bindingLayout, setBindingLayout] = useState<'grid' | 'cards'>('grid');
  const [paletteWidth, setPaletteWidth] = useState(260);
  const [detailsWidth, setDetailsWidth] = useState(340);
  const [containerWidth, setContainerWidth] = useState(1400);
  const [explainOpen, setExplainOpen] = useState(false);
  const fileInput = useRef<HTMLInputElement>(null);
  const canvasRef = useRef<HTMLElement>(null);
  const mainRef = useRef<HTMLElement>(null);
  const nodesRef = useRef(nodes);
  nodesRef.current = nodes;
  const graph = useMemo(() => inspectWorkflow(workflow), [workflow]);
  const controlKinds = useMemo(() => new Map(catalog.flatMap(item => item.controlFlow ? [[item.type, item.controlFlow] as const] : [])), [catalog]);
  const dictionaryData = usesDictionaryData(workflow);
  const dataKeys = useMemo(() => availableDataKeys(inputData, graph, dataProperties ?? []), [inputData, graph, dataProperties]);
  const dirty = draft !== originalDraft;
  const bindingsDirty = bindingDraft !== null && JSON.stringify(bindingDraft) !== JSON.stringify(bindingBase);
  const selectedStep = selection.kind === 'step' ? graph.steps.find(s => s.id === selection.id) : undefined;
  const inputKeys = useMemo(() => selectedStep ? availableDataKeys(inputData, graph, dataProperties ?? [], selectedStep.id) : [], [inputData, graph, dataProperties, selectedStep]);
  const stepMetadata = catalog.find(item => item.type === selectedStep?.step.StepType);
  const selectedLink = selection.kind === 'link' ? graph.links.find(l => linkId(l) === linkId(selection.link)) : undefined;
  const graphRef = useRef(graph);
  graphRef.current = graph;
  /** Resize a panel without allowing it to consume the canvas or the other panel. */
  const resizePanel = (side: 'palette' | 'details', requested: number) => {
    const width = mainRef.current?.clientWidth;
    if (!width || width < 1000) return;
    if (side === 'palette') setPaletteWidth(clampPanelWidth(requested, width, detailsWidth, 200, 600));
    else setDetailsWidth(clampPanelWidth(requested, width, paletteWidth, 280, 900));
  };
  /** Support keyboard resizing as well as dragging the separator. */
  const resizeKey = (event: KeyboardEvent<HTMLDivElement>, side: 'palette' | 'details') => {
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
    event.preventDefault();
    const delta = event.key === 'ArrowRight' ? 10 : -10;
    resizePanel(side, side === 'palette' ? paletteWidth + delta : detailsWidth - delta);
  };
  /** Pointer capture keeps a drag active even when the pointer leaves the handle. */
  const resizePointer = (event: PointerEvent<HTMLDivElement>, side: 'palette' | 'details') => {
    if (!event.currentTarget.hasPointerCapture(event.pointerId) || !mainRef.current) return;
    const bounds = mainRef.current.getBoundingClientRect();
    resizePanel(side, side === 'palette' ? event.clientX - bounds.left : bounds.right - event.clientX);
  };
  useEffect(() => {
    const main = mainRef.current;
    if (!main) return;
    const observer = new ResizeObserver(([entry]) => {
      const width = entry.contentRect.width;
      setContainerWidth(width);
      if (width < 1000) return;
      setPaletteWidth(previous => clampPanelWidth(previous, width, 280, 200, 600));
      setDetailsWidth(previous => clampPanelWidth(previous, width, Math.min(paletteWidth, width - 556), 280, 900));
    });
    observer.observe(main);
    return () => observer.disconnect();
  }, [loading, paletteWidth]);
  useEffect(() => {
    /** Ask the browser to warn before leaving with applied or unapplied edits. */
    const warn = (event: BeforeUnloadEvent) => { if (modified || dirty || bindingsDirty || dataUnsaved) event.preventDefault(); };
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [modified, dirty, bindingsDirty, dataUnsaved]);

  /** Network access is restricted to the two relative, read-only host endpoints. */
  useEffect(() => {
    let active = true;
    /** Load catalog metadata and original workflow text from the local host. */
    async function load() {
      try {
        const response = await fetch('api/catalog', { signal: AbortSignal.timeout(8000) });
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        const payload = parseJson(await response.text()) as {
          /** Catalog entries supplied by the CLI, if present. */
          steps?: CatalogStep[];
          /** Reflected properties that conflict with output dictionary keys. */
          dataProperties?: unknown;
        };
        if (!Array.isArray(payload?.steps) || payload.steps.some(s => !s || typeof s.type !== 'string' || typeof s.label !== 'string' || typeof s.description !== 'string' || typeof s.supportsBranches !== 'boolean' || (s.controlFlow != null && !isControlFlow(s.controlFlow))) || !Array.isArray(payload.dataProperties) || payload.dataProperties.some(name => typeof name !== 'string')) throw new Error('Invalid catalog response.');
        if (active) { setCatalog(payload.steps); setDataProperties(payload.dataProperties); setSelectedType(payload.steps[0]?.type ?? ''); setCatalogStatus(payload.steps.length ? '' : 'The CLI catalog is empty.'); }
      } catch (e) { if (active) setCatalogStatus(`Catalog unavailable: ${message(e)}. You can still edit existing JSON.`); }
      try {
        const response = await fetch('api/workflow', { signal: AbortSignal.timeout(8000) });
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        const payload = parseJson(await response.text()) as {
          /** Original JSON text, or null when no workflow was supplied. */
          workflowJson?: unknown;
          /** Suggested source filename for the download. */
          fileName?: unknown;
        };
        if (!payload || !Object.hasOwn(payload, 'workflowJson') || (payload.workflowJson !== null && typeof payload.workflowJson !== 'string')) throw new Error('Expected workflowJson as a JSON text string or null.');
        if (payload.workflowJson !== null) {
          const parsed = parseJson(payload.workflowJson as string);
          inspectWorkflow(parsed);
          if (active) { setLayoutOnLoad(true); setWorkflow(parsed as JsonObject); setFileName(typeof payload.fileName === 'string' ? payload.fileName : 'workflow.json'); setNotice('Loaded the workflow supplied by the CLI.'); }
        }
      } catch (e) { if (active) setError(`Host workflow not loaded: ${message(e)}. Open a JSON file instead.`); }
      if (active) setLoading(false);
    }
    void load();
    return () => { active = false; };
  }, []);

  /** Arrange loaded workflows once, preserving manual positions for later edits. */
  useEffect(() => {
    if (loading) return;
    const next = reconcileNodes(graph, nodesRef.current, new Map(catalog.map(item => [item.type, item.label])), controlKinds);
    if (layoutOnLoad) {
      try { setNodes(autoLayout(graph, next)); setPendingMeasuredLayout(next.length > 0); setPendingLayoutView(false); }
      catch (e) { setNodes(next); setPendingMeasuredLayout(false); setPendingLayoutView(false); setError(`Automatic layout failed: ${message(e)}`); }
      setLayoutOnLoad(false);
    } else setNodes(next);
  }, [graph, catalog, controlKinds, loading, layoutOnLoad, setNodes]);
  /** Reflow once after measurement so unusually long node labels cannot overlap. */
  useEffect(() => {
    if (!pendingMeasuredLayout || nodes.length !== graph.steps.length || !nodes.every(node => (node.measured?.width ?? 0) > 0 && (node.measured?.height ?? 0) > 0)) return;
    try { setNodes(autoLayout(graph, nodes)); setPendingLayoutView(nodes.length > 0); }
    catch (e) { setPendingLayoutView(false); setError(`Automatic layout failed: ${message(e)}`); }
    setPendingMeasuredLayout(false);
  }, [graph, nodes, pendingMeasuredLayout, setNodes]);
  /** Keep large layouts readable at the entry; small ones fit entirely in view. */
  useEffect(() => {
    if (!pendingLayoutView || !flow || !canvasRef.current || nodes.length !== graph.steps.length || !nodes.every(node => (node.measured?.width ?? 0) > 0 && (node.measured?.height ?? 0) > 0)) return;
    const entryId = graph.steps.find(step => step.scope === 'root')?.id;
    const entry = nodes.find(node => node.id === entryId);
    if (!entry) { setPendingLayoutView(false); return; }
    const canvas = canvasRef.current.getBoundingClientRect();
    const left = Math.min(...nodes.map(node => node.position.x));
    const top = Math.min(...nodes.map(node => node.position.y));
    const right = Math.max(...nodes.map(node => node.position.x + (node.measured?.width ?? 200)));
    const bottom = Math.max(...nodes.map(node => node.position.y + (node.measured?.height ?? 100)));
    const fitScale = Math.min((canvas.width - 80) / (right - left), (canvas.height - 80) / (bottom - top));
    const frame = requestAnimationFrame(() => {
      if (fitScale >= 0.65) void flow.fitView({ padding: 0.15, maxZoom: 1, duration: 250 });
      else {
        const zoom = 0.8;
        void flow.setCenter(entry.position.x + (entry.measured?.width ?? 200) / 2,
          entry.position.y + (canvas.height / 2 - 40) / zoom, { zoom, duration: 250 });
      }
      setPendingLayoutView(false);
    });
    return () => cancelAnimationFrame(frame);
  }, [flow, graph, nodes, pendingLayoutView]);
  /** Focus only after React Flow has measured the successfully inserted node. */
  useEffect(() => {
    if (pendingFocus && !graph.steps.some(step => step.id === pendingFocus)) { setPendingFocus(null); return; }
    if (!flow || !focusableNode(nodes, pendingFocus)) return;
    const id = pendingFocus!;
    const frame = requestAnimationFrame(() => {
      setNodes(previous => previous.map(node => ({ ...node, selected: node.id === id })));
      canvasRef.current?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
      void flow.fitView({ nodes: [{ id }], padding: 0.5, maxZoom: 1.2, duration: 250 });
      setPendingFocus(null);
    });
    return () => cancelAnimationFrame(frame);
  }, [flow, graph, nodes, pendingFocus, setNodes]);
  useEffect(() => {
    let value: unknown;
    if (selection.kind === 'step' && selectedStep) value = selectedStep.step;
    else if (selection.kind === 'workflow') {
      const metadata = { ...workflow };
      delete metadata.Steps;
      value = metadata;
    } else value = undefined;
    const text = value === undefined ? '' : pretty(value);
    setDraft(text); setOriginalDraft(text);
  }, [workflow, selection, selectedStep]);
  useEffect(() => {
    if (!selectedStep) { setBindingDraft(null); setBindingBase(null); return; }
    const next = createBindingDraft(selectedStep.step, record(stepMetadata?.inputs) ? stepMetadata.inputs : emptyMetadata);
    setBindingDraft(next); setBindingBase(next);
  }, [selectedStep, stepMetadata]);

  /** Prevent navigation or graph operations from silently discarding either draft. */
  const guard = useCallback(() => !(dirty || bindingsDirty) || window.confirm('Discard unapplied JSON or binding changes?'), [dirty, bindingsDirty]);
  /** Operations report errors and commit atomically after model validation. */
  const perform = (operation: () => JsonObject) => {
    if (!guard()) return false;
    try { setWorkflow(operation()); setModified(true); setError(''); setNotice(''); return true; } catch (e) { setError(message(e)); return false; }
  };
  /** Change the details target only after resolving pending drafts. */
  const choose = (next: Selection) => { if (guard()) { setSelection(next); setError(''); } };
  const edges: Edge[] = graph.links.map(link => ({
    id: linkId(link), source: link.source, target: link.target,
    label: link.kind === 'next' ? nextLinkLabel(controlKinds.get(String(graph.steps.find(step => step.id === link.source)?.step.StepType)))
      : controlKinds.get(String(graph.steps.find(step => step.id === link.source)?.step.StepType)) === 'decision' ? decisionLinkLabel(link) : `Select: ${pretty(link.expression)}`,
    type: 'smoothstep', animated: link.kind === 'select',
    style: { stroke: link.kind === 'select' ? '#b55c16' : '#275ab0', strokeWidth: 2 },
    data: { link },
  }));
  for (const scope of graph.scopes) {
    if (!scope.parent) continue;
    const parent = graph.steps.find(step => JSON.stringify(step.path) === JSON.stringify(scope.parent));
    const entry = graph.steps.find(step => step.scope === scope.key);
    if (parent && entry) edges.push({ id: `branch:${scope.key}`, source: parent.id, target: entry.id, label: branchLabel(controlKinds.get(String(parent.step.StepType)), scope.branch!), selectable: false, style: { stroke: '#627083', strokeDasharray: '5 5' } });
  }
  /** Translate a dragged connection into an unconditional Workflow Core link. */
  const connect = (connection: Connection) => {
    if (connection.source && controlKinds.get(String(graph.steps.find(step => step.id === connection.source)?.step.StepType)) === 'decision') {
      setError('Use the decision step’s True / else paths controls instead of an unconditional connection.');
      return;
    }
    if (connection.source && connection.target) perform(() => addLink(workflow, connection.source!, connection.target!, 'next'));
  };
  /** Validate and apply the complete step or workflow metadata JSON draft. */
  const applyDraft = () => {
    if (bindingsDirty) { setError('Apply or discard binding changes before applying JSON.'); return; }
    try {
      const value = parseJson(draft);
      if (selection.kind === 'step' && selectedStep) {
        setWorkflow(replaceStep(workflow, selectedStep.path, value));
      } else if (selection.kind === 'workflow') {
        if (!value || typeof value !== 'object' || Array.isArray(value) || 'Steps' in value) throw new Error('Metadata must be an object without a Steps property.');
        const metadata = value as JsonObject;
        const copy: JsonObject = {};
        let inserted = false;
        for (const key of Object.keys(workflow)) {
          if (key === 'Steps') { Object.defineProperty(copy, key, { value: workflow.Steps, enumerable: true, writable: true, configurable: true }); inserted = true; }
          else if (Object.hasOwn(metadata, key)) Object.defineProperty(copy, key, { value: metadata[key], enumerable: true, writable: true, configurable: true });
        }
        for (const key of Object.keys(metadata)) if (!Object.hasOwn(copy, key)) Object.defineProperty(copy, key, { value: metadata[key], enumerable: true, writable: true, configurable: true });
        if (!inserted) copy.Steps = workflow.Steps;
        inspectWorkflow(copy);
        setWorkflow(copy);
      }
      setModified(true);
      setError(''); setNotice('JSON changes applied.');
    } catch (e) { setError(message(e)); }
  };
  /** Apply structured binding changes only when the JSON draft is clean. */
  const applyBindingDraft = () => {
    if (!selectedStep || !bindingDraft || !bindingBase) return;
    if (dirty) { setError('Apply or discard JSON changes before applying bindings.'); return; }
    try {
      setWorkflow(applyBindings(workflow, selectedStep.path, selectedStep.step, bindingBase, bindingDraft));
      setModified(true); setError(''); setNotice('Binding changes applied.');
    } catch (e) { setError(message(e)); }
  };
  /** Replace the current workflow with a locally chosen, strictly parsed file. */
  const openFile = async (file: File) => {
    if (!guard()) return;
    if (modified && !window.confirm('Discard workflow changes that have not been downloaded?')) return;
    try {
      const parsed = parseJson(await file.text());
      inspectWorkflow(parsed);
      setNodes([]); setPendingFocus(null); setLayoutOnLoad(true); setWorkflow(parsed as JsonObject); setModified(false); setFileName(file.name); setSelection({ kind: 'workflow' }); setScopeKey('root'); setError(''); setNotice(`Opened ${file.name}. The original file is untouched.`);
    } catch (e) { setError(`Could not open ${file.name}: ${message(e)}`); }
  };
  /** Request a browser download without writing to the original source file. */
  const save = () => {
    if (dirty || bindingsDirty) { setError('Apply or discard the JSON or binding draft before downloading.'); return; }
    try {
      inspectWorkflow(workflow);
      const blob = new Blob([`${pretty(workflow)}\n`], { type: 'application/json' });
      const url = URL.createObjectURL(blob);
      const anchor = document.createElement('a');
      anchor.href = url; anchor.download = fileName.replace(/\.json$/i, '') + '.edited.json'; anchor.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
      setError(''); setNotice('Download requested; check your browser downloads. Your original was not changed.');
    } catch (e) { setError(message(e)); }
  };
  /** Reset only visual positions, leaving workflow data and unapplied drafts untouched. */
  const arrange = () => {
    try { setNodes(autoLayout(graph, nodes)); setPendingFocus(null); setPendingLayoutView(true); setError(''); }
    catch (e) { setError(`Automatic layout failed: ${message(e)}`); }
  };
  const paletteItem = catalog.find(s => s.type === selectedType);
  const canBranch = selectedStep && catalog.find(s => s.type === selectedStep.step.StepType)?.supportsBranches;
  const scopes = graph.scopes;

  if (loading) return <div className="loading" role="status">Loading local workflow editor…</div>;
  return <div className="app">
    <header>
      <div><h1>Workflow editor</h1><p>Local Workflow Core JSON · {fileName}{modified ? ' · unsaved changes' : ''}</p></div>
      <div className="toolbar">
        <input ref={fileInput} type="file" accept=".json,application/json" hidden onChange={e => { const file = e.target.files?.[0]; if (file) void openFile(file); e.target.value = ''; }} />
        <button onClick={() => fileInput.current?.click()}>Open JSON</button>
        <button onClick={save}>Download JSON</button>
      </div>
    </header>
    <div className="messages" aria-live="polite">
      {error && <p className="error" role="alert">{error}</p>}
      {notice && <p className="notice">{notice}</p>}
      {catalogStatus && <p>{catalogStatus}</p>}
    </div>
    <main ref={mainRef} style={{ '--palette-width': `${paletteWidth}px`, '--details-width': `${detailsWidth}px` } as CSSProperties}>
      <aside id="palette-panel" className="panel palette" aria-label="Step palette">
        <h2>Add a step</h2>
        <label>Where to add<select value={scopes.some(s => s.key === scopeKey) ? scopeKey : 'root'} onChange={e => setScopeKey(e.target.value)}>{scopes.map(s => <option key={s.key} value={s.key}>{scopeLabel(graph, s, controlKinds)}</option>)}</select></label>
        <p>Choose the workflow root or a nested Do branch. The parent controls when its branches run; steps within a branch need explicit connections. Select a step to see its behavior.</p>
        <label>Step type<select value={selectedType} onChange={e => setSelectedType(e.target.value)}>{catalog.map(s => <option key={s.type} value={s.type}>{s.label}</option>)}</select></label>
        {paletteItem && <p>{paletteItem.description}<br /><small>{paletteItem.type}</small></p>}
        <label>New step ID<input value={stepId} onChange={e => setStepId(e.target.value)} placeholder="Unique step ID" /></label>
        <button disabled={!paletteItem || !stepId.trim()} onClick={() => {
          const scope = scopes.find(s => s.key === scopeKey) ?? scopes[0];
          if (!paletteItem) return;
          if (perform(() => addStep(workflow, scope, { Id: stepId, StepType: paletteItem.type }))) {
            setSelection({ kind: 'step', id: stepId });
            setNodes(previous => previous.map(node => ({ ...node, selected: false })));
            setPendingFocus(stepId);
          }
        }}>Add step</button>
        <hr />
        <DataEditor onDataChange={setInputData} onUnsavedChange={setDataUnsaved} dictionaryData={dictionaryData} />
        <hr />
        <h2>Connections</h2>
        <p>Drag between handles to add a NextStepId. Select an edge to reconnect or remove it. Conditional connections can be added below.</p>
        <label>Source<select value={selectedStep?.id ?? ''} onChange={e => choose(e.target.value ? { kind: 'step', id: e.target.value } : { kind: 'workflow' })}><option value="">Select a step</option>{graph.steps.map(s => <option key={s.id} value={s.id}>{s.id}</option>)}</select></label>
        <label>Target<select value={target} onChange={e => setTarget(e.target.value)}><option value="">Select a step</option>{graph.steps.filter(s => !selectedStep || s.scope === selectedStep.scope).map(s => <option key={s.id} value={s.id}>{s.id}</option>)}</select></label>
        <label>Condition value (JSON)<input value={expression} onChange={e => setExpression(e.target.value)} /></label>
        <button disabled={!selectedStep || !target} onClick={() => selectedStep && perform(() => addLink(workflow, selectedStep.id, target, 'select', parseJson(expression)))}>Add conditional link</button>
      </aside>
      <div className="panel-resizer" role="separator" aria-label="Resize step palette" aria-controls="palette-panel" aria-orientation="vertical" aria-valuemin={200} aria-valuemax={Math.max(200, Math.min(600, containerWidth - detailsWidth - 276))} aria-valuenow={paletteWidth} tabIndex={0}
        onPointerDown={e => { if (e.button === 0) e.currentTarget.setPointerCapture(e.pointerId); }}
        onPointerMove={e => resizePointer(e, 'palette')} onKeyDown={e => resizeKey(e, 'palette')} />
      <section ref={canvasRef} className="canvas" aria-label="Workflow diagram">
        <ReactFlow nodes={nodes} edges={edges} nodeTypes={nodeTypes} onInit={setFlow} onNodesChange={onNodesChange} onConnect={connect}
          onNodeClick={(_, node) => choose({ kind: 'step', id: node.id })}
          onEdgeClick={(_, edge) => { const link = graphRef.current.links.find(l => linkId(l) === edge.id); if (link) choose({ kind: 'link', link }); }}
          onPaneClick={() => choose({ kind: 'workflow' })} deleteKeyCode={null} minZoom={0.1}>
          <Background /><Controls /><MiniMap pannable zoomable />
        </ReactFlow>
        <button className="auto-layout" onClick={arrange} disabled={!nodes.length}>Auto layout</button>
        {!graph.steps.length && <div className="canvas-empty">Add a step or open a workflow to begin.</div>}
      </section>
      <div className="panel-resizer" role="separator" aria-label="Resize details panel" aria-controls="details-panel" aria-orientation="vertical" aria-valuemin={280} aria-valuemax={Math.max(280, Math.min(900, containerWidth - paletteWidth - 276))} aria-valuenow={detailsWidth} tabIndex={0}
        onPointerDown={e => { if (e.button === 0) e.currentTarget.setPointerCapture(e.pointerId); }}
        onPointerMove={e => resizePointer(e, 'details')} onKeyDown={e => resizeKey(e, 'details')} />
      <aside id="details-panel" className="panel details" aria-label="Step details">
        <div className="details-heading"><h2>{selectedStep ? `Step: ${selectedStep.id}` : selectedLink ? 'Connection' : 'Workflow metadata'}</h2><button onClick={() => choose({ kind: 'workflow' })}>Workflow</button></div>
        <label className="binding-layout-setting">Binding layout<select value={bindingLayout} onChange={e => setBindingLayout(e.target.value === 'cards' ? 'cards' : 'grid')}><option value="grid">Compact grid</option><option value="cards">Original cards</option></select></label>
        {selectedStep && <section aria-label="Step behavior">
          {stepMetadata && <p>{stepMetadata.description}</p>}
          {controlDetails(selectedStep.step, stepMetadata?.controlFlow ?? undefined).map((text, index) => <p key={index}>{text}</p>)}
          <button aria-expanded={explainOpen} onClick={() => setExplainOpen(!explainOpen)}>{explainOpen ? 'Hide explanation' : 'Explain step'}</button>
          {explainOpen && <div className="step-explanation">
            <strong>Applied configuration</strong>
            {(dirty || bindingsDirty) && <p>Unapplied JSON or binding changes are not included. Apply them to update this explanation.</p>}
            {!stepMetadata && <p>This step type is not in the catalog; its custom behavior is unknown.</p>}
            {explainStep(graph, selectedStep, stepMetadata?.controlFlow ?? undefined).map((text, index) => <p key={index}>{text}</p>)}
          </div>}
        </section>}
        {selectedStep && stepMetadata?.controlFlow === 'decision' && <DecisionEditor key={selectedStep.id} graph={graph} step={selectedStep}
          disabled={dirty || bindingsDirty} onApply={(yes, no) => perform(() => setDecisionTargets(workflow, selectedStep.id, yes, no))} />}
        {selectedLink ? <>
          <p><strong>{selectedLink.source}</strong> → <strong>{selectedLink.target}</strong></p>
          <p>{selectedLink.kind === 'next' ? 'NextStepId' : `SelectNextStep: ${pretty(selectedLink.expression)}`}</p>
          <label>New target<select value={target} onChange={e => setTarget(e.target.value)}><option value="">Select a step</option>{graph.steps.filter(s => s.scope === graph.steps.find(x => x.id === selectedLink.source)?.scope).map(s => <option key={s.id} value={s.id}>{s.id}</option>)}</select></label>
          <button disabled={!target} onClick={() => { if (perform(() => changeLink(workflow, selectedLink, target))) setSelection({ kind: 'link', link: { ...selectedLink, target } }); }}>Reconnect</button>
          <button className="danger" onClick={() => { if (perform(() => changeLink(workflow, selectedLink, null))) setSelection({ kind: 'workflow' }); }}>Remove connection</button>
        </> : <>
          {selectedStep && bindingDraft && <>
            <section className={`bindings ${bindingLayout === 'grid' ? 'binding-grid' : ''}`} aria-label="Step bindings">
              <h3>Step bindings {bindingsDirty && '(unapplied changes)'}</h3>
              <details className="binding-guidance" open={bindingLayout === 'cards' || undefined}>
                <summary>Binding guidance</summary>
                <p>Expressions are text; other values are edited as JSON. Unknown input bindings stay unchanged.</p>
                {dictionaryData && <p>Choose initial data or an output from a connected preceding step. Conditional paths and loops may skip a producer or reach it only on a later iteration, so outputs are not guaranteed to exist. Other expressions can be entered manually.</p>}
                <p>Output keys are destination data keys; expressions specify what to write, such as <code>step.Result</code>.</p>
                {dictionaryData && <p>Use a simple data field name. Dotted paths and names matching dictionary properties are not ordinary output keys. The final shared data object is the workflow output.</p>}
                {record(stepMetadata?.outputs) && Object.entries(stepMetadata.outputs).map(([name, description]) => <p key={name}><strong>{name}</strong>: {typeof description === 'string' ? description : ''}</p>)}
              </details>
              {!stepMetadata && <p>Catalog metadata is unavailable for this step type. Edit inputs in JSON; existing outputs are still listed below.</p>}
              <h4>Inputs</h4>
              {!bindingDraft.inputsAvailable ? <p>Inputs is not an object. Edit this section in JSON to preserve its content.</p> :
                bindingDraft.inputs.length === 0 ? <p>No catalog inputs are available.</p> :
                  bindingDraft.inputs.map((field, index) => {
                    const display = bindingText(field.value);
                    return <div className="binding-field binding-input" key={field.name} title={field.description || undefined}>
                      <label className="check"><input type="checkbox" aria-describedby={field.description ? `input-description-${index}` : undefined} checked={field.enabled} disabled={dirty} onChange={e => setBindingDraft({ ...bindingDraft, inputs: bindingDraft.inputs.map((item, i) => i === index ? { ...item, enabled: e.target.checked } : item) })} /> Set {field.name}</label>
                      {field.description && <p id={`input-description-${index}`} className="binding-description">{field.description}</p>}
                      {dictionaryData && dataProperties && <label><span className="binding-label-full">Use shared data for {field.name}</span><span className="binding-label-short" aria-hidden="true">Shared data</span><select aria-label={`Use shared data for ${field.name}`} value="" disabled={dirty || !inputKeys.length} onChange={e => {
                        if (!e.target.value) return;
                        setBindingDraft({ ...bindingDraft, inputs: bindingDraft.inputs.map((item, i) => i === index ? { ...item, enabled: true, value: JSON.stringify(dataExpression(e.target.value)) } : item) });
                      }}><option value="">Choose a field…</option>{inputKeys.map(item => <option key={item.key} value={item.key}>{item.key} ({item.sources.join(', ')})</option>)}</select></label>}
                      <label><span className="binding-label-full">{field.name} {display.expression ? 'expression' : 'JSON value'}</span><span className="binding-label-short" aria-hidden="true">{display.expression ? 'Expression' : 'JSON value'}</span><input aria-label={`${field.name} ${display.expression ? 'expression' : 'JSON value'}`} value={display.text} disabled={dirty || !field.enabled} onChange={e => setBindingDraft({ ...bindingDraft, inputs: bindingDraft.inputs.map((item, i) => i === index ? { ...item, value: display.expression ? JSON.stringify(e.target.value) : e.target.value } : item) })} /></label>
                    </div>;
                  })}
              <h4>Outputs</h4>
              {!bindingDraft.outputsAvailable ? <p>Outputs is not an object. Edit this section in JSON to preserve its content.</p> : <>
                {bindingDraft.outputs.map((field, index) => {
                  const display = bindingText(field.value);
                  return <div className="binding-field binding-output" key={index}>
                    <label><span className="binding-label-full">Output {index + 1} destination data key</span><span className="binding-label-short" aria-hidden="true">Destination</span><input aria-label={`Output ${index + 1} destination data key`} list="output-data-fields" value={field.key} disabled={dirty} onChange={e => setBindingDraft({ ...bindingDraft, outputs: bindingDraft.outputs.map((item, i) => i === index ? { ...item, key: e.target.value } : item) })} /></label>
                    {dictionaryData && dataProperties && field.key && !safeOutputKey(field.key, dataProperties) && <p className="error">This destination is not a simple dictionary key or conflicts with a data property. Edit it only if you intend advanced Workflow Core mapping.</p>}
                    {record(stepMetadata?.outputs) && Object.keys(stepMetadata.outputs).length > 0 && <label><span className="binding-label-full">Use step output for output {index + 1}</span><span className="binding-label-short" aria-hidden="true">Step output</span><select aria-label={`Use step output for output ${index + 1}`} value="" disabled={dirty} onChange={e => {
                      if (!e.target.value) return;
                      setBindingDraft({ ...bindingDraft, outputs: bindingDraft.outputs.map((item, i) => i === index ? { ...item, value: JSON.stringify(`step.${e.target.value}`) } : item) });
                    }}><option value="">Choose a step property…</option>{Object.entries(stepMetadata.outputs).filter(([name]) => /^[A-Za-z_][A-Za-z0-9_]*$/.test(name)).map(([name, description]) => <option key={name} value={name}>{name}{typeof description === 'string' && description ? ` — ${description}` : ''}</option>)}</select></label>}
                    <label><span className="binding-label-full">Output {index + 1} {display.expression ? 'expression' : 'JSON value'}</span><span className="binding-label-short" aria-hidden="true">{display.expression ? 'Expression' : 'JSON value'}</span><input aria-label={`Output ${index + 1} ${display.expression ? 'expression' : 'JSON value'}`} value={display.text} disabled={dirty} onChange={e => setBindingDraft({ ...bindingDraft, outputs: bindingDraft.outputs.map((item, i) => i === index ? { ...item, value: display.expression ? JSON.stringify(e.target.value) : e.target.value } : item) })} /></label>
                    <button disabled={dirty} onClick={() => setBindingDraft({ ...bindingDraft, outputs: bindingDraft.outputs.filter((_, i) => i !== index) })}>Remove output {index + 1}</button>
                  </div>;
                })}
                {dictionaryData && dataProperties && <datalist id="output-data-fields">{dataKeys.filter(item => safeOutputKey(item.key, dataProperties)).map(item => <option key={item.key} value={item.key} />)}</datalist>}
                <button disabled={dirty} onClick={() => setBindingDraft({ ...bindingDraft, outputs: [...bindingDraft.outputs, { key: '', value: '""' }] })}>Add output binding</button>
              </>}
              {dirty && <p>Apply or discard the JSON draft to edit bindings.</p>}
              {bindingsDirty && <p>Apply or discard the binding draft before editing JSON, downloading, or changing selection.</p>}
              <div className="row"><button onClick={applyBindingDraft} disabled={!bindingsDirty || dirty}>Apply bindings</button><button onClick={() => setBindingDraft(bindingBase)} disabled={!bindingsDirty}>Discard bindings</button></div>
            </section>
          </>}
          <p>{selectedStep ? 'Edit the complete step, including bindings and custom fields. IDs cannot be renamed.' : 'Edit all workflow properties except Steps. Step order and branch scopes are retained.'}</p>
          <label htmlFor="json-editor">JSON {dirty && '(unapplied changes)'}</label>
          <textarea id="json-editor" spellCheck={false} value={draft} disabled={bindingsDirty} onChange={e => setDraft(e.target.value)} />
          <div className="row"><button onClick={applyDraft} disabled={!dirty || bindingsDirty}>Apply JSON</button><button onClick={() => setDraft(originalDraft)} disabled={!dirty}>Discard draft</button></div>
          {selectedStep && <>
            <p>Location: {scopeLabel(graph, scopes.find(scope => scope.key === selectedStep.scope)!, controlKinds)}. The first step in the root or each Do branch is its entry; deleting or reordering it changes execution.</p>
            <p>{canBranch ? 'Create a nested Do branch, then add its first step using “Where to add”.' : 'Only branch-capable step types can create a Do branch.'}</p>
            <button disabled={!canBranch} onClick={() => {
              let branchKey: string | undefined;
              if (perform(() => {
                const next = mutate(workflow, copy => { const step = getStep(copy, selectedStep.path); if (!('Do' in step)) step.Do = []; (step.Do as unknown[][]).push([]); });
                const branchCount = (getStep(next, selectedStep.path).Do as unknown[][]).length;
                branchKey = findBranchScope(inspectWorkflow(next), selectedStep.path, branchCount - 1)?.key;
                return next;
              }) && branchKey) {
                setScopeKey(branchKey);
                setNotice('Empty Do branch created and selected in “Where to add”. Add its first step to define its entry.');
              }
            }}>Add Do branch</button>
            <button className="danger" onClick={() => {
              if (!window.confirm(`Delete ${selectedStep.id}? The first step in a scope is its entry point.`)) return;
              if (!guard()) return;
              try { setWorkflow(removeStep(workflow, selectedStep.id)); setModified(true); setSelection({ kind: 'workflow' }); setError(''); } catch (e) { setError(message(e)); }
            }}>Delete isolated step</button>
          </>}
        </>}
      </aside>
    </main>
    <footer>Download creates a new file. Validate and run it using <code>workflow-cli validate &lt;file&gt;</code> and <code>workflow-cli run &lt;file&gt;</code>. Layout is not saved. Only open trusted workflows. <a href="./THIRD-PARTY-NOTICES.txt">Third-party notices</a>.</footer>
  </div>;
}
