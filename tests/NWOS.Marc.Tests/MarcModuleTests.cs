using System.Text.Json;
using System.Net;
using System.Text;
using NWOS.AI;
using NWOS.Contracts;
using Xunit;

namespace NWOS.Marc.Tests;

public class MarcModuleTests
{
    [Fact]
    public async Task CreateFolder_message_creates_directory_and_returns_result()
    {
        var module = new MarcModule();
        await module.StartAsync(CancellationToken.None);

        var target = Path.Combine(CreateTempDir(), "neuer-ordner");
        var message = ModuleMessage.Create(
            "nwos.cardinal", module.ModuleId, "marc.createFolder",
            JsonSerializer.Serialize(new { path = target }), PermissionScope.FileSystemWrite);

        var response = await module.HandleMessageAsync(message, CancellationToken.None);

        Assert.True(Directory.Exists(target));
        Assert.Equal("marc.createFolder.result", response!.MessageType);
    }

    [Fact]
    public async Task OrganizeFolder_message_returns_move_count()
    {
        var module = new MarcModule();
        await module.StartAsync(CancellationToken.None);

        var dir = CreateTempDir();
        File.WriteAllText(Path.Combine(dir, "bild.png"), "x");

        var message = ModuleMessage.Create(
            "nwos.cardinal", module.ModuleId, "marc.organizeFolder",
            JsonSerializer.Serialize(new { folderPath = dir }), PermissionScope.FileSystemWrite);

        var response = await module.HandleMessageAsync(message, CancellationToken.None);

        using var doc = JsonDocument.Parse(response!.PayloadJson);
        Assert.Equal(1, doc.RootElement.GetProperty("filesMoved").GetInt32());
    }

    [Fact]
    public async Task Unknown_message_type_throws()
    {
        var module = new MarcModule();
        await module.StartAsync(CancellationToken.None);

        var message = ModuleMessage.Create("nwos.cardinal", module.ModuleId, "does.not.exist", "{}", PermissionScope.None);

        await Assert.ThrowsAsync<NotSupportedException>(() => module.HandleMessageAsync(message, CancellationToken.None));
    }

    [Fact]
    public async Task Health_is_unresponsive_before_start()
    {
        var module = new MarcModule();
        var health = await module.CheckHealthAsync(CancellationToken.None);
        Assert.Equal(ModuleStatus.Unresponsive, health.Status);
    }

    [Fact]
    public async Task Chat_uses_configured_ai_client_without_running_local_actions()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"choices":[{"message":{"content":"Hallo vom Marc."}}]}""",
                Encoding.UTF8,
                "application/json"),
        }));
        var module = new MarcModule(new OpenAiChatClient(new HttpClient(handler), "test-key", "test-model"));
        await module.StartAsync(CancellationToken.None);
        var message = ModuleMessage.Create(
            "nwos.cardinal",
            module.ModuleId,
            "marc.chat",
            """{"messages":[{"role":"user","content":"Hallo"}]}""",
            PermissionScope.None);

        var response = await module.HandleMessageAsync(message, CancellationToken.None);

        using var payload = JsonDocument.Parse(response!.PayloadJson);
        Assert.Equal("Hallo vom Marc.", payload.RootElement.GetProperty("reply").GetString());
    }

    [Fact]
    public async Task Development_task_is_routed_to_cardinal_after_workspace_setup()
    {
        var messenger = new StubMessenger((message, _) =>
        {
            using var requestPayload = JsonDocument.Parse(message.PayloadJson);
            var userMessage = requestPayload.RootElement.GetProperty("messages")[0]
                .GetProperty("content").GetString();
            var reply = userMessage switch
            {
                "/workspace" => "Noch kein NWOS-Arbeitsbereich gesetzt.",
                "/workspace auto" => "Arbeitsbereich: `C:\\NWOS`.",
                "Behebe den Fehler" => "Vorschlag review-123; bitte vor Anwendung prüfen.",
                _ => throw new InvalidOperationException($"Unerwartete Cardinal-Nachricht: {userMessage}"),
            };
            var response = ModuleMessage.Create(
                "nwos.cardinal",
                message.SourceModuleId,
                "cardinal.chat.result",
                JsonSerializer.Serialize(new { reply }),
                PermissionScope.None);
            return Task.FromResult(new ModuleMessageResult(ModuleMessageOutcome.Delivered, response, null));
        });
        var module = new MarcModule(messenger: messenger);
        await module.StartAsync(CancellationToken.None);
        var request = ModuleMessage.Create(
            "external.ipc",
            module.ModuleId,
            "marc.developNwos",
            """{"task":"Behebe den Fehler"}""",
            PermissionScope.NetworkGeneral);

        var responseMessage = await module.HandleMessageAsync(request, CancellationToken.None);

        using var response = JsonDocument.Parse(responseMessage!.PayloadJson);
        Assert.True(response.RootElement.GetProperty("forwarded").GetBoolean());
        Assert.True(response.RootElement.GetProperty("requiresApproval").GetBoolean());
        Assert.Equal(3, messenger.Messages.Count);
        Assert.All(messenger.Messages, message =>
        {
            Assert.Equal("nwos.marc", message.SourceModuleId);
            Assert.Equal("nwos.cardinal", message.TargetModuleId);
            Assert.Equal("cardinal.chat", message.MessageType);
        });
        Assert.Equal("Behebe den Fehler",
            JsonDocument.Parse(messenger.Messages[^1].PayloadJson)
                .RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nwos-marc-module-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class StubMessenger(
        Func<ModuleMessage, CancellationToken, Task<ModuleMessageResult>> send) : IModuleMessenger
    {
        public List<ModuleMessage> Messages { get; } = [];

        public Task<ModuleMessageResult> SendAsync(ModuleMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return send(message, cancellationToken);
        }
    }
}
