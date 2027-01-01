# Workflow CLI

A local, single-run Workflow Core JSON runner for prototyping BotNexus workflows.
It uses `WorkflowCore.DSL` and the real Workflow Core engine, not a separate
workflow interpreter. Requires the .NET 10 SDK to build and the .NET 10 runtime
to run. Building also requires Node.js and npm for the local visual editor.

## Quick start

**Only run trusted definitions and data.** Workflow CLI is not a sandbox.
See [Trust and safety](#trust-and-safety) before running downloaded workflows.

From this directory:

```powershell
npm ci --prefix react-flow-editor
dotnet run --project src\WorkflowCli -- run examples\hello.json --data examples\hello-data.json
dotnet run --project src\WorkflowCli -- validate examples\hello.json
dotnet run --project src\WorkflowCli -- steps
dotnet run --project src\WorkflowCli -- tui
```

Or package and install the command as a .NET tool:

```powershell
dotnet pack src\WorkflowCli -c Release -o artifacts
dotnet tool install --global BotNexus.WorkflowCli --source .\artifacts
workflow-cli run examples\hello.json --data examples\hello-data.json
```

Packing increments the project patch version, even if a later pack step fails.
To install a newer package after the tool is already installed, use
`dotnet tool update --global BotNexus.WorkflowCli --source .\artifacts`.

To try a process step: `workflow-cli run examples\dotnet-version.json --allow-process`.
Run `dotnet tool uninstall --global BotNexus.WorkflowCli` to uninstall.

## Commands and execution

```text
workflow-cli run <workflow.json> [--data <data.json>] [--timeout <seconds>] [--allow-process] [--steps <manifest.json>]...
workflow-cli validate <workflow.json> [--steps <manifest.json>]...
workflow-cli steps [--references <directory>] [--steps <manifest.json>]...
workflow-cli skill export <directory>
workflow-cli tui [--timeout <seconds>] [--allow-process]
workflow-cli editor [workflow.json] [--no-browser]
workflow-cli diagram new <diagram.drawio> <workflow-id> [--force]
workflow-cli diagram library <library.xml> [--force]
workflow-cli diagram edit <diagram.drawio> <library.xml> [--editor <executable>] [--force]
workflow-cli diagram export <workflow.json> <diagram.drawio> [--force]
workflow-cli diagram import <diagram.drawio> <workflow.json> [--force]
workflow-cli diagram validate <diagram.drawio>
```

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
them is disabled. New steps are brought into view; they are not automatically
connected. To create a scope, select a branch-capable step, use **Add Do
branch**, then add steps to the selected branch. A scope is a nested sequence
controlled by its parent, not an independent set of data variables.

For an **If**, every Do branch is a true branch; false skips them and there is
no automatic else branch. For a **Sequence**, Do branches start independently
and the parent waits for all of them; their numbers do not specify execution
order. Use explicit `NextStepId` or `SelectNextStep` links to order steps within
a branch. **While** repeats its branches while its condition is true, and
**For each** runs them for each collection item. Select a step and choose
**Explain step** to inspect its applied configuration, branches and outgoing
connections. Expressions are displayed, not evaluated; apply pending drafts
to include them in the explanation.

The sidebars scroll independently. On wider screens, drag their inner edges
(or focus a separator and use the arrow keys) to resize them. In the details
panel, **Binding layout** switches between the compact grid and original cards
without losing a draft. These display settings last for the current session.
On narrow screens the panels stack instead of resizing horizontally.

Expand **Input and output data** to create or open a separate input JSON object,
add fields, apply edits and download it. In a step's bindings, choose an input
field or possible step output, and map each step output property to a
destination data key. Input suggestions include the applied input object and
outputs of connected predecessors in the same or enclosing scopes. A step's own
outputs, disconnected steps, sibling branches, and outputs inside a completed
branch are not inferred; enter an expression manually when appropriate. A
suggested output is not guaranteed to exist: conditions may skip its producer,
and cycles may reach it only on a later iteration.

With the default data type, input fields and mapped step outputs share one
workflow-wide dictionary. The final dictionary is the output JSON printed by
`run`, not a separate output object. It includes the input fields and any
updates made during execution. Map individual outputs to simple top-level keys;
dotted destinations and names matching dictionary properties have different
Workflow Core semantics. The editor warns about these and retains advanced
expressions for manual editing. For an explicit custom `DataType`, dictionary
shortcuts are disabled and its type-specific expressions must be entered
manually. Input data is not embedded in the workflow JSON and the editor does
not run it. Use both downloaded files, for example:

```powershell
workflow-cli validate workflow.edited.json
workflow-cli run workflow.edited.json --data workflow-data.edited.json
```

The editor automatically arranges loaded workflows from top to bottom,
including nested branches. Use **Auto layout** to rearrange after edits; it
changes only visual positions. Drag nodes to adjust them, use the minimap to
navigate, and use **Fit View** for an overview. Large workflows initially
focus on the entry step at a readable zoom. Layout is retained during the
session but not saved. To avoid silently
changing data, the editor rejects duplicate JSON keys, numbers that JavaScript
cannot preserve exactly, and other ambiguous or invalid structures. Newly added
steps have only an ID and type until configured. Downloading does not validate
the workflow; validate it before running.

The CLI serves the bundled editor and step catalog only on loopback, at a
random session URL. Keep that URL private and stop the editor with Ctrl+C.
The palette, descriptions, and binding guidance come from the same reflected
step metadata as the diagram library. The .NET tool includes the compiled editor
and does not require Node.js at runtime.

### Complete SDLC showcase

[`examples\complex-workflow.json`](examples/complex-workflow.json) uses every
catalog step: it fetches a local JSON manifest, checks and extracts data,
conditionally approves it, runs parallel preparation branches, iterates over
checks, completes a while loop, and writes, reads, and verifies a report. One
parallel branch runs `dotnet --version`; the other uses a short delay. ForEach
branches may log in any order.

From the repository root, start a loopback-only server in one terminal (requires
Python), then validate and run the workflow in another (requires the .NET SDK):

```powershell
# Terminal 1: leave running while the workflow executes.
python -m http.server 8765 --bind 127.0.0.1 --directory examples

# Terminal 2:
workflow-cli validate examples\complex-workflow.json
workflow-cli editor examples\complex-workflow.json
workflow-cli run examples\complex-workflow.json --data examples\complex-data.json --allow-process --timeout 45
```

The editor command blocks until stopped, so run it separately or close it before
running the workflow. Stop the HTTP server with Ctrl+C. To use another local
server or port, change `inputUrl` in a copy of
[`examples\complex-data.json`](examples/complex-data.json). The `outputFile`
path is relative to the run's current directory and is **overwritten**; change it
to a safe path before running. The expected report is
`BotNexus SDLC Factory | READY | approved`. The `--allow-process` flag
explicitly permits the process and PowerShell steps; omit it and the workflow fails at that step.
PowerShell 7 (`pwsh`) and `dotnet` must be available on PATH.

### draw.io diagrams

The CLI can generate a draw.io library from the annotated built-in step classes
and Workflow Core's native `Decide`, `If`, `While`, `Foreach`, `Sequence`, and `Delay` primitives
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

### Agent authoring skill

The repository includes a discoverable
[`workflow-json` skill](.github/skills/workflow-json/SKILL.md) under
`.github/skills`. In a supporting agent client, invoke `/workflow-json` or ask
the agent to create a Workflow CLI JSON workflow. Reload the agent's skill
catalog or start a new session if a newly added skill is not yet listed.

Agents start with the generated [step index](.github/skills/workflow-json/references/index.md),
scan summaries, then load only the linked step pages they need. Each page contains
the exact executable type, reflected CLR input/output types, binding descriptions,
usage constraints, and an expression-based JSON step example.

The entire skill directory is portable. Copy it to a supported workspace or user
skill location, or export it using the installed .NET tool:

```powershell
workflow-cli skill export "$HOME\.copilot\skills\workflow-json"
```

The bundle includes `references\guide.md` exported from this README,
`references\onboarding.md` exported from the setup section below, and complete
JSON examples under `assets\examples`. All Markdown links stay within the skill
or point to external documentation. Authoring does not require the source
checkout; running or validating a workflow requires the CLI. The .NET tool embeds
the canonical skill, README, and examples so it can export without source files,
Git, or Node.js.

Unchanged files keep their timestamps. A `.workflow-cli-generated.json` manifest
tracks content hashes so removed generated files can be cleaned up safely,
including JSON assets that cannot carry Markdown ownership comments. Modified
exports and hand-written filename collisions fail rather than being overwritten.
Unrelated hand-written files are preserved. Do not edit generated pages or assets
directly; customize copies outside the managed bundle.

`workflow-cli steps --references <directory>` exports only step references; use
`skill export` when distributing the complete bundle.

<!-- skill-onboarding:start -->
### Portable skill onboarding

The skill is self-contained for authoring. Install the CLI separately to compile
or execute workflow definitions. Do not install tools, change PATH, or change
agent configuration without the user's approval.

**Install the .NET tool**

Install the .NET 10 SDK (or a compatible SDK plus the .NET 10 runtime). Obtain
`BotNexus.WorkflowCli` from the maintainer's approved package feed or a directory
containing the supplied `.nupkg`. Publication on the public NuGet feed is not
assumed. This example uses a local package directory; substitute the actual feed
or directory supplied by the maintainer:

```powershell
dotnet --info
dotnet tool install --global BotNexus.WorkflowCli --source 'C:\packages\workflow-cli'
workflow-cli --help
```

If installed already, use `dotnet tool update --global BotNexus.WorkflowCli`
with the same `--source` instead. For command-not-found errors, inspect
`dotnet tool list --global` and the user's `.dotnet\tools` PATH entry. Open a new
terminal after an approved PATH change. Node.js and Git are not needed to use
the installed tool. PowerShell 7 `pwsh` is needed only for workflows using the
PowerShell step.

**Install or refresh the skill**

Choose a skill location supported by the agent client. For example, Copilot user
skills can live under `$HOME\.copilot\skills`; a workspace can use `.github\skills`.
Export the whole skill, not only its Markdown step references:

```powershell
$skill = Join-Path $HOME '.copilot\skills\workflow-json'
workflow-cli skill export $skill
```

Alternatively copy the entire supplied `workflow-json` folder, including
`assets`, `references`, and `.workflow-cli-generated.json`. Reload the agent's
skill catalog or start a new session. Never rely on paths outside that folder.
Read the bundled step index first; load only the pages needed for the workflow.

If files are missing or the tool version has changed, rerun `skill export` using
the same CLI installation that will validate/run the workflows. Export reports
conflicts when managed files were customized. Back up those changes and export
to a fresh directory, then keep custom workflows outside the managed bundle.
Do not delete or bypass the ownership manifest to force an overwrite.

**Check the installation safely**

Resolve bundled assets from the skill folder, not the caller's current directory:

```powershell
workflow-cli validate (Join-Path $skill 'assets\examples\hello.json')
workflow-cli run (Join-Path $skill 'assets\examples\hello.json') --data (Join-Path $skill 'assets\examples\hello-data.json') --timeout 30
```

The expected final JSON includes `"greeting": "Hello, BotNexus"`. This example
does not launch tools, call HTTP endpoints, or write files. Other bundled examples
may have side effects or require a local server; inspect their guide instructions
and data before running them. Run file/process examples from an approved scratch
directory, not the installed skill directory.

**Build from source only when needed**

Clone the public repository. Source builds require Node.js/npm in addition to .NET:

```powershell
git clone https://github.com/sytone/workflow-cli.git
Set-Location .\workflow-cli
npm ci --prefix react-flow-editor
dotnet pack .\src\WorkflowCli -c Release -o .\artifacts
dotnet tool install --global BotNexus.WorkflowCli --source .\artifacts
```

Use `dotnet tool update` instead of install for an existing installation. Packing
increments the patch version. Export the skill again from the installed tool when
deploying it elsewhere.
<!-- skill-onboarding:end -->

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
| `IfElse` | Boolean `Expression` (default false) | Boolean wrapper over native `Decide`; use complementary `SelectNextStep` conditions against the saved `outcome`. Shown as **If / else**. |
| `ReadFile` | `Path` | `Content`: UTF-8 text. Missing files fail. |
| `WriteFile` | `Path`, `Content`, `Append` (default false) | Writes UTF-8 text; overwrites unless appending. Parent directory must exist. |
| `HttpRequest` | `Url`, `Method` (default GET), `Body`, `ContentType` (default application/json), `Headers` (object), `TimeoutSeconds` (default 30) | `StatusCode`, `Response`; non-2xx responses fail the step. Header names must be request headers. |
| `RunProcess` | `FileName`, `Arguments`, `WorkingDirectory`, `TimeoutSeconds` (default 60) | `StandardOutput`, `StandardError`, `ExitCode`; nonzero exit fails. Requires `--allow-process`. |
| `RunPowerShell` | Exactly one of `Script` or `ScriptPath`; `ParametersJson` (JSON object text, default `{}`), `WorkingDirectory`, `TimeoutSeconds` (default 60) | `StandardOutput` (UTF-8 text), `StandardError`, `ExitCode`; errors/nonzero exits fail. Requires PowerShell 7 `pwsh` on PATH and `--allow-process`. |

HTTP and process timeouts must be 1–3600 seconds. `RunProcess` starts an
executable directly without a shell; argument quoting follows .NET/platform
rules. Explicitly invoking a shell is possible only when the executable itself
is a shell. The CLI attempts to stop the process tree on cancellation or timeout.
On Windows, inherited job objects also terminate tool descendants when the CLI
host dies, or when their process step exits (successfully or otherwise). A small
internal CLI launcher establishes the step's job **before** starting the tool,
avoiding a spawn/assignment race. Background children cannot outlive their step;
use an externally managed service for deliberately long-lived tools. Hosting
restrictions that prevent job assignment fail the step explicitly. These jobs
are lifetime management, not a sandbox, and do not control services, remote
processes, or work delegated outside the descendant tree. Host-crash containment
on Linux/macOS is not implemented; cancellation/timeout still attempts tree cleanup.
HTTP request bodies are sent only when `Body` is nonempty.

### Host-defined steps

An application that embeds workflow-cli can publish steps it executes itself,
so workflow JSON names the application's operations directly instead of
encoding them as text for the host to interpret. The host writes a manifest and
passes it with `--steps` (repeatable) to `run`, `validate` and `steps`:

```json
{
  "namespace": "acme",
  "steps": [
    {
      "name": "deploy",
      "description": "Deploy a build to an environment.",
      "guidance": "Idempotent per step Id; the host reconciles unknown outcomes.",
      "inputs": {
        "target": { "type": "string", "required": true, "description": "Environment name." },
        "notes": { "type": ["string", "array"], "description": "Release notes." }
      }
    }
  ]
}
```

A workflow then uses `"StepType": "acme/deploy"` with literal JSON `Inputs`:

```json
{ "Id": "deploy-dev", "StepType": "acme/deploy", "Inputs": { "target": "dev", "notes": ["First line", "Second line"] } }
```

Input types are `string`, `number`, `integer`, `boolean`, `array` and
`object`. `validate` rejects unknown inputs, missing required inputs, wrong
types, `Outputs` on a host step, a missing `Id`, a malformed `invoke` block and
a step type no manifest defines. Inputs are data: the CLI does not evaluate them as expressions, so
any placeholder syntax belongs to the host.

#### Invoked steps

A step with an `invoke` block, on the manifest (shared by every step) or on
one step, is called synchronously when the run reaches it. Its declared
`outputs` are written to the workflow data as `<step Id>.<output>`, so later
steps and conditions can route on the host's answer:

```json
{
  "namespace": "acme",
  "invoke": {
    "http": {
      "url": "{env:ACME_HOST_URL}",
      "headers": { "Authorization": "Bearer {env:ACME_HOST_TOKEN}" },
      "timeoutSeconds": 120
    }
  },
  "steps": [
    {
      "name": "check",
      "description": "Check a release gate.",
      "inputs": { "gate": { "type": "string", "required": true } },
      "outputs": { "status": { "type": "string", "description": "open or closed." } }
    }
  ]
}
```

```json
{ "Id": "gate", "StepType": "acme/check", "Inputs": { "gate": "release" }, "NextStepId": "Route" },
{ "Id": "Route", "StepType": "WorkflowCore.Primitives.If, WorkflowCore",
  "Inputs": { "Condition": "Convert.ToString(data[\"gate.status\"]) == \"open\"" }, "Do": [[ ... ]] }
```

The CLI POSTs `{ "id", "type", "inputs" }` as JSON to the URL and expects a
2xx response of `{ "outputs": { ... } }`. Declared outputs the host omits are
`null`. A non-2xx status, a timeout, an undeclared output or a value of the
wrong type fails the step and the run. `{env:NAME}` in the URL or a header
value is read from the CLI's environment when the call is made, so a host can
pass a per-run endpoint and token without writing them to a file; a missing
variable fails the step before any call. Only `http` is supported.

Unlike `HttpRequest`, the endpoint, headers and request shape come from the
host's manifest, not the workflow: an author chooses the step and its typed
inputs, and the host can bind each call to its own run, journal and
credentials.

#### Recorded steps

A step without `invoke` is never performed by the CLI. When a run reaches
one, it appends `{ "id", "type", "inputs" }` to the reserved `hostSteps`
array in the output data and continues. The host executes the requests after
the run completes, in order, under its own credentials, idempotency and
recovery rules. Invoked steps are also listed there with `"invoked": true`.

For both kinds, the step `Id` is the request's identity, so keep it stable
across edits to in-flight work, and:

- Branch on a recorded step's result only in a later run: it does not exist
  until the host runs it. Use an invoked step to branch in the same run.
- A host step reached more than once in a run (for example inside `Foreach`)
  fails the run instead of duplicating an effect.
- Parallel branches do not order their requests; keep ordered effects in one
  branch with explicit `NextStepId` links.
- Input data cannot contain `hostSteps`, and a host step requires the default
  data dictionary. `Outputs` mappings are rejected on host steps. The draw.io,
  editor and server commands do not load manifests yet.

### PowerShell and decision examples

```powershell
workflow-cli validate examples\powershell.json
workflow-cli run examples\powershell.json --allow-process
workflow-cli editor examples\if-else.json
workflow-cli run examples\if-else.json
workflow-cli editor examples\decide.json
workflow-cli run examples\decide.json
```

`RunPowerShell` runs without profiles or interactive prompts. `ParametersJson` is
an expression returning JSON object **text**, splatted as named script parameters,
not interpolated into executable code. See [`powershell.json`](examples/powershell.json)
for the DSL string escaping. A script can declare `param($Name)` and use `$Name`
normally. Parameter names must be nonempty and case-insensitively unique.
`ScriptPath` is resolved relative to `WorkingDirectory` (or the CLI directory);
paths containing spaces do not need shell quoting. No execution-policy bypass is
applied. Large encoded scripts can exceed OS command-line limits; use a script file
instead. To return structured data, emit `ConvertTo-Json` and parse the captured
text with `JsonExtract`. This does not preserve live PowerShell objects.

Non-terminating PowerShell errors are made terminating by default.
Thrown errors, `exit N` with nonzero N, and a final nonzero native exit code fail
the step. Scripts can deliberately handle their own errors; do not suppress a
failure that should fail the workflow. Timeout/cancellation attempts to kill the
entire process tree, but cannot undo external side effects. If `pwsh` is missing,
install PowerShell 7 or correct PATH; the step fails rather than falling back.

The editor exposes two distinct step types from the shared CLI catalog:

- **Decide** is `WorkflowCore.Primitives.Decide, WorkflowCore`, the native,
  general-purpose primitive. Its `Expression` produces an outcome of any type.
  Add conditional connections under **Connections**, or edit `SelectNextStep`
  in JSON, comparing the saved `outcome` with the desired cases. Each matching
  condition can run; use mutually exclusive conditions for a single choice.
  There is no implicit default/else path. A normal `NextStepId`, if supplied,
  runs unconditionally. [`decide.json`](examples/decide.json) demonstrates text
  outcomes and an explicitly configured default.
- **If / else** is `WorkflowCli.Steps.IfElse, WorkflowCli`, a Boolean-specific
  wrapper that delegates outcome creation to native `Decide`. It adds the paired
  true/else editor controls, not a separate branching engine.

For **If / else**, set its
Boolean `Expression` input, then select both outgoing targets under **True / else
paths**. The editor creates complementary `SelectNextStep` expressions against
the saved `outcome`; it does not evaluate the condition again. Connect each branch
end to a shared continuation explicitly. Existing custom routing is preserved for
JSON editing, not silently replaced. The older `If` still runs all its `Do`
branches when true and skips them all when false; its second branch is not else.
[`if-else.json`](examples/if-else.json) demonstrates the wrapper. Existing JSON
using native `Decide` for Boolean true/else routing still runs unchanged; its
routing can be edited through Connections or JSON. The paired controls apply to
the explicit `IfElse` step. The if/else and complete-showcase examples are version
2 to keep their updated definitions distinct from previously saved version 1.

## Workflow persistence

Workflow Core's [persistence providers](https://workflow-core.readthedocs.io/en/latest/persistence/)
store engine execution state between steps: workflow instance identity/status/data,
execution pointers and step persistence data, scheduled wake-ups, event
subscriptions/events, and execution errors. A durable provider (for example
SQLite, SQL Server, PostgreSQL, or MongoDB) lets a suitably configured host recover
unfinished instances after restart. Event waits and timers need not keep a script
or thread alive. The records also support instance inspection and engine
suspend/resume/terminate operations; provider capabilities and retention vary.

**Use `server` for durable execution.** The server uses the official Workflow Core
SQLite provider, saving native instance state and immutable JSON definitions in
`workflow.db` inside its state directory. Saved definitions load before workers
start, so recovery does not require the original workflow/data files. Use the
same CLI build/step implementations when recovering existing instances.
The original `run` command remains a standalone, bounded, in-memory execution
for compatibility; use `instance start` for durable background execution.

### Start the execution server and dashboard

```powershell
workflow-cli server --state-dir .workflow-cli --allow-process
```

This opens the **execution console**, separate from the definition editor.
It can load local workflow/data JSON files or saved definitions, configure the
default error behavior and retry interval, and start instances. It displays
instance progress/data, step states and retry counts, errors, timers/wake-ups,
events, subscriptions, scheduled engine commands, and effective definitions.
It refreshes every two seconds and explicitly reports lost connections/stale state.
Lifecycle controls suspend, resume/retry, or permanently terminate instances.

Omit `--allow-process` to disable the included process/PowerShell steps.
The server's opt-in is the permission boundary; submissions cannot enable it.
Use `--no-browser` for agents and `--port 8080` for a fixed loopback port
(default: an available ephemeral port). Only one server may own a state directory;
another process fails rather than competing for the same database.

Ctrl+C stops the server. Restart with the **same `--state-dir` and execution-policy
flags** to recover
runnable instances, retry deadlines, timers and event waits. Persisted completed
steps remain complete; an interrupted step resumes from its last committed
engine checkpoint, not from the middle of its script. Suspended instances remain suspended until
explicitly resumed. Reboot recovery requires starting the server again (manually
or with your OS's service/task manager); this command does not install an OS service.
Relative file/process paths use the server's working directory, so restart from
the same directory or use absolute paths in your definitions/data.

### Agent-friendly instance commands

Copy the **private URL printed by `server`** into `$server`; a fresh random
capability URL is generated on each server startup. The URL may include
`?executions`; the CLI accepts that dashboard URL directly.

```powershell
$server = 'http://127.0.0.1:8080/PASTE-THE-PRINTED-TOKEN/'
$started = workflow-cli instance start examples\server-approval.json --data examples\server-data.json --reference build-42 --server $server | ConvertFrom-Json
workflow-cli instance list --server $server
workflow-cli instance status $started.id --server $server
workflow-cli instance publish --name approval --key build-42 --server $server
workflow-cli instance events --server $server
workflow-cli instance subscriptions --server $server
workflow-cli instance schedule --server $server
workflow-cli instance definitions --server $server
```

The [approval example](examples/server-approval.json) waits on an event, then
on a ten-second timer; stop/restart the server during either wait to inspect
recovery. [Its input data](examples/server-data.json) supplies the correlation key.
`WaitFor` is an upstream DSL primitive; types not in the visual catalog can still
be edited in JSON. Publish accepts `--data event.json` for any JSON payload and
`--at 2026-12-14T20:00:00Z` for future delivery. Instance start accepts object-shaped
`--data input.json`. Each start creates a **new** instance; the CLI does not
silently repeat failed network submissions.

When no `--reference` is supplied, the CLI generates a unique correlation reference.
If the start response is lost, its error reports an **unknown outcome** and that
reference. Reconcile before resubmitting:

```powershell
workflow-cli instance list --reference 'REFERENCE-FROM-THE-ERROR' --server $server
```

The filter is an exact match and applies before paging/counting. The dashboard
also generates a reference for an empty field, retains it on a failed submission,
and offers **Find this reference** / **Exact reference filter**. Direct API clients
should supply their own unique reference. References are **not uniqueness-enforced
idempotency keys**: repeating a start POST, even with the same reference, creates
another instance. An interrupted or still-pending request can have an uncertain
outcome; an empty immediate lookup alone does not prove that resubmission is safe.

Use `instance suspend <id>`, `instance resume <id>`,
`instance retry <id>`, or `instance terminate <id>` with `--server $server`.
`retry` is an explicit alias for resuming a **suspended** instance; automatic
retry deadlines are respected, not forcibly reset. Completed/terminated instances
cannot be resumed. Suspend/terminate take effect between execution cycles; they
do not forcibly interrupt a currently executing step or undo side effects.
List/events/subscriptions/schedule accept `--skip 0 --take 50` (maximum 200).
All management commands print JSON on stdout and fail with a nonzero exit code
and explicit stderr on errors.
An instance briefly locked by an engine worker can return HTTP 409; refresh and
retry the control operation. Mutations are not automatically replayed by the UI
or CLI.

### Retry policy and definition versions

Server registrations default to native `Retry` if `DefaultErrorBehavior` is absent;
standalone `run` retains its existing default of `Terminate`. To wait for manual
intervention, set `"DefaultErrorBehavior": "Suspend"` and then use resume/retry.
Configure `"DefaultErrorRetryInterval": "00:00:05"` for five-second retries,
or per-step `ErrorBehavior` / `RetryInterval` overrides in the upstream DSL.
Retries use Workflow Core's scheduling and retain the instance/pointer history.
There is no new retry-count limit or custom retry scheduler; use the workflow's
own logic for bounded attempts/backoff when needed.

An ID/version pair is immutable: registering identical content is safe, but
changed content requires increasing `Version`. This includes retry configuration.
Existing instances continue with the exact saved version; new versions do not
silently change workflows in progress. Native error records are retained in SQLite;
the instance endpoint/dashboard displays the most recent 100 errors.

### Local management API and storage boundaries

The dashboard and CLI share these routes beneath the private server URL:

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `api/health`, `api/definitions` | Server capabilities and saved definition sources. |
| POST | `api/definitions` | Register a full JSON workflow definition. |
| GET | `api/instances?skip=0&take=50&reference=build-42` | Bounded instance summaries and total count; reference filter is optional. |
| POST | `api/instances` | Start with `definitionId`, integer `version`, optional object `data` and `reference`. |
| GET | `api/instances/{id}` | Native state/data/pointers, step-ID map, errors, subscriptions and effective definition. |
| POST | `api/instances/{id}/{suspend,resume,retry,terminate}` | Native lifecycle control with `{}` body. |
| GET | `api/events`, `api/subscriptions`, `api/scheduled-commands` | Paginated read-only engine records. |
| POST | `api/events` | Publish `name`, `key`, optional `data` and ISO-8601 `effectiveDate`. |

POSTs require `Content-Type: application/json` and `X-WorkflowCli: 1`; browser
requests must be same-origin. Payloads are limited to 16 MiB. The listener binds
only `127.0.0.1`, validates Host and capability path, and does not enable CORS.
Keep its URL private: possession authorizes workflow execution and management,
not just viewing. This is a trusted **local**, single-owner tool, not a
multi-user/network service. Use OS permissions to protect the state directory:
definitions, workflow data and errors can contain sensitive values and are not
encrypted. Back up the entire state directory with the server stopped.
No automatic purge, database migrations, remote authentication or HA clustering
is provided. Do not edit the engine database while it is running.
Corrupt, inaccessible or read-only storage fails startup rather than reporting
a ready engine or silently replacing the database. Storage errors during requests
are explicit failures; worker storage failures are logged. Restore write
capacity/access and restart the same state directory to recover committed state.

The engine database is not a general application database or a complete business
audit log. It does not snapshot an executing PowerShell process or resume partway
through a script. Recovery requires the same definitions/step code to be available;
a step interrupted around an external side effect may run again, so scripts and
other external operations should be idempotent. Persistence does not guarantee
exactly-once execution of external commands.

### Automated failure and recovery coverage

Acceptance tests launch real CLI processes with isolated temporary state, and
clean up their own process handles/files. They cover the following scenarios:

| Fault exercised | Verification |
| --- | --- |
| Host-only kill and whole-tree kill during active PowerShell/process execution | Old descendants stop; the original instance recovers; a committed predecessor is not repeated. Windows-only containment tests. |
| External tool kill, successful exit with a background child, and process deadline | Descendants are reaped; failures/history are visible and suspended work can be retried. |
| Genuine Ctrl+C during active execution | A test-owned private console receives the control event; graceful exit, child cleanup and same-instance recovery are verified for both runners. The shared console is never signalled. |
| Crash during a timer, automatic retry or event wait | Definitions, data, deadlines, retry counts, subscriptions and delayed events survive restart. |
| SQLite capacity exhaustion | A test-only startup hook sets a small native `max_page_count` on every connection to the disposable database. Actual `SQLITE_FULL` (13) is asserted during definition/instance writes and in-flight event delivery; repair/restart preserves valid state. No physical disk is filled. |
| Corrupt database, read-only file and exclusive file handle | Startup rejects the fault without replacing state; after repair the saved workflow executes. Windows file-mode tests do not alter machine ACLs. |
| Competing SQLite writer | An API write waits for a test-owned transaction to release its lock, then commits one valid definition. |
| Writer killed with dirty, uncommitted pages and an on-disk rollback journal | SQLite rolls back the interrupted transaction; definitions remain usable and `PRAGMA integrity_check` returns `ok`. |
| Partial upload disconnect and committed start with an unread/lost response | Partial input creates no instance; committed work remains discoverable by reference across restart. The agent sends one start POST and reports uncertainty rather than replaying it. |
| Concurrent clients/native workers | Sixteen distinct instances, interleaved registrations/event publications and concurrent lifecycle controls recover without crossed data or lost delivered payloads. |

These are reproducible process/storage fault tests, **not an exhaustive
certification**. Actual machine reboot, sudden power loss, physical media/controller
failure, OS service autostart, non-Windows process/console behavior, and sustained
production-scale load have not been tested here. A process kill does not prove
hardware flush guarantees. Validate those in a disposable VM and on the target
deployment/storage stack before relying on this local prototyping tool operationally.

## Trust and safety

**Only run trusted definitions and data. This CLI is not a sandbox.** Workflow
Core expressions and step types may execute code; built-in file and HTTP steps
can access local files and the network. `--allow-process` gates only the included
`RunProcess` and `RunPowerShell` steps, not other steps, expressions, or custom types. Run with
least privilege and use an isolated environment for experiments. Outputs,
errors, command arguments, process output, and workflow data may contain secrets;
do not place secrets in definitions or publish their logs. Workflow Core supports
environment-variable expressions where appropriate, but that does not make
workflow execution or output secret-safe.

## Contributing

See the [contribution guide](CONTRIBUTING.md) for development setup, testing,
security reporting, and pull requests.

## License

Workflow CLI is licensed under the MIT License. Third-party dependencies retain
their own licenses; the editor build includes notices for its production packages.
