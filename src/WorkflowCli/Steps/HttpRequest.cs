using System.Net.Http;
using System.Text;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Sends HTTP requests from workflows and exposes successful responses to later steps.</summary>
/// <param name="settings">Run cancellation shared with the host, so requests stop when the workflow is cancelled.</param>
[DiagramStep("HTTP request", "Send an HTTP request and read its response.",
    Guidance = """
        Use for HTTP integrations. Bind Url to an authorized endpoint. Method defaults to GET, ContentType to application/json, and TimeoutSeconds to 30 (allowed range 1-3600). Empty Body sends no request body.
        Headers is an object of string-valued request headers, not JSON object text. Invalid request headers fail. Non-2xx responses fail before output bindings are applied. Response is text; use JsonExtract for structured payloads. Treat URLs, headers, and bodies as sensitive when appropriate. Make mutating requests idempotent before enabling retries. The example endpoint must be provided before execution.
        """,
    Example = """{"Inputs":{"Url":"data[\"endpoint\"]","Method":"\"GET\"","Headers":{"X-Workflow-Client":"prototype"},"TimeoutSeconds":"30"},"Outputs":{"statusCode":"step.StatusCode","response":"step.Response"}}""")]
public sealed class HttpRequest(RunSettings settings) : StepBodyAsync
{
    private static readonly HttpClient Client = new();
    /// <summary>Gets or sets the request destination supplied by the workflow.</summary>
    [DiagramInput("Request URL.")]
    public string Url { get; set; } = "";
    /// <summary>Gets or sets the HTTP method; GET is used when the workflow omits it.</summary>
    [DiagramInput("HTTP method; defaults to GET.")]
    public string Method { get; set; } = "GET";
    /// <summary>Gets or sets optional request text; an empty value sends no body.</summary>
    [DiagramInput("Optional request body.")]
    public string Body { get; set; } = "";
    /// <summary>Gets or sets the media type used when a request body is present.</summary>
    [DiagramInput("Content type for a nonempty body.")]
    public string ContentType { get; set; } = "application/json";
    /// <summary>Gets or sets string-valued request headers, allowing workflow-defined authentication and metadata.</summary>
    [DiagramInput("Object containing string-valued request headers.")]
    public JObject Headers { get; set; } = new();
    /// <summary>Gets or sets the bounded request deadline in seconds to prevent indefinite waits.</summary>
    [DiagramInput("Timeout in seconds, from 1 through 3600.")]
    public int TimeoutSeconds { get; set; } = 30;
    /// <summary>Gets the response status for workflow output bindings.</summary>
    [DiagramOutput("HTTP response status code.")]
    public int StatusCode { get; private set; }
    /// <summary>Gets the response body for workflow output bindings.</summary>
    [DiagramOutput("Response body as text.")]
    public string Response { get; private set; } = "";
    /// <summary>Sends the request under the run deadline and fails the step on non-success responses.</summary>
    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        if (TimeoutSeconds is < 1 or > 3600)
            throw new ArgumentOutOfRangeException(nameof(TimeoutSeconds));
        using var request = new HttpRequestMessage(new HttpMethod(Method), Url);
        foreach (var header in Headers.Properties())
        {
            if (header.Value.Type != JTokenType.String)
                throw new ArgumentException($"HTTP header '{header.Name}' must be a string.");
            request.Headers.Add(header.Name, header.Value.Value<string>());
        }
        if (Body.Length > 0)
            request.Content = new StringContent(Body, Encoding.UTF8, ContentType);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(settings.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        using var response = await Client.SendAsync(request, timeout.Token);
        StatusCode = (int)response.StatusCode;
        Response = await response.Content.ReadAsStringAsync(timeout.Token);
        response.EnsureSuccessStatusCode();
        return ExecutionResult.Next();
    }
}
