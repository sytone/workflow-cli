using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WorkflowCli;

/// <summary>Formats workflow definitions for inspection without executing their steps or expressions.</summary>
public static class WorkflowPreview
{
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
            result.AppendLine($"{indent}{step["Id"] ?? "(missing Id)"}: {fullName}");
            var metadata = StepCatalog.Steps.FirstOrDefault(entry => entry.Type.FullName == fullName).Metadata;
            if (metadata is not null)
                result.AppendLine($"{indent}  {metadata.Description}");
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
