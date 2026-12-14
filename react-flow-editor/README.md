# Workflow Core visual editor

The editor uses only locally installed dependencies and the CLI's read-only endpoints. Run `npm ci`, `npm test`, and `npm run build`. Vite produces `dist/index.html` and relative assets. `npm run dev` starts a loopback-only development server; without the CLI endpoints its catalog and initial workflow are unavailable, but a JSON file can still be opened.

The production build includes `dist/THIRD-PARTY-NOTICES.txt`, generated from the installed production dependencies' complete license texts, including React and React Flow. Distribute and serve this file alongside the bundle; the footer links to it. React Flow's default on-canvas attribution remains visible. Rebuild notices when dependencies change; the build fails if an installed production package has no recognized license file.

## Host contract

Host the application under an unguessable prefix **ending in `/`**. Serve `index.html`, all `dist` assets, and these relative URLs beneath that same prefix:

- `GET api/catalog`: `{"steps":[{"type":"WorkflowCli.Steps.Log, WorkflowCli","label":"Log","description":"...","inputs":{"Message":"..."},"outputs":{},"supportsBranches":false}]}`
- `GET api/workflow`: `{"workflowJson":"<original JSON text>","fileName":"hello.json"}` or `{"workflowJson":null,"fileName":null}`.

The workflow must be supplied as the original JSON **text**, not a parsed and reserialized object, so duplicate keys and numeric precision can be checked before data is lost. Set normal JSON content types and serve assets locally; no write/run endpoint, external service, or CDN is needed. The host should prevent directory listing and should not redirect the prefix to a URL without the trailing slash.

## Editing

When the host supplies `workflowJson: null`, the editor starts with an empty `NewWorkflow` at version 1. Adding steps requires an available catalog; a new step initially contains only its ID and type. There is no separate New button, and download does not validate the workflow.

Open a JSON file locally, select a step or connection in the diagram, and apply JSON changes explicitly. A step's entire JSON object is editable, including custom fields and nested branches; the workflow editor excludes `Steps` to avoid accidentally replacing the graph. The selected-step binding controls show catalog input and output descriptions. Set or remove catalog inputs, or add, edit and remove output bindings: output keys are destination data keys, while expressions such as `step.Result` are values. String expressions are edited as text; existing non-string values use JSON. Unknown input bindings and untouched output values are preserved. Non-object `Inputs` or `Outputs` are editable only in the complete JSON editor. If metadata is unavailable, inputs remain editable there and existing output bindings remain available.

The sidebars scroll independently. Drag their separators or use the arrow keys while focused to resize them on wide screens; narrow screens stack the panels. The details panel's **Binding layout** setting selects a compact grid or the original cards; switching preserves drafts. Widths and the selected view last for the current session.

Control-flow nodes display their controlling expression, and branch labels identify true, parallel, loop, or per-item branches using CLI catalog metadata. An If has no implicit else: all its Do branches run when true and are skipped when false. Sequence starts its Do branches independently and waits for them, not in numbered order. Steps inside a branch require explicit connections. **Explain step** summarizes the selected step's applied inputs, outputs, branch entries and outgoing connections without evaluating expressions; unapplied drafts are excluded.

Binding and JSON drafts are separate: apply or discard one before editing the other. Switching selection or performing another operation asks before discarding a draft; downloading is blocked until drafts are resolved. Use the CLI catalog to add steps, drag between handles to create `NextStepId`, and use the conditional controls for `SelectNextStep`. Select a connection to reconnect or remove it. Conditional values are entered as JSON, e.g. `"data[\"ready\"]"`; they are not evaluated. Create an empty `Do` branch on a catalog step that supports branches, then add a step to that scope. Dashed connectors show branch containment, not executable links. Empty branches may not validate until populated. Nested scopes and original array order are preserved. The first step in each scope is its entry point. Dragged positions survive workflow changes for the same step IDs in the current session; opening a file resets layout, and layout is not saved across reloads.

The editor refuses duplicate IDs, dangling connections, malformed branches, duplicate JSON keys, numbers that cannot round-trip through JavaScript exactly, and numeric object keys whose ordering JavaScript cannot reliably preserve. It does not interpret or validate Workflow Core expressions. Existing cross-scope connections are displayed and preserved; creating or reconnecting cross-scope links is disabled because their semantics may be ambiguous. ID renaming is disabled. To delete a step, remove its connections first; `Do` must be removed explicitly in JSON. Direct JSON edits are deliberate replacements, so review them carefully. Unsupported structures are rejected with an error instead of being silently dropped. The editor does not guarantee byte-for-byte JSON formatting.

Download requests a new `.edited.json` file and never overwrites the original. The browser may block downloads, so check your downloads; the unsaved indicator remains because the editor cannot confirm that a file was saved. Validate and run the download with `workflow-cli validate <file>` and `workflow-cli run <file>`. Workflow definitions and expressions are trusted code; this editor does not execute them or make them safe.
