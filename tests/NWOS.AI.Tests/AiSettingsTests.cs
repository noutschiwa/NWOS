using System.Text.Json;
using NWOS.AI;
using Xunit;

namespace NWOS.AI.Tests;

public sealed class AiSettingsTests
{
    [Fact]
    public void ResourceLimits_ReadStringValuesAndStorageFromSettingsFile()
    {
        var directory = CreateTempDir();
        try
        {
            var settings = new Dictionary<string, Dictionary<string, string>>
            {
                ["KI"] = new()
                {
                    ["GpuUsagePercent"] = "55",
                    ["CpuUsagePercent"] = "45",
                    ["MemoryLimitMb"] = "8192",
                    ["StorageLimitMb"] = "20480",
                },
            };
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                JsonSerializer.Serialize(settings));

            var limits = AiResourceLimits.FromSettingsFile(directory);

            Assert.Equal(55, limits.GpuUsagePercent);
            Assert.Equal(45, limits.CpuUsagePercent);
            Assert.Equal(8192, limits.MemoryLimitMb);
            Assert.Equal(20480, limits.StorageLimitMb);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ResourceLimits_AcceptNumericValuesAndClampOutOfRange()
    {
        var directory = CreateTempDir();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                """
                {
                  "KI": {
                    "GpuUsagePercent": 150,
                    "CpuUsagePercent": -5,
                    "MemoryLimitMb": -1,
                    "StorageLimitMb": -1
                  }
                }
                """);

            var limits = AiResourceLimits.FromSettingsFile(directory);

            Assert.Equal(100, limits.GpuUsagePercent);
            Assert.Equal(0, limits.CpuUsagePercent);
            Assert.Equal(0, limits.MemoryLimitMb);
            Assert.Equal(0, limits.StorageLimitMb);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BehaviorScript_IsAppliedOnlyToMatchingSystem()
    {
        var directory = CreateTempDir();
        try
        {
            var settings = new Dictionary<string, Dictionary<string, string>>
            {
                ["KI"] = new()
                {
                    ["BehaviorScript.alya"] = "Antworte immer mit einem kurzen Gedicht.",
                },
            };
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                JsonSerializer.Serialize(settings));

            var alyaPrompt = AiBehaviorCustomization.ApplyBehaviorScript(
                "Basis-Prompt",
                AiSystemIds.Alya,
                directory);
            var marcPrompt = AiBehaviorCustomization.ApplyBehaviorScript(
                "Basis-Prompt",
                AiSystemIds.Marc,
                directory);

            Assert.Contains("Basis-Prompt", alyaPrompt);
            Assert.Contains("Antworte immer mit einem kurzen Gedicht.", alyaPrompt);
            Assert.Contains("Sicherheitsregeln", alyaPrompt);
            Assert.Equal("Basis-Prompt", marcPrompt);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BehaviorScript_IsEmptyWhenNoSettingsFileExists()
    {
        var directory = CreateTempDir();
        try
        {
            Assert.Equal(
                string.Empty,
                AiBehaviorCustomization.GetBehaviorScript(AiSystemIds.Alice, directory));
            Assert.Equal(
                "Basis-Prompt",
                AiBehaviorCustomization.ApplyBehaviorScript("Basis-Prompt", AiSystemIds.Alice, directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SystemCatalog_ContainsAllAiSystems()
    {
        var ids = AiSystemCatalog.All.Select(system => system.Id).ToArray();

        Assert.Contains(AiSystemIds.Alya, ids);
        Assert.Contains(AiSystemIds.Marc, ids);
        Assert.Contains(AiSystemIds.Alice, ids);
        Assert.Contains(AiSystemIds.Cardinal, ids);
        Assert.Equal(AiSystemIds.Alya, AiSystemCatalog.NormalizeId("unknown"));
        Assert.Equal(AiSystemIds.Cardinal, AiSystemCatalog.NormalizeId("CARDINAL"));
    }

    [Fact]
    public void SystemCatalog_MarksAliceAndCardinalAsPermanentlyActive()
    {
        Assert.True(AiSystemActivation.IsPermanentlyActive(AiSystemIds.Alice));
        Assert.True(AiSystemActivation.IsPermanentlyActive(AiSystemIds.Cardinal));
        Assert.False(AiSystemActivation.IsPermanentlyActive(AiSystemIds.Alya));
        Assert.False(AiSystemActivation.IsPermanentlyActive(AiSystemIds.Marc));
    }

    [Fact]
    public void SystemActivation_NeverDisablesAliceOrCardinal()
    {
        var section = new Dictionary<string, string>
        {
            [AiSettingsKeys.Enabled] = "false",
            [AiSettingsKeys.SystemEnabledKey(AiSystemIds.Alice)] = "false",
            [AiSettingsKeys.SystemEnabledKey(AiSystemIds.Cardinal)] = "false",
            [AiSettingsKeys.SystemEnabledKey(AiSystemIds.Alya)] = "false",
            [AiSettingsKeys.SystemEnabledKey(AiSystemIds.Marc)] = "false",
        };

        Assert.True(AiSystemActivation.IsEnabled(section, AiSystemIds.Alice));
        Assert.True(AiSystemActivation.IsEnabled(section, AiSystemIds.Cardinal));
        Assert.False(AiSystemActivation.IsEnabled(section, AiSystemIds.Alya));
        Assert.False(AiSystemActivation.IsEnabled(section, AiSystemIds.Marc));
    }

    [Fact]
    public void SystemActivation_UsesPerSystemFlagAndLegacyGlobalFallback()
    {
        var legacyDisabled = new Dictionary<string, string>
        {
            [AiSettingsKeys.Enabled] = "false",
        };

        Assert.True(AiSystemActivation.IsEnabled(legacyDisabled, AiSystemIds.Alice));
        Assert.True(AiSystemActivation.IsEnabled(legacyDisabled, AiSystemIds.Cardinal));
        Assert.False(AiSystemActivation.IsEnabled(legacyDisabled, AiSystemIds.Alya));
        Assert.False(AiSystemActivation.IsEnabled(legacyDisabled, AiSystemIds.Marc));

        var perSystem = new Dictionary<string, string>
        {
            [AiSettingsKeys.Enabled] = "false",
            [AiSettingsKeys.SystemEnabledKey(AiSystemIds.Alya)] = "true",
            [AiSettingsKeys.SystemEnabledKey(AiSystemIds.Marc)] = "false",
        };

        Assert.True(AiSystemActivation.IsEnabled(perSystem, AiSystemIds.Alya));
        Assert.False(AiSystemActivation.IsEnabled(perSystem, AiSystemIds.Marc));
        Assert.True(AiSystemActivation.IsEnabled(perSystem, AiSystemIds.Alice));
        Assert.True(AiSystemActivation.IsEnabled(perSystem, AiSystemIds.Cardinal));
        Assert.True(AiSystemActivation.IsEnabled(null, AiSystemIds.Alya));
    }

    private static string CreateTempDir()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "nwos-ai-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
