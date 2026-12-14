using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WorkflowCli;

/// <summary>Formats workflow definitions for inspection without executing their steps or expressions.</summary>
public static class WorkflowPreview
{
    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.Ordinal)
    {
        ["Log"] = "Write a message to the log.",
        ["SetText"] = "Set a text value.",
        ["Concat"] = "Join text values.",
        ["Replace"] = "Replace text.",
        ["JsonExtract"] = "Extract a JSON value.",
        ["AssertEqual"] = "Fail if values differ.",
        ["ReadFile"] = "Read a local file.",
        ["WriteFile"] = "Write a local file.",
        ["HttpRequest"] = "Send an HTTP request.",
        ["RunProcess"] = "Run a process (requires opt-in).",
        ["If"] = "Run child steps when the condition is true.",
        ["While"] = "Repeat child steps while the condition is true.",
        ["ForEach"] = "Run child steps for each item.",
        ["Foreach"] = "Run child steps for each item.",
        ["Sequence"] = "Run child branches.",
        ["Delay"] = "Wait before continuing."
    };

    /// <summary>Builds a readable preview and retains the full JSON so users can review details before running.</summary>
    public static string Describe(string json)
    {
        var source = JObject.Parse(json);
        if (source["Steps"] is not JArray steps || steps.Count == 0)
            throw new ArgumentException("Workflow must contain a non-empty Steps array.");
        var result = new StringBuilder();
        result.AppendLine($"Workflow: {source["Id"]}  Version: {source["Version"]}");
        if (source["Description"] is { } description)
            result.AppendLine($"Description: {description}");
        result.AppendLine("Step order follows links and conditions, not necessarily the list order.");
        result.AppendLine();
        AddSteps(result, steps, "");
        result.AppendLine("\nFull definition:");
        result.AppendLine(source.ToString(Formatting.Indented));
        return result.ToString();
    }

    /// <summary>Recursively displays step bindings and nested branches without claiming they execute in list order.</summary>
    private static void AddSteps(StringBuilder result, JArray steps, string indent)
    {
        foreach (var item in steps)
        {
            if (item is not JObject step)
                throw new ArgumentException("Each workflow step must be an object.");
            var type = step["StepType"]?.Value<string>() ?? "(missing type)";
            var fullName = type.Split(',')[0].Trim();
            var name = fullName.Split('.').Last();
            result.AppendLine($"{indent}{step["Id"] ?? "(missing Id)"}: {fullName}");
            if ((fullName.StartsWith("WorkflowCli.Steps.", StringComparison.Ordinal) ||
                 fullName.StartsWith("WorkflowCore.Primitives.", StringComparison.Ordinal)) &&
                Descriptions.TryGetValue(name, out var description))
                result.AppendLine($"{indent}  {description}");
            foreach (var property in new[] { "Inputs", "Outputs", "NextStepId", "SelectNextStep", "CancelCondition", "ErrorBehavior" })
            {
                if (step[property] is { } value)
                    result.AppendLine($"{indent}  {property}: {value.ToString(Formatting.None)}");
            }
            if (step["Do"] is JArray branches)
            {
                for (var i = 0; i < branches.Count; i++)
                {
                    if (branches[i] is JArray branch)
                    {
                        result.AppendLine($"{indent}  Branch {i + 1}:");
                        AddSteps(result, branch, indent + "    ");
                    }
                }
            }
            result.AppendLine();
        }
    }
}
