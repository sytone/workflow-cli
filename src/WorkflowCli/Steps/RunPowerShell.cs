using System.Text;
using System.Text.Json;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Runs trusted PowerShell 7 scripts without requiring workflow authors to quote a shell command line.</summary>
/// <param name="settings">The same process opt-in and cancellation policy used by RunProcess.</param>
[DiagramStep("Run PowerShell", "Run an inline script or .ps1 file with named JSON parameters using pwsh; requires --allow-process.",
    Guidance = """
        Use for trusted PowerShell 7 automation. Requires pwsh on PATH and explicit --allow-process on the run/server host. Supply exactly one of Script or ScriptPath. ScriptPath resolves relative to WorkingDirectory; an empty WorkingDirectory inherits the host directory.
        ParametersJson is JSON object text, passed as named parameters rather than interpolated code. It defaults to "{}". Parameter names must be nonempty and case-insensitively unique. TimeoutSeconds defaults to 60 (allowed range 1-3600).
        Runs without profiles or interactive prompts. Non-terminating PowerShell errors become terminating; thrown errors, nonzero exit, or a final failed native command fail the step. Output is UTF-8 text, not PowerShell objects; emit ConvertTo-Json for JsonExtract. Use ScriptPath for scripts too large for OS command-line limits. Make side effects replay-safe. Background descendants cannot outlive the step on Windows.
        """,
    Example = """{"Inputs":{"Script":"\"param($Name) Write-Output ('Hello, ' + $Name)\"","ParametersJson":"\"{\\\"Name\\\":\\\"BotNexus\\\"}\"","TimeoutSeconds":"30"},"Outputs":{"greeting":"step.StandardOutput","exitCode":"step.ExitCode"}}""")]
public sealed class RunPowerShell(RunSettings settings) : StepBodyAsync
{
    /// <summary>Gets or sets inline script text, mutually exclusive with ScriptPath.</summary>
    [DiagramInput("Inline PowerShell script text; use either Script or ScriptPath.")]
    public string Script { get; set; } = "";
    /// <summary>Gets or sets a script file resolved by pwsh relative to WorkingDirectory.</summary>
    [DiagramInput("Path to a .ps1 script; use either ScriptPath or Script.")]
    public string ScriptPath { get; set; } = "";
    /// <summary>Gets or sets named script parameters as JSON data, not interpolated executable text.</summary>
    [DiagramInput("JSON object text for named script parameters, for example {\"Name\":\"BotNexus\"}.")]
    public string ParametersJson { get; set; } = "{}";
    /// <summary>Gets or sets the script directory; empty inherits the CLI directory.</summary>
    [DiagramInput("Working directory; empty uses the current directory.")]
    public string WorkingDirectory { get; set; } = "";
    /// <summary>Gets or sets the bounded deadline shared with the underlying process runner.</summary>
    [DiagramInput("Timeout in seconds, from 1 through 3600.")]
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>Gets text written to the PowerShell success stream for workflow output mapping.</summary>
    [DiagramOutput("PowerShell standard output; use ConvertTo-Json in the script for structured results.")]
    public string StandardOutput { get; private set; } = "";
    /// <summary>Gets captured diagnostic text when the script succeeds.</summary>
    [DiagramOutput("PowerShell standard error.")]
    public string StandardError { get; private set; } = "";
    /// <summary>Gets the process result; nonzero exit codes fail the step instead of applying outputs.</summary>
    [DiagramOutput("PowerShell exit code; nonzero fails the step.")]
    public int ExitCode { get; private set; }

    /// <summary>Encodes script and parameter data separately, then delegates execution safeguards to RunProcess.</summary>
    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        if (!settings.AllowProcess)
            throw new InvalidOperationException("RunPowerShell requires --allow-process.");
        if (string.IsNullOrWhiteSpace(Script) == string.IsNullOrWhiteSpace(ScriptPath))
            throw new ArgumentException("Specify exactly one of Script or ScriptPath.");
        using var parameters = JsonDocument.Parse(ParametersJson);
        if (parameters.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("ParametersJson must be a JSON object.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in parameters.RootElement.EnumerateObject())
            if (string.IsNullOrWhiteSpace(parameter.Name) || !names.Add(parameter.Name))
                throw new ArgumentException("ParametersJson requires nonempty, case-insensitively unique parameter names.");

        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            Script,
            ScriptPath = string.IsNullOrWhiteSpace(ScriptPath) ? null : ScriptPath,
            Parameters = parameters.RootElement
        })));
        // Only Base64 enters executable text; named values are splatted as data rather than evaluated.
        var bootstrap = $$"""
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $payload = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{payload}}')) | ConvertFrom-Json -AsHashtable
            $arguments = $payload.Parameters
            $global:LASTEXITCODE = 0
            if ($payload.ScriptPath) {
                $scriptFile = (Resolve-Path -LiteralPath $payload.ScriptPath -ErrorAction Stop).ProviderPath
                & $scriptFile @arguments
            } else {
                & ([ScriptBlock]::Create($payload.Script)) @arguments
            }
            if (-not $?) { exit 1 }
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            """;
        var command = Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap));
        var process = new RunProcess(settings)
        {
            FileName = "pwsh",
            Arguments = $"-NoLogo -NoProfile -NonInteractive -OutputFormat Text -EncodedCommand {command}",
            WorkingDirectory = WorkingDirectory,
            TimeoutSeconds = TimeoutSeconds,
            OutputEncoding = Encoding.UTF8
        };
        var result = await process.RunAsync(context);
        StandardOutput = process.StandardOutput;
        StandardError = process.StandardError;
        ExitCode = process.ExitCode;
        return result;
    }
}
