using System.Net.Http;
using System.Text;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class HttpRequest(RunSettings settings) : StepBodyAsync
{
    private static readonly HttpClient Client = new();
    public string Url { get; set; } = "";
    public string Method { get; set; } = "GET";
    public string Body { get; set; } = "";
    public string ContentType { get; set; } = "application/json";
    public JObject Headers { get; set; } = new();
    public int TimeoutSeconds { get; set; } = 30;
    public int StatusCode { get; private set; }
    public string Response { get; private set; } = "";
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
