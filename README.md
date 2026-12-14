# Workflow CLI

A local, single-run Workflow Core JSON runner for prototyping BotNexus workflows.
It uses `WorkflowCore.DSL` and the real Workflow Core engine, not a separate
workflow interpreter. Requires the .NET 10 SDK to build and the .NET 10 runtime
to run. Building also requires Node.js and npm for the local visual editor.

## Quick start

From this directory:

```powershell
npm ci --prefix react-flow-editor
dotnet run --project src\WorkflowCli -- run examples\hello.json --data examples\hello-data.json
dotnet run --project src\WorkflowCli -- validate examples\hello.json
dotnet run --project src\WorkflowCli -- steps
dotnet run --project src\WorkflowCli -- tui
dotnet test tests\WorkflowCli.Tests
```

Or package and install the command as a .NET tool:

```powershell
dotnet pack src\WorkflowCli -c Release -o artifacts
dotnet tool install --global BotNexus.WorkflowCli --add-source .\artifacts
workflow-cli run examples\hello.json --data examples\hello-data.json
```

To try a process step: `workflow-cli run examples\dotnet-version.json --allow-process`.
Run `dotnet tool uninstall --global BotNexus.WorkflowCli` to uninstall.

## Commands and execution

```text
workflow-cli run <workflow.json> [--data <data.json>] [--timeout <seconds>] [--allow-process]
workflow-cli validate <workflow.json>
workflow-cli steps
workflow-cli tui [--timeout <seconds>] [--allow-process]
workflow-cli editor [workflow.json] [--no-browser]
workflow-cli diagram new <diagram.drawio> <workflow-id> [--force]
workflow-cli diagram library <library.xml> [--force]
workflow-cli diagram edit <diagram.drawio> <library.xml> [--editor <executable>] [--force]
workflow-cli diagram export <workflow.json> <diagram.drawio> [--force]
workflow-cli diagram import <diagram.drawio> <workflow.json> [--force]
workflow-cli diagram validate <diagram.drawio>
```

Root commands live in `src\WorkflowCli\Commands`. To add one, implement
`ICliCommand` in this assembly with a unique, case-sensitive name, usage text,
help order, and a public parameterless constructor. The CLI discovers commands
and builds its help text automatically; it does not load external plugins.

### Visual workflow editor

Run `workflow-cli editor examples\hello.json` to open the local React Flow
editor. Use `--no-browser` to print the local URL without opening a browser, or
omit the workflow path to start without a file. The editor loads and downloads
Workflow Core JSON; downloading does not overwrite the original file. Validate
and run the downloaded definition using the normal `validate` and `run`
commands.

The canvas displays steps, sequential and conditional connections, and nested
`Do` branches. Select a step to edit bindings using catalog-driven controls or
edit its full JSON; add steps from the catalog to the workflow or an existing
branch. Existing cross-scope links are displayed, but creating or reconnecting
them is disabled.
Layout is retained during the session but not saved. To avoid silently
changing data, the editor rejects duplicate JSON keys, numbers that JavaScript
cannot preserve exactly, and other ambiguous or invalid structures. Newly added
steps have only an ID and type until configured. Downloading does not validate
the workflow; validate it before running.

The CLI serves the bundled editor and step catalog only on loopback, at a
random session URL. Keep that URL private and stop the editor with Ctrl+C.
The palette, descriptions, and binding guidance come from the same reflected
step metadata as the diagram library. Rebuilding the CLI automatically builds
the editor; after changing frontend dependencies, run
`npm ci --prefix react-flow-editor` first. The .NET tool includes the compiled
editor and does not require Node.js at runtime.

### draw.io diagrams

The CLI can generate a draw.io library from the annotated built-in step classes
and Workflow Core's `If`, `While`, `Foreach`, `Sequence`, and `Delay` primitives
and convert between Workflow Core JSON and a versioned `.drawio` convention.
For example:

```powershell
workflow-cli diagram export examples\hello.json hello.drawio
workflow-cli diagram library workflow-steps.xml
workflow-cli diagram edit hello.drawio workflow-steps.xml --force
# In draw.io, open the library, edit the diagram, and save it.
workflow-cli diagram validate hello.drawio
workflow-cli diagram import hello.drawio hello-from-diagram.json
workflow-cli run hello-from-diagram.json --data examples\hello-data.json
```

For a new diagram, use `workflow-cli diagram new my-flow.drawio MyWorkflow`
before `diagram edit`. The new diagram is incomplete until at least one step is
added. `diagram edit` regenerates the library and starts the installed desktop
application, searching PATH and common installation locations. Use
`--editor <executable>` if it is not found. In draw.io, choose **File > Open
Library from > Device** and select the generated XML library. draw.io desktop
controls its own open libraries; the CLI does not change its settings, hide
other libraries, or automatically open the library. Reuse the same library path
and `--force` to regenerate it; the desktop editor may need the library reopened
or a new window to pick up changes.

All commands refuse to overwrite an existing output unless `--force` is given.
Import and export also reject identical input and output paths. Conversion is
local; no diagram or library is uploaded.

Drag workflow steps from the library and connect them with draw.io connectors.
Use **Edit Data** (Ctrl+M) to set properties. The workflow metadata shape must
remain in the diagram; its `workflowProperties` is a JSON object containing
workflow fields such as `Id` and `Version`. On a step:

* `workflowType` is the assembly-qualified Workflow Core step type.
* `workflowId` is optional: if omitted, the saved draw.io cell ID is used.
  If supplied, it must be unique. Copying a shape with an explicit ID requires
  changing the copy's ID.
* `workflowInputs` and `workflowOutputs` are JSON objects with Workflow Core
  expression bindings. `workflowInputMetadata` and `workflowOutputMetadata`
  describe available properties; they are informational.
* `workflowProperties` holds any other step-level JSON properties. Do not put
  `Id`, `StepType`, `Inputs`, `Outputs`, `NextStepId`, `SelectNextStep`, or
  `Do` there: these have dedicated metadata or connectors.
* `workflowOrder` is a zero-based non-negative integer controlling array order
  within a scope; the first top-level step is the workflow entry point. Set
  unique order values explicitly. Shapes without it follow ordered shapes in
  their saved cell order; position and labels do not determine execution.

For example, on a Concat shape, set `workflowInputs` to
`{"Left":"\"Hello\"","Separator":"\", \"","Right":"data[\"name\"]"}` and
`workflowOutputs` to `{"greeting":"step.Result"}`. On a connected Log shape,
set `workflowInputs` to `{"Message":"data[\"greeting\"]"}`. Expressions use
the same rules as JSON workflows; shape labels and colors are display-only.

An ordinary connector means `NextStepId`. For a conditional connector, use
Edit Data to set `workflowKind` to `select` and `workflowCondition` to a JSON
value containing the condition expression, for example
`"data[\"status\"] == \"ready\""`. Set a unique `workflowOrder` on each
conditional connector when their order matters. Multiple conditions can match.
For nested `Do` branches, set the parent step's `workflowBranches` to the number
of branches; each child must have `workflowParent` set to the parent's step ID,
`workflowBranch` to the zero-based branch index, and a scope-specific
`workflowOrder`. Diagram export adds these fields automatically.

Other shapes can be annotations, but connectors touching a workflow step must
connect to another workflow step. Unknown workflow kinds, missing targets,
duplicate IDs, ambiguous next connectors, and invalid scopes fail explicitly.
Import supports a single-page draw.io XML file, including compressed pages.
Input and decompressed diagram sizes are bounded, and numbers that cannot be
preserved exactly are rejected.
`diagram validate` checks the diagram structure and loads the resulting
definition through Workflow Core without running it. Loading compiles
expressions; it is not a security sandbox.

JSON → diagram → JSON preserves supported workflow fields, expressions, and
array ordering, including nested branches and conditions. Diagram → JSON →
diagram cannot preserve positions, styling, notes, or other visual details:
keep the original `.drawio` file when those matter. The converter does not infer
behavior from arbitrary flowcharts.

### Interactive TUI

Run `workflow-cli tui` in an interactive terminal. Enter or browse for a
workflow JSON and, optionally, one data JSON file. Select **Load** to inspect
the workflow's steps, links, input/output expressions, nested branches, and
full definition. Scroll the inspection pane for details; the displayed step
list is not a guarantee of execution order. Step descriptions come from the
same metadata used by the draw.io library. Select **Run** to validate and run
the files with the normal CLI runner. Results and logs appear in the lower
pane when execution finishes. **Cancel** stops the current run. Use Tab to move
between controls and Esc to exit. Clear the data path to run without data.

The TUI rereads files when Run is selected. If a path or file changed since
loading, it refreshes the preview and requires another Run selection. It
defaults to a 300-second timeout; use `--timeout` to
change it. `RunProcess` remains disabled unless the TUI itself was started with
`--allow-process`. As with the CLI, only run trusted workflows. Cancelling
terminates the runner process tree; already completed file, network, or external
process side effects are not undone.

`run` prints the final workflow data as JSON to stdout; step logs and errors go
to stderr. A completed workflow exits 0; invalid input, step failure, suspension,
termination, timeout, or cancellation exits nonzero. The default timeout is
300 seconds (range 1–86400). Ctrl+C cancels the run. `validate` loads and compiles
the definition but does not execute it or guarantee runtime success. Relative
file paths are resolved from the CLI's current working directory.

State is in memory only and is lost when the command exits. This is not a
durable service: external events cannot be delivered by another CLI invocation,
and waiting, scheduled, or long-running workflows must complete before timeout.
The CLI defaults the definition's error behavior to `Terminate` if unspecified;
explicit Workflow Core error policies still apply. The timeout is a best-effort
host deadline, not isolation from arbitrary custom step code.

## Writing definitions

Definitions follow the
[Workflow Core JSON DSL](https://workflow-core.readthedocs.io/en/latest/json-yaml/).
`Id`, `Version`, `Steps`, `StepType`, `NextStepId`, expressions, and control
structures are Workflow Core's. Step types use their fully qualified name, for
example `WorkflowCli.Steps.Log, WorkflowCli`. Input strings are **expressions**,
so a literal string is written as `"\"hello\""`, while `data["name"]` is written
as `"data[\"name\"]"`. With the included DSL version, numbers and booleans
must also be expression strings, for example `"TimeoutSeconds": "20"` and
`"Append": "true"`.

If `DataType` is omitted, the CLI supplies `WorkflowCli.WorkflowData, WorkflowCli`,
a string-keyed dictionary. Supply initial values as a JSON object with `--data`;
bind inputs with `data["key"]` and outputs with `"key": "step.Property"`.
An explicit Workflow Core `DataType` is respected when its type is available to
the application. `examples\hello.json` demonstrates data passing, and
`examples\file-roundtrip.json` demonstrates file I/O. Workflow Core's
`WorkflowCore.Primitives.If`, `While`, `Foreach`, `Sequence`, `Delay`, and
other engine primitives can be used with the upstream DSL.

## Included steps

All names below have the prefix `WorkflowCli.Steps.` and assembly `WorkflowCli`.
Properties listed under outputs can be mapped to workflow data via `Outputs`.

| Step | Inputs | Outputs / behavior |
| --- | --- | --- |
| `Log` | `Message` | Writes to stderr. |
| `SetText` | `Value` | `Result`: input text. |
| `Concat` | `Left`, `Right`, `Separator` | `Result`: concatenated text. |
| `Replace` | `Text`, `OldValue`, `NewValue` | `Result`: ordinal replacement. Empty `OldValue` fails. |
| `JsonExtract` | `Json`, `Path` (Newtonsoft JSONPath) | `Result`: string value or compact JSON; missing path fails. |
| `AssertEqual` | `Actual`, `Expected` | Fails the step unless strings match ordinally. |
| `ReadFile` | `Path` | `Content`: UTF-8 text. Missing files fail. |
| `WriteFile` | `Path`, `Content`, `Append` (default false) | Writes UTF-8 text; overwrites unless appending. Parent directory must exist. |
| `HttpRequest` | `Url`, `Method` (default GET), `Body`, `ContentType` (default application/json), `Headers` (object), `TimeoutSeconds` (default 30) | `StatusCode`, `Response`; non-2xx responses fail the step. Header names must be request headers. |
| `RunProcess` | `FileName`, `Arguments`, `WorkingDirectory`, `TimeoutSeconds` (default 60) | `StandardOutput`, `StandardError`, `ExitCode`; nonzero exit fails. Requires `--allow-process`. |

HTTP and process timeouts must be 1–3600 seconds. `RunProcess` starts an
executable directly without a shell; argument quoting follows .NET/platform
rules. Explicitly invoking a shell is possible only when the executable itself
is a shell. The CLI attempts to stop the process tree on cancellation or timeout.
HTTP request bodies are sent only when `Body` is nonempty.

## Trust and safety

**Only run trusted definitions and data. This CLI is not a sandbox.** Workflow
Core expressions and step types may execute code; built-in file and HTTP steps
can access local files and the network. `--allow-process` gates only the included
`RunProcess` step, not other steps, expressions, or custom types. Run with
least privilege and use an isolated environment for experiments. Outputs,
errors, command arguments, process output, and workflow data may contain secrets;
do not place secrets in definitions or publish their logs. Workflow Core supports
environment-variable expressions where appropriate, but that does not make
workflow execution or output secret-safe.
