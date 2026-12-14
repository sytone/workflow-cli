# Workflow CLI

A local, single-run Workflow Core JSON runner for prototyping BotNexus workflows.
It uses `WorkflowCore.DSL` and the real Workflow Core engine, not a separate
workflow interpreter. Requires the .NET 10 SDK to build and the .NET 10 runtime
to run.

## Quick start

From this directory:

```powershell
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
```

### Interactive TUI

Run `workflow-cli tui` in an interactive terminal. Enter or browse for a
workflow JSON and, optionally, one data JSON file. Select **Load** to inspect
the workflow's steps, links, input/output expressions, nested branches, and
full definition. Scroll the inspection pane for details; the displayed step
list is not a guarantee of execution order. Select **Run** to validate and run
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
`WorkflowCore.Primitives.If`, `While`, `ForEach`, `Sequence`, `Delay`, and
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
