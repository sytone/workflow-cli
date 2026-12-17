# Security policy

Report suspected vulnerabilities privately through
[GitHub's vulnerability reporting form](https://github.com/sytone/workflow-cli/security/advisories/new).
Do not open a public issue or include credentials, private workflows, or
unsanitized logs.

Include the affected version or commit, operating system, expected and actual
behavior, impact, and enough sanitized detail to investigate. The maintainer
will follow up in the private report.

Workflow CLI executes trusted workflow definitions. It is not a sandbox, and
`--allow-process` controls only the included process and PowerShell steps.
See [Trust and safety](README.md#trust-and-safety) for the execution boundary.
