---
name: workflow-json
description: Generate, edit, and validate Workflow CLI JSON workflows and input data. Use for creating workflows, wiring steps, configuring branches, or prototyping BotNexus SDLC automation.
---

# Workflow JSON authoring

## Discover before generating

- Load the generated [step index](references/index.md) first.
- Scan its step summaries to choose useful operations.
- Load only the linked detail pages needed for the requested workflow.
- Use those pages for exact StepType names, CLR input/output types, binding descriptions, constraints, and JSON examples.
- Treat the step attributes behind these generated pages as the authority, not a separately maintained catalog.
- Read [Writing definitions](references/guide.md#writing-definitions) for the JSON DSL contract.
- Resolve bundled paths relative to this skill's directory, not the user's current working directory.
- Read [onboarding](references/onboarding.md) if the CLI is unavailable, references are missing, or setup/version mismatches block progress.
- Use the installed `workflow-cli` .NET tool for validation and execution; a source checkout is not required.
- Use the same CLI build for discovery, validation, and execution.
- Refresh the complete bundle with `workflow-cli skill export <skill-directory>` after a tool update.
- Do not use the step-only `steps --references` export to refresh a complete skill.
- Do not hand-edit generated references or assets; follow onboarding for source changes or customized copies.
- Verify non-catalog native types against the installed engine version, such as `WaitFor` in the bundled [durable approval example](assets/examples/server-approval.json).
- Report an unsupported capability instead of inventing a type, property, command flag, or expression helper.
- Do not maintain a second step inventory in this skill.

## Plan the contract

- Determine the requested outcome, required input data, expected output fields, and permitted side effects.
- Choose standalone `run` for bounded prototypes or `server` for durable waits and recovery.
- Define a unique workflow `Id` and a positive integer `Version`.
- Increase `Version` when changing a definition already saved by a server.
- Keep initial data in a separate JSON object, not embedded in the workflow definition.
- Omit `DataType` for the CLI's workflow-wide dictionary unless a real, available custom type is required.
- Identify which completed predecessor produces every non-input data field.
- Treat outputs from skipped or parallel paths as unavailable unless the workflow explicitly guarantees their production.
- Design retryable file, HTTP, and process operations to tolerate replay after a crash.

## Write the documents

- Emit strict JSON without comments, trailing commas, or duplicate keys.
- Put executable steps in the root `Steps` array, not React Flow `nodes` or `edges`.
- Give each step a workflow-wide unique `Id` and an assembly-qualified `StepType`.
- Make the intended entry the first step of the root `Steps` array or each nested branch.
- Connect ordered steps explicitly with `NextStepId`; array position does not connect subsequent steps.
- Keep links inside their containing scope for editor-compatible workflows.
- Use `Inputs` values as expression strings, including numbers and Booleans.
  - Literal text: `"Value": "\"ready\""`.
  - Shared input: `"Value": "data[\"name\"]"`.
  - Number or Boolean: `"TimeoutSeconds": "20"` or `"Append": "false"`.
- Use `Outputs` keys as destination data keys and values as step-property expressions, for example `"greeting": "step.Result"`.
- Prefer simple top-level destination keys rather than dotted names or dictionary property names.
- Use the exact output property exposed by the selected step, not a generic invented `Result`.
- Use initial input data or already-produced outputs in expressions; an early step cannot access a future result.
- Cast dictionary values as demonstrated by the matching example when an expression requires a specific CLR type.
- Treat the final dictionary as the output object, including retained input fields.
- Preserve unrelated fields when editing an existing definition.

## Apply the right control flow

- Choose branching, iteration, and timer steps from the generated index.
- Load each selected control step's detail page before configuring its routes or Do branches.
- Follow a matching [complete example](assets/examples) when composing multiple steps.
- Copy examples into a user-approved working directory before adjusting paths or executing side-effecting workflows.
- Represent `Do` as an array of branch arrays, each containing explicitly connected step objects.
- Avoid concurrent writes to the same shared data key.
- Connect the ends of exclusive outgoing decision paths explicitly when they need a common continuation.
- Use a parent container's continuation after its branches instead of creating cross-scope return links.

## Validate safely

- Check IDs, target existence, scopes, expression quoting, data availability, and output destinations before invoking the CLI.
- Run `workflow-cli validate <workflow.json>`.
- Correct validation failures before claiming the definition is valid.
- Treat validation as definition loading/expression compilation, not a runtime test or security sandbox.
- Run only trusted, authorized, bounded fixtures with `workflow-cli run <workflow.json> --data <input.json> --timeout 30`.
- Omit `--data` when no input file is required.
- Add `--allow-process` only when process or PowerShell execution is explicitly permitted.
- Use temporary paths and controlled endpoints for authorized file/network smoke tests.
- Check the exit code and the final JSON fields against the requested result.
- Inspect stderr for logs and failures; stdout is the final data JSON.
- Exercise both Boolean paths and each relevant multi-way case using isolated fixtures.
- Report missing tools or untested side effects explicitly.
- Read [persistence and management](references/guide.md#workflow-persistence) before generating event waits, retry policies, or server commands.
  - Remember that `run` is in-memory even when a server exists.
  - Keep a persistent server's state directory stable across restarts.
  - Do not automatically resubmit an uncertain instance start; reconcile its reference first.
  - Do not treat a reference as an idempotency key.

## Deliver

- Provide the workflow JSON file.
- Provide a separate input JSON file when needed.
- Describe the required input fields and produced output fields.
- List assumptions, external prerequisites, and intentional side effects.
- Supply exact validate/run commands for the chosen CLI invocation.
- Report commands actually executed and their results.
- Distinguish successful validation from successful execution.
