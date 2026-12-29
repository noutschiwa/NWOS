using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using NWOS.Core;

namespace NWOS.AutoUpdate;

internal static class Program
{
    private const string RepositoryOwner = "noutschiwa";
    private const string RepositoryName = "NWOS";
    private const string RepositoryBranch = "main";
    private const string VersionFileName = "version.txt";
    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NWOS");
    private static readonly string DataVersionPath = Path.Combine(DataDirectory, VersionFileName);
    private static readonly string AutoUpdateDisabledPath = Path.Combine(DataDirectory, "autoupdate.disabled");

    private sealed record RemoteRelease(
        NwosVersion Version,
        string Commit,
        string? InstallerUrl = null,
        string? InstallerName = null);

    public static async Task<int> Main()
    {
        try
        {
            if (File.Exists(AutoUpdateDisabledPath))
            {
                Console.WriteLine("[NWOS Update] Automatische Updates fuer lokalen Build deaktiviert.");
                return 0;
            }

            var localVersion = ReadLocalVersion();
            var release = await GetRemoteReleaseAsync();
            if (release is null)
            {
                Console.WriteLine("[NWOS Update] Versionsprüfung nicht verfügbar; NWOS startet ohne Update.");
                return 0;
            }

            if (release.Version.CompareTo(localVersion) <= 0)
            {
                Console.WriteLine($"[NWOS Update] NWOS ist aktuell ({localVersion}).");
                return 0;
            }

            Console.WriteLine(
                $"[NWOS Update] Neue Version gefunden: {release.Version} (lokal: {localVersion}). Installation wird vorbereitet.");
            return await InstallUpdateAsync(release) ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NWOS Update] Prüfung fehlgeschlagen: {ex.Message}");
            return 0;
        }
    }

    private static NwosVersion ReadLocalVersion()
    {
        foreach (var path in GetVersionCandidates())
        {
            try
            {
                if (File.Exists(path)
                    && NwosVersion.TryParse(File.ReadAllText(path), out var version)
                    && version is not null)
                {
                    return version;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return NwosVersion.Current;
    }

    private static IEnumerable<string> GetVersionCandidates()
    {
        yield return DataVersionPath;
        var installRoot = GetInstallRoot();
        if (installRoot is not null)
        {
            yield return Path.Combine(installRoot, VersionFileName);
            yield return Path.Combine(installRoot, "Application", VersionFileName);
            yield return Path.Combine(installRoot, "Ui", VersionFileName);
        }
    }

    private static string? GetInstallRoot()
    {
        var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Directory.GetParent(baseDirectory)?.FullName;
        if (string.Equals(Path.GetFileName(baseDirectory), "AutoUpdate", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(parent))
        {
            return parent;
        }

        if (string.Equals(Path.GetFileName(baseDirectory), "Application", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(parent))
        {
            return parent;
        }

        return baseDirectory;
    }

    private static async Task<RemoteRelease?> GetRemoteReleaseAsync()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NWOS-AutoUpdate/2.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        var release = await TryGetLatestReleaseAsync(client);
        if (release is not null)
        {
            return release;
        }

        var apiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/commits/{RepositoryBranch}";
        using HttpResponseMessage response = await client.GetAsync(apiUrl);
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"[NWOS Update] GitHub antwortete mit {(int)response.StatusCode}.");
            return null;
        }

        await using Stream content = await response.Content.ReadAsStreamAsync();
        using JsonDocument document = await JsonDocument.ParseAsync(content);
        var root = document.RootElement;
        var commit = root.TryGetProperty("sha", out JsonElement sha) ? sha.GetString() : null;
        if (string.IsNullOrWhiteSpace(commit))
        {
            return null;
        }

        var message = string.Empty;
        if (root.TryGetProperty("commit", out JsonElement commitElement)
            && commitElement.TryGetProperty("message", out JsonElement messageElement))
        {
            message = messageElement.GetString() ?? string.Empty;
        }

        var versionFromFile = await TryReadVersionFileAsync(client, commit);
        var versionFromCommit = NwosVersion.FindInText(message);
        var version = NwosVersion.Newest(versionFromFile, versionFromCommit);
        return version is null ? null : new RemoteRelease(version, commit);
    }

    private static async Task<RemoteRelease?> TryGetLatestReleaseAsync(HttpClient client)
    {
        var apiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases?per_page=20";
        try
        {
            using HttpResponseMessage response = await client.GetAsync(apiUrl);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using Stream content = await response.Content.ReadAsStreamAsync();
            using JsonDocument document = await JsonDocument.ParseAsync(content);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            RemoteRelease? best = null;
            foreach (JsonElement release in document.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (release.TryGetProperty("prerelease", out JsonElement prerelease) && prerelease.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                string tag = TryGetString(release, "tag_name") ?? string.Empty;
                string name = TryGetString(release, "name") ?? string.Empty;
                NwosVersion? version = NwosVersion.FindInText(tag) ?? NwosVersion.FindInText(name);
                if (version is null
                    || !release.TryGetProperty("assets", out JsonElement assets)
                    || assets.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                string? installerUrl = null;
                string? installerName = null;
                foreach (string candidate in new[] { "Setup.exe", "NWOS-Setup.exe" })
                {
                    foreach (JsonElement asset in assets.EnumerateArray())
                    {
                        string? assetName = TryGetString(asset, "name");
                        string? downloadUrl = TryGetString(asset, "browser_download_url");
                        if (!string.IsNullOrWhiteSpace(downloadUrl)
                            && string.Equals(assetName, candidate, StringComparison.OrdinalIgnoreCase))
                        {
                            installerUrl = downloadUrl;
                            installerName = candidate;
                            break;
                        }
                    }

                    if (installerUrl is not null)
                    {
                        break;
                    }
                }

                if (installerUrl is null)
                {
                    continue;
                }

                var candidateRelease = new RemoteRelease(
                    version,
                    string.IsNullOrWhiteSpace(tag) ? name : tag,
                    installerUrl,
                    installerName);
                if (best is null || candidateRelease.Version.CompareTo(best.Version) > 0)
                {
                    best = candidateRelease;
                }
            }

            return best;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static async Task<NwosVersion?> TryReadVersionFileAsync(HttpClient client, string commit)
    {
        var url = $"https://raw.githubusercontent.com/{RepositoryOwner}/{RepositoryName}/{commit}/{VersionFileName}";
        try
        {
            using var response = await client.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var text = await response.Content.ReadAsStringAsync();
            return NwosVersion.TryParse(text, out var version) ? version : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static async Task<bool> InstallUpdateAsync(RemoteRelease release)
    {
        string workingDirectory = Path.Combine(Path.GetTempPath(), "NWOS-AutoUpdate", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workingDirectory);

        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("NWOS-AutoUpdate/2.0");

            string? setup = null;
            string? installerScript = null;
            if (!string.IsNullOrWhiteSpace(release.InstallerUrl))
            {
                string assetName = Path.GetFileName(release.InstallerName ?? string.Empty);
                if (string.IsNullOrWhiteSpace(assetName)
                    || !assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = "Setup.exe";
                }

                setup = Path.Combine(workingDirectory, assetName);
                await DownloadFileAsync(client, release.InstallerUrl, setup);
            }
            else
            {
                string archivePath = Path.Combine(workingDirectory, "update.zip");
                string archiveUrl = $"https://github.com/{RepositoryOwner}/{RepositoryName}/archive/{release.Commit}.zip";
                await DownloadFileAsync(client, archiveUrl, archivePath);

                string sourceDirectory = Path.Combine(workingDirectory, "source");
                ZipFile.ExtractToDirectory(archivePath, sourceDirectory);
                var files = Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories).ToList();
                setup = files.FirstOrDefault(path =>
                    string.Equals(Path.GetFileName(path), "Setup.exe", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(path), "NWOS-Setup.exe", StringComparison.OrdinalIgnoreCase));
                installerScript = files.FirstOrDefault(path =>
                    string.Equals(Path.GetFileName(path), "Install-NWOS.ps1", StringComparison.OrdinalIgnoreCase));
                if (setup is null && installerScript is null)
                {
                    Console.WriteLine("[NWOS Update] Das Update-Archiv enthält keinen Installer.");
                    return false;
                }
            }

            var installRoot = GetInstallRoot();
            string fileName;
            string arguments;
            string workingDirectoryForInstaller;
            if (setup is not null)
            {
                fileName = setup;
                arguments = $"--install-dir \"{installRoot}\" --no-launch --without-local-ai";
                workingDirectoryForInstaller = Path.GetDirectoryName(setup)!;
            }
            else
            {
                fileName = "powershell.exe";
                arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{installerScript}\" -Quiet -NoLaunch -InstallDir \"{installRoot}\" -VersionCommit {release.Commit}";
                workingDirectoryForInstaller = Path.GetDirectoryName(installerScript!)!;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                WorkingDirectory = workingDirectoryForInstaller,
            };

            using Process? installerProcess = Process.Start(startInfo);
            if (installerProcess is null)
            {
                Console.WriteLine("[NWOS Update] Installer konnte nicht gestartet werden.");
                return false;
            }

            await installerProcess.WaitForExitAsync();
            if (installerProcess.ExitCode != 0)
            {
                Console.WriteLine($"[NWOS Update] Installer fehlgeschlagen (Exit-Code {installerProcess.ExitCode}).");
                return false;
            }

            WriteVersionFiles(release.Version, installRoot);
            try
            {
                File.WriteAllText(
                    Path.Combine(DataDirectory, "autoupdate.commit"),
                    release.Commit,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (IOException)
            {
            }

            Console.WriteLine($"[NWOS Update] Update auf {release.Version} erfolgreich installiert.");
            return true;
        }
        finally
        {
            try
            {
                Directory.Delete(workingDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Der temporäre Ordner wird beim nächsten Systemstart bereinigt.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task DownloadFileAsync(HttpClient client, string url, string targetPath)
    {
        using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"GitHub antwortete mit HTTP {(int)response.StatusCode} beim Herunterladen von {url}.");
        }

        await using Stream source = await response.Content.ReadAsStreamAsync();
        await using FileStream destination = File.Create(targetPath);
        await source.CopyToAsync(destination);
    }

    private static void WriteVersionFiles(NwosVersion version, string? installRoot)
    {
        try
        {
            var text = version + Environment.NewLine;
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(DataVersionPath, text, encoding);
            if (string.IsNullOrWhiteSpace(installRoot))
            {
                return;
            }

            File.WriteAllText(Path.Combine(installRoot, VersionFileName), text, encoding);
            var applicationDirectory = Path.Combine(installRoot, "Application");
            if (Directory.Exists(applicationDirectory))
            {
                File.WriteAllText(Path.Combine(applicationDirectory, VersionFileName), text, encoding);
            }

            var uiDirectory = Path.Combine(installRoot, "Ui");
            if (Directory.Exists(uiDirectory))
            {
                File.WriteAllText(Path.Combine(uiDirectory, VersionFileName), text, encoding);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
