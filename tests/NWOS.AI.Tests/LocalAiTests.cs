using System.Net;
using System.Text;
using System.Text.Json;
using NWOS.AI;
using Xunit;

namespace NWOS.AI.Tests;

public sealed class LocalAiTests
{
    [Fact]
    public async Task LocalMode_NeedsNoKey_AndSendsNoAuthorizationHeader()
    {
        string? requestBody = null;
        Uri? requestUri = null;
        string? authorization = null;
        using var httpClient = new HttpClient(new StubHandler(async request =>
        {
            requestUri = request.RequestUri;
            authorization = request.Headers.Authorization?.ToString();
            requestBody = await request.Content!.ReadAsStringAsync();
            return JsonResponse("""{"choices":[{"message":{"content":"Hallo lokal!"}}]}""");
        }));
        var client = new OpenAiChatClient(
            httpClient,
            string.Empty,
            "llama3.2",
            local: true,
            "http://127.0.0.1:11434/v1/chat/completions");

        var reply = await client.CompleteAsync(
            "System",
            new[] { new OpenAiChatMessage("user", "Hallo") },
            CancellationToken.None);

        Assert.Equal("Hallo lokal!", reply);
        Assert.Null(authorization);
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", requestUri!.ToString());
        using var payload = JsonDocument.Parse(requestBody!);
        Assert.Equal("llama3.2", payload.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task LocalAvailability_UsesTagsAndAcceptsLatestModelTag()
    {
        Uri? requestUri = null;
        using var httpClient = new HttpClient(new StubHandler(request =>
        {
            requestUri = request.RequestUri;
            return Task.FromResult(JsonResponse("""{"models":[{"name":"llama3.2:latest"}]}"""));
        }));
        var client = new OpenAiChatClient(
            httpClient,
            string.Empty,
            "llama3.2",
            local: true,
            "http://127.0.0.1:11434/v1/chat/completions");

        var message = await client.CheckLocalAvailabilityAsync(CancellationToken.None);

        Assert.Null(message);
        Assert.Equal("http://127.0.0.1:11434/api/tags", requestUri!.ToString());
    }

    [Fact]
    public async Task LocalAvailability_ExplainsWhenModelIsMissing()
    {
        using var httpClient = new HttpClient(new StubHandler(_ =>
            Task.FromResult(JsonResponse("""{"models":[]}"""))));
        var client = new OpenAiChatClient(
            httpClient,
            string.Empty,
            "llama3.2",
            local: true,
            "http://127.0.0.1:11434/v1/chat/completions");

        var message = await client.CheckLocalAvailabilityAsync(CancellationToken.None);

        Assert.Contains("ollama pull llama3.2", message);
    }

    [Fact]
    public async Task LocalAvailability_ExplainsWhenOllamaCannotBeReached()
    {
        using var httpClient = new HttpClient(new StubHandler(_ =>
            throw new HttpRequestException("connection refused")));
        var client = new OpenAiChatClient(
            httpClient,
            string.Empty,
            "llama3.2",
            local: true,
            "http://127.0.0.1:11434/v1/chat/completions");

        var message = await client.CheckLocalAvailabilityAsync(CancellationToken.None);

        Assert.Contains("Starte Ollama", message);
        Assert.Contains("nicht erreichbar", message);
    }

    [Theory]
    [InlineData("http://example.com/v1/chat/completions")]
    [InlineData("http://user:password@127.0.0.1/v1/chat/completions")]
    [InlineData("ftp://127.0.0.1/v1/chat/completions")]
    public async Task LocalMode_RejectsUnsafeEndpointWithoutSendingRequest(string endpoint)
    {
        var requestSent = false;
        using var httpClient = new HttpClient(new StubHandler(_ =>
        {
            requestSent = true;
            return Task.FromResult(JsonResponse("{}"));
        }));
        var client = new OpenAiChatClient(httpClient, string.Empty, "llama3.2", local: true, endpoint);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CompleteAsync(
                "System",
                new[] { new OpenAiChatMessage("user", "Hallo") },
                CancellationToken.None));

        Assert.False(requestSent);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed class StubHandler(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request);
    }
}
