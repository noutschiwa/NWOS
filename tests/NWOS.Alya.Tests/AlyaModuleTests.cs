using System.Net;
using System.Text;
using System.Text.Json;
using NWOS.AI;
using NWOS.Contracts;
using NWOS.Settings;
using Xunit;

namespace NWOS.Alya.Tests;

public class AlyaModuleTests
{
    private static AlyaModule CreateSut(out SettingsStore settings)
    {
        var dir = Path.Combine(Path.GetTempPath(), "nwos-alya-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        settings = new SettingsStore(dir);
        return new AlyaModule(settings, messenger: null);
    }

    [Fact]
    public async Task Greet_returns_nonempty_text()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);

        var message = ModuleMessage.Create("nwos.cardinal", module.ModuleId, "alya.greet", "{}", PermissionScope.None);
        var response = await module.HandleMessageAsync(message, CancellationToken.None);

        using var doc = JsonDocument.Parse(response!.PayloadJson);
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("text").GetString()));
    }

    [Fact]
    public async Task SetTone_then_getTone_roundtrips_and_persists_via_settings()
    {
        var module = CreateSut(out var settings);
        await module.StartAsync(CancellationToken.None);

        var setMessage = ModuleMessage.Create(
            "nwos.cardinal", module.ModuleId, "alya.setTone",
            JsonSerializer.Serialize(new { tone = "Freundlich" }), PermissionScope.None);
        await module.HandleMessageAsync(setMessage, CancellationToken.None);

        var getMessage = ModuleMessage.Create("nwos.cardinal", module.ModuleId, "alya.getTone", "{}", PermissionScope.None);
        var response = await module.HandleMessageAsync(getMessage, CancellationToken.None);

        using var doc = JsonDocument.Parse(response!.PayloadJson);
        Assert.Equal("Freundlich", doc.RootElement.GetProperty("tone").GetString());
        Assert.Equal("Freundlich", settings.GetValue(module.ModuleId, "tone", "?"));
    }

    [Fact]
    public async Task SetTone_with_invalid_value_throws_instead_of_silently_defaulting()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);

        var message = ModuleMessage.Create(
            "nwos.cardinal", module.ModuleId, "alya.setTone",
            JsonSerializer.Serialize(new { tone = "Wütend" }), PermissionScope.None);

        await Assert.ThrowsAsync<ArgumentException>(() => module.HandleMessageAsync(message, CancellationToken.None));
    }

    [Fact]
    public async Task StatusReport_message_returns_a_report_even_without_messenger()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);

        var message = ModuleMessage.Create("nwos.cardinal", module.ModuleId, "alya.statusReport", "{}", PermissionScope.None);
        var response = await module.HandleMessageAsync(message, CancellationToken.None);

        using var doc = JsonDocument.Parse(response!.PayloadJson);
        Assert.True(doc.RootElement.GetProperty("entries").GetArrayLength() > 0);
    }

    [Fact]
    public async Task Chat_status_returns_module_readiness()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);

        var message = ModuleMessage.Create("nwos.cardinal", module.ModuleId, "chat.status", "{}", PermissionScope.None);
        var response = await module.HandleMessageAsync(message, CancellationToken.None);

        using var doc = JsonDocument.Parse(response!.PayloadJson);
        Assert.Equal("ready", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(module.ModuleId, doc.RootElement.GetProperty("moduleId").GetString());
        Assert.Equal("chat.status.result", response.MessageType);
    }

    [Fact]
    public async Task Chat_status_explains_when_local_model_is_missing()
    {
        using var httpClient = new HttpClient(new EmptyModelsHandler());
        var chatClient = new OpenAiChatClient(
            httpClient,
            string.Empty,
            "llama3.2",
            local: true,
            "http://127.0.0.1:11434/v1/chat/completions");
        var directory = Path.Combine(Path.GetTempPath(), "nwos-alya-tests-" + Guid.NewGuid().ToString("N"));
        var module = new AlyaModule(new SettingsStore(directory), chatClient: chatClient);

        await module.StartAsync(CancellationToken.None);
        var message = ModuleMessage.Create("nwos.cardinal", module.ModuleId, "chat.status", "{}", PermissionScope.None);
        var response = await module.HandleMessageAsync(message, CancellationToken.None);

        using var document = JsonDocument.Parse(response!.PayloadJson);
        Assert.Contains(
            "ollama pull llama3.2",
            document.RootElement.GetProperty("localAiMessage").GetString());
    }

    [Fact]
    public async Task Unknown_message_type_throws()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);

        var message = ModuleMessage.Create("nwos.cardinal", module.ModuleId, "does.not.exist", "{}", PermissionScope.None);

        await Assert.ThrowsAsync<NotSupportedException>(() => module.HandleMessageAsync(message, CancellationToken.None));
    }

    private sealed class EmptyModelsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"models":[]}""",
                    Encoding.UTF8,
                    "application/json"),
            });
    }
}
