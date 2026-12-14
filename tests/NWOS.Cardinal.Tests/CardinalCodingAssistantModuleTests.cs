using System.Net;
using System.Text.Json;
using NWOS.AI;
using NWOS.Contracts;
using Xunit;

namespace NWOS.Cardinal.Tests;

public sealed class CardinalCodingAssistantModuleTests
{
    [Fact]
    public async Task Cardinal_requires_an_explicit_workspace_before_reading_project_files()
    {
        var requestSent = false;
        using var httpClient = new HttpClient(new StubHandler(async request =>
        {
            requestSent = true;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"content":"unexpected"}}]}""",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            };
        }));
        var chatClient = new OpenAiChatClient(httpClient, "test-key", "test-model");
        var statePath = Path.Combine(Path.GetTempPath(), "nwos-cardinal-state-" + Guid.NewGuid().ToString("N"));
        var module = new CardinalCodingAssistantModule(chatClient, statePath);
        await module.StartAsync(CancellationToken.None);
        var request = ModuleMessage.Create(
            "external.ipc",
            module.ModuleId,
            "cardinal.chat",
            """{"messages":[{"role":"user","content":"Erstelle einen kleinen Patch."}]}""",
            PermissionScope.NetworkGeneral);

        var response = await module.HandleMessageAsync(request, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("cardinal.chat.result", response!.MessageType);
        Assert.Equal("nwos.cardinal", response.SourceModuleId);
        Assert.Equal("external.ipc", response.TargetModuleId);
        using var payload = JsonDocument.Parse(response.PayloadJson);
        Assert.Contains("/workspace", payload.RootElement.GetProperty("reply").GetString());
        Assert.False(requestSent);
    }

    [Fact]
    public async Task Cardinal_rejects_non_chat_message_types()
    {
        var module = new CardinalCodingAssistantModule(
            new OpenAiChatClient(new HttpClient(new StubHandler(_ =>
                throw new InvalidOperationException("No request expected."))), "test-key", "test-model"));
        var request = ModuleMessage.Create(
            "external.ipc",
            module.ModuleId,
            "cardinal.execute",
            "{}",
            PermissionScope.None);

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            module.HandleMessageAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task Runtime_errors_are_queued_once_and_cardinal_does_not_review_its_own_failures()
    {
        var requestSent = false;
        using var httpClient = new HttpClient(new StubHandler(_ =>
        {
            requestSent = true;
            throw new InvalidOperationException("No request expected without a workspace.");
        }));
        var stateDirectory = Path.Combine(Path.GetTempPath(), "nwos-cardinal-state-" + Guid.NewGuid().ToString("N"));
        var module = new CardinalCodingAssistantModule(
            new OpenAiChatClient(httpClient, "test-key", "test-model"),
            stateDirectory: stateDirectory,
            workspaceSearchRoots: []);
        await module.StartAsync(CancellationToken.None);
        try
        {
            var failedMessage = ModuleMessage.Create(
                "external.ipc",
                "nwos.marc",
                "marc.developNwos",
                "{}",
                PermissionScope.NetworkGeneral);

            Assert.True(module.TryQueueRuntimeError(failedMessage, new InvalidOperationException("sample failure")));
            Assert.False(module.TryQueueRuntimeError(failedMessage, new InvalidOperationException("sample failure")));

            var cardinalFailure = failedMessage with { TargetModuleId = module.ModuleId };
            Assert.False(module.TryQueueRuntimeError(cardinalFailure, new InvalidOperationException("recursive failure")));
            Assert.False(requestSent);
        }
        finally
        {
            await module.StopAsync(CancellationToken.None);
            if (Directory.Exists(stateDirectory))
            {
                Directory.Delete(stateDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Runtime_error_reviews_are_globally_rate_limited()
    {
        var stateDirectory = Path.Combine(Path.GetTempPath(), "nwos-cardinal-state-" + Guid.NewGuid().ToString("N"));
        var module = new CardinalCodingAssistantModule(
            stateDirectory: stateDirectory,
            workspaceSearchRoots: []);
        await module.StartAsync(CancellationToken.None);
        try
        {
            for (var index = 0; index < 5; index++)
            {
                var message = ModuleMessage.Create(
                    "external.ipc",
                    "nwos.marc",
                    "marc.developNwos",
                    "{}",
                    PermissionScope.NetworkGeneral);
                Assert.True(module.TryQueueRuntimeError(
                    message,
                    new InvalidOperationException($"distinct failure {index}")));
            }

            var rateLimitedMessage = ModuleMessage.Create(
                "external.ipc",
                "nwos.marc",
                "marc.developNwos",
                "{}",
                PermissionScope.NetworkGeneral);
            Assert.False(module.TryQueueRuntimeError(
                rateLimitedMessage,
                new InvalidOperationException("sixth distinct failure")));
        }
        finally
        {
            await module.StopAsync(CancellationToken.None);
            if (Directory.Exists(stateDirectory))
            {
                Directory.Delete(stateDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Runtime_error_creates_a_review_without_applying_the_proposed_edit_or_sending_secrets()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "nwos-cardinal-workspace-" + Guid.NewGuid().ToString("N"));
        var stateDirectory = Path.Combine(Path.GetTempPath(), "nwos-cardinal-state-" + Guid.NewGuid().ToString("N"));
        var relativeFile = Path.Combine("src", "NWOS.Host", "RuntimeErrorHandler.cs");
        var sourceFile = Path.Combine(workspace, relativeFile);
        const string before = "internal const string Marker = \"Fehler\";";
        const string after = "internal const string Marker = \"Vorschlag\";";
        const string secret = "sk-proj-abcdefghijklmnopqrstuvwxyz0123456789";
        var requestReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        Directory.CreateDirectory(Path.Combine(workspace, "src", "NWOS.Host"));
        Directory.CreateDirectory(stateDirectory);
        File.WriteAllText(Path.Combine(workspace, "NWOS.sln"), string.Empty);
        File.WriteAllText(Path.Combine(workspace, "src", "NWOS.Host", "NWOS.Host.csproj"), "<Project />");
        File.WriteAllText(sourceFile, before);

        var relativePath = relativeFile.Replace('\\', '/');
        var plan = JsonSerializer.Serialize(new
        {
            summary = "Fehlerbehebung als Vorschlag",
            edits = new[] { new { path = relativePath, before, after } },
            tests = new[] { "NWOS.Cardinal.Tests" },
            risks = Array.Empty<string>(),
        });
        var completion = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = plan } } },
        });
        using var httpClient = new HttpClient(new StubHandler(async request =>
        {
            requestReceived.TrySetResult(await request.Content!.ReadAsStringAsync());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(completion, System.Text.Encoding.UTF8, "application/json"),
            };
        }));
        var module = new CardinalCodingAssistantModule(
            new OpenAiChatClient(httpClient, "test-key", "test-model"),
            stateDirectory,
            [workspace]);

        try
        {
            await module.StartAsync(CancellationToken.None);
            var workspaceRequest = ModuleMessage.Create(
                "external.ipc",
                module.ModuleId,
                "cardinal.chat",
                """{"messages":[{"role":"user","content":"/workspace auto"}]}""",
                PermissionScope.NetworkGeneral);
            await module.HandleMessageAsync(workspaceRequest, CancellationToken.None);

            var failedMessage = ModuleMessage.Create(
                "external.ipc",
                "nwos.marc",
                "marc.developNwos",
                "{}",
                PermissionScope.NetworkGeneral);
            Assert.True(module.TryQueueRuntimeError(
                failedMessage,
                new InvalidOperationException($"Fehler OPENAI_API_KEY={secret}")));

            var reviewDirectory = Path.Combine(stateDirectory, "cardinal-code-review");
            string[] reviewFiles = [];
            for (var attempt = 0; attempt < 100; attempt++)
            {
                reviewFiles = Directory.Exists(reviewDirectory)
                    ? Directory.GetFiles(reviewDirectory, "*.json")
                    : [];
                if (reviewFiles.Length > 0)
                {
                    break;
                }

                await Task.Delay(25);
            }

            Assert.Single(reviewFiles);
            Assert.Equal(before, File.ReadAllText(sourceFile));
            var requestBody = await requestReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain(secret, requestBody, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", requestBody, StringComparison.Ordinal);
        }
        finally
        {
            await module.StopAsync(CancellationToken.None);
            if (Directory.Exists(workspace))
            {
                Directory.Delete(workspace, recursive: true);
            }

            if (Directory.Exists(stateDirectory))
            {
                Directory.Delete(stateDirectory, recursive: true);
            }
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request);
    }
}
