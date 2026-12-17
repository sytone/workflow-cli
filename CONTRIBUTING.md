# Contributing

Thank you for helping improve Workflow CLI. Bug reports, documentation fixes,
tests, and focused pull requests are welcome.

## Before you start

- Search existing issues and pull requests before opening a new one.
- For a substantial feature or breaking change, open an issue to discuss the
  problem and approach before investing in an implementation.
- Describe bugs with the expected and actual behavior, a minimal reproducible
  example, relevant versions and operating system, and sanitized diagnostics.
- Report suspected vulnerabilities through the private channel in
  [SECURITY.md](SECURITY.md), not in a public issue.

## Development setup

Use the .NET 10 SDK and Node.js with npm. The editor tests require Node.js
22.12+ on the 22.x line, 24.x, or 26 and later. PowerShell 7 (`pwsh`) is
required for PowerShell examples and related tests. Git is needed to work with
a checkout.

Fork and clone the repository, then create a branch for your change. From the
repository root, install the editor's locked dependencies and run the CLI:

```powershell
npm ci --prefix react-flow-editor
dotnet run --project src\WorkflowCli -- run examples\hello.json --data examples\hello-data.json
```

The lockfile uses the public npm registry. The CLI build also builds the
editor; Node.js is not required to run an installed tool.
Follow the source and test documentation conventions in [AGENTS.md](AGENTS.md).

## Secret scanning

Install [pre-commit](https://pre-commit.com/#install), then run
`pre-commit install` in your clone. The Gitleaks hook checks staged changes.
On first use it installs the scanner and may bootstrap Go, requiring network
access. Hooks are not installed automatically and can be bypassed.

Before publishing history, install the
[Gitleaks CLI](https://github.com/gitleaks/gitleaks#installing) and run
`gitleaks git --log-opts="--all" --redact .`. Review findings locally; do not
commit reports containing sensitive data. Revoke or rotate exposed credentials
before removing them from history. Use CI scanning and GitHub push protection
as additional checks when configured.

## Make and verify changes

Keep changes focused. Add tests for changed behavior, update relevant
documentation, and include a reproduction for bug fixes where practical.
Run the relevant checks from the repository root; the complete checks are:

```powershell
dotnet test tests\WorkflowCli.Tests\WorkflowCli.Tests.csproj
npm --prefix react-flow-editor test
npm --prefix react-flow-editor run build
node --test tests\package-version.test.mjs
```

The tests start local processes and use disposable files and SQLite databases.
Some process-containment and storage tests require Windows and are skipped on
other platforms. Do not treat skipped tests as passed; report them in the pull
request. Exercise behavior on the platforms affected by the change. GitHub
Actions runs the build and tests on Windows, Linux, and macOS and checks for
secrets in Git history and advisories in npm and NuGet dependencies.

Root CLI commands live in `src\WorkflowCli\Commands`. A new command implements
`ICliCommand` with a unique, case-sensitive name, usage text, help order, and
a public parameterless constructor. The CLI discovers commands in its own
assembly; it does not load external plugins.

The [editor guide](react-flow-editor/README.md) describes its development
server, host contract, and third-party notices. Rebuild the editor after
changing dependencies so its production notices stay current.

### Generated skill references

A normal CLI build regenerates the portable skill from the README, examples,
and reflected step metadata. Add `Guidance` and an `Example` JSON step fragment
to a local step's `DiagramStep` attribute; omit `Id` and `StepType`, which the
generator supplies. Extend the existing `StepCatalog` metadata for upstream
types that cannot be annotated. Generation compiles the examples through the
DSL without executing them, and fails on missing guidance or invalid examples.

Edit the canonical sources, not generated pages or copied assets, and include
the regenerated changes in your pull request. The ownership manifest protects
customized files and prevents unsafe cleanup. Set `WorkflowSkillDirectory` to
redirect a complete build export. The `SkillStepReferencesDirectory` override
and `workflow-cli steps --references <directory>` generate step references
only; use `workflow-cli skill export <directory>` for a complete bundle.
Design-time builds do not run the generators.

### Packaging

`dotnet pack src\WorkflowCli -c Release -o artifacts` increments the patch
version in `WorkflowCli.csproj` before packing, even if a later pack step fails.
Keep the resulting version change when appropriate. For a test pack that must
not modify the version, pass `-p:AutoIncrementPackageVersion=false`; explicit
versions can also use `-p:Version=1.2.3 -p:PackageVersion=1.2.3`. Update the
project version separately before returning to automatic increments.

With `--no-build`, package and assembly versions may differ. Do not run parallel
packs of the same project. If an interrupted pack leaves
`WorkflowCli.csproj.version.lock`, remove it only after confirming no pack is
running for that project.

Before distributing a package, verify its metadata, mapped debug source paths,
and bundled license and notice files. Review
[THIRD-PARTY-NOTICES.txt](./THIRD-PARTY-NOTICES.txt) when shipped .NET dependencies
change. Resolve the open attribution items in that file before publishing
binaries. The editor build regenerates its notices from the npm lockfile.

### Publishing to nuget.org

After completing the package and attribution review above, create a NuGet
Trusted Publishing policy at https://www.nuget.org/account/trustedpublishing
for repository owner `sytone`, repository `workflow-cli`, workflow file
`publish.yml`, and environment `release`. Configure the GitHub `release`
environment and the Actions variable `NUGET_USER` with the NuGet profile
username authorized to push `BotNexus.WorkflowCli` (not an API key or other
secret). The workflow uses GitHub OIDC to obtain a short-lived publishing
credential; no long-lived NuGet API key is required.

Commit the intended stable version in `WorkflowCli.csproj`, then push a
matching tag such as `v1.2.3`. The `Publish NuGet tool` workflow tests, packs
without incrementing the version, installs the resulting package in an
isolated tool directory, and pushes it to nuget.org. It only accepts a
`v<version>` tag matching the project version. To retry a failed run, rerun it
in Actions or manually dispatch the workflow against that tag. NuGet package
versions cannot be overwritten; use a new version and tag for subsequent
releases. Once published, verify installation with
`dotnet tool install --global BotNexus.WorkflowCli`.

## Submit a pull request

1. Review the diff, including generated files, and remove unrelated changes.
2. Push your branch to your fork and open a pull request against `main`.
3. Explain the problem and solution, link the relevant issue, and list the
   commands run, results, skipped checks, and any compatibility or security
   considerations. Include screenshots for relevant editor changes.
4. Respond constructively to review feedback and update the change as needed.

By submitting a contribution, you confirm that you have the right to contribute
it under this repository's [MIT License](LICENSE). Third-party material retains
its own license and notice requirements.
