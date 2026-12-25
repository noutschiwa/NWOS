using System.Text.Json;
using NWOS.Cardinal;
using NWOS.Contracts;
using NWOS.SafeWorkspace;
using Xunit;

namespace NWOS.Cardinal.Tests;

public sealed class CardinalSafeWorkspaceTests
{
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ProcessRunResult(0, "ok", string.Empty, false, TimeSpan.FromMilliseconds(5)));
    }

    [Fact]
    public async Task Safe_workspace_chat_commands_drive_isolated_feature_cycle()
    {
        var source = Path.Combine(Path.GetTempPath(), "nwos-cardinal-safe-src-" + Guid.NewGuid().ToString("N"));
        var state = Path.Combine(Path.GetTempPath(), "nwos-cardinal-safe-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(source, "NWOS-KISysteme", "NWOS.Cardinal"));
        Directory.CreateDirectory(Path.Combine(source, "src", "NWOS.Host"));
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(source, "NWOS.sln"), "solution");
        File.WriteAllText(Path.Combine(source, "NWOS-KISysteme", "NWOS.Cardinal", "NWOS.Cardinal.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(source, "src", "NWOS.Host", "NWOS.Host.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(source, "version.txt"), "NWOS VPT4.0T" + Environment.NewLine);
        File.WriteAllText(Path.Combine(source, "Sample.cs"), "public class Sample { public int Value => 1; }");

        var dataRoot = state;
        var options = new SafeWorkspaceOptions { DataRoot = dataRoot };
        options.KeyStoreDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "KeyStore"));
        var manager = new SafeWorkspaceManager(options, new FakeProcessRunner());
        // Initialisiere den Signaturschlüsselspeicher, damit die Manifestverifikation funktioniert.
        _ = manager.Manifests.Signing.GetKeyInfo();
        var module = new CardinalCodingAssistantModule(
            stateDirectory: state,
            workspaceSearchRoots: Array.Empty<string>(),
            safeWorkspace: manager);

        try
        {
            await module.StartAsync(CancellationToken.None);
            Assert.Contains("Arbeitsbereich gespeichert", await SendAsync(module, $"/workspace \"{source}\""));
            Assert.Contains("SAFE WORKSPACE STATUS", await SendAsync(module, "/safe"));

            var created = await SendAsync(module, "/safe feature new Testfunktion | Beschreibung");
            Assert.Contains("Isoliertes Feature erstellt", created);
            var feature = manager.ListFeatures().Single();
            Assert.Equal("Testfunktion", feature.Title);
            Assert.True(Directory.Exists(feature.WorkspacePath));
            Assert.DoesNotContain("Isoliertes Feature erstellt", File.ReadAllText(Path.Combine(source, "Sample.cs")));

            Assert.Contains("nicht veröffentlicht", await SendAsync(module, $"/safe publish {feature.Id}"));

            await File.WriteAllTextAsync(
                Path.Combine(feature.WorkspacePath, "Sample.cs"),
                "public class Sample { public int Value => 42; }");
            var testResult = await SendAsync(module, $"/safe test {feature.Id}");
            Assert.Contains(testResult, "bestanden", StringComparison.OrdinalIgnoreCase);

            var published = await SendAsync(module, $"/safe publish {feature.Id}");
            Assert.Contains($"[[SAFE-TEST:{feature.Id}|1.0.0|Testfunktion]]", published);
            Assert.Contains("Feature im Safe Workspace testen", published);

            Assert.Contains("akzeptiert", await SendAsync(module, $"/safe accept {feature.Id}"));
            Assert.Contains("Fehlerbericht", await SendAsync(module, $"/safe feedback {feature.Id} Fehler im Test | Ja"));
            Assert.Single(manager.ListFeedback(feature.Id));

            Assert.Contains("nur mit ausdrücklicher Freigabe", await SendAsync(module, $"/safe integrate {feature.Id}"));
            Assert.Equal("NWOS VPT4.0T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());

            var integrated = await SendAsync(module, $"/safe integrate {feature.Id} BESTAETIGEN");
            Assert.Contains("integriert", integrated);
            Assert.Equal("NWOS VPT4.0.1T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());
            Assert.Contains("42", File.ReadAllText(Path.Combine(source, "Sample.cs")));
            Assert.Equal(FeatureStatus.Integrated, manager.GetFeature(feature.Id)!.Status);
        }
        finally
        {
            await module.StopAsync(CancellationToken.None);
            if (Directory.Exists(source))
            {
                Directory.Delete(source, recursive: true);
            }

            if (Directory.Exists(state))
            {
                Directory.Delete(state, recursive: true);
            }
        }
    }

    private static async Task<string> SendAsync(CardinalCodingAssistantModule module, string command)
    {
        var message = ModuleMessage.Create(
            "external.ipc",
            module.ModuleId,
            "cardinal.chat",
            JsonSerializer.Serialize(new
            {
                messages = new[] { new { role = "user", content = command } },
            }),
            PermissionScope.None);
        var response = await module.HandleMessageAsync(message, CancellationToken.None);
        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response!.PayloadJson);
        return document.RootElement.GetProperty("reply").GetString() ?? string.Empty;
    }
}
