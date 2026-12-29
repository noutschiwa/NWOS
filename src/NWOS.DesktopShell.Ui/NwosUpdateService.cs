using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NWOS.Core;

namespace NWOS.DesktopShell.Ui;

internal sealed record NwosUpdateCheck(
    NwosVersion LocalVersion,
    NwosVersion RemoteVersion,
    string RemoteCommit,
    string RemoteCommitTitle,
    bool IsNewer,
    string? ReleaseTag = null,
    string? InstallerAssetUrl = null,
    string? InstallerAssetName = null);

internal static class NwosUpdateService
{
    private const string RepositoryOwner = "noutschiwa";
    private const string RepositoryName = "NWOS";
    private const string RepositoryBranch = "main";
    private const string VersionFileName = "version.txt";
    private const string UpdateSourceFileName = "update-source.txt";
    private const string UpdateSourceRepositoryFileName = "update-source-repo.txt";
    private const string UpdateResultFileName = "update-result.txt";

    private static readonly HttpClient Http = CreateHttpClient();

    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NWOS");

    public static string DataVersionPath => Path.Combine(DataDirectory, VersionFileName);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(15),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NWOS-Update/2.0");
        return client;
    }

    public static NwosVersion ReadLocalVersion()
    {
        foreach (var path in GetVersionWriteTargets())
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                if (NwosVersion.TryParse(File.ReadAllText(path), out var version) && version is not null)
                {
                    return version;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var fallback = NwosVersion.Current;
        TryWriteVersionFiles(fallback);
        return fallback;
    }

    public static void EnsureLocalVersionFiles()
    {
        var version = ReadLocalVersion();
        TryWriteVersionFiles(version);
        RenameFoldersToVersion(version);
    }

    public static void WriteVersionFiles(NwosVersion version)
    {
        var text = version + Environment.NewLine;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        foreach (var path in GetVersionWriteTargets())
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, text, encoding);
        }
    }

    public static event Action<NwosVersion>? VersionUpdated;

    /// <summary>
    /// Wendet eine neue Version an: schreibt die Versiondateien, benennt die
    /// Ordner nach der neuen Version und informiert die UI über VersionUpdated.
    /// </summary>
    public static void ApplyVersionUpdate(NwosVersion version)
    {
        WriteVersionFiles(version);
        RenameFoldersToVersion(version);
        VersionUpdated?.Invoke(version);
    }

    private static void TryWriteVersionFiles(NwosVersion version)
    {
        try
        {
            WriteVersionFiles(version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static IEnumerable<string> GetVersionWriteTargets()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>();

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var fullPath = Path.GetFullPath(path);
            if (seen.Add(fullPath))
            {
                paths.Add(fullPath);
            }
        }

        Add(DataVersionPath);
        var installDirectory = ResolveInstallDirectory();
        if (installDirectory is not null)
        {
            Add(Path.Combine(installDirectory, VersionFileName));
            Add(Path.Combine(installDirectory, "Application", VersionFileName));
            Add(Path.Combine(installDirectory, "Ui", VersionFileName));
        }

        Add(Path.Combine(AppContext.BaseDirectory, VersionFileName));
        var sourceRepositoryDirectory = ResolveSourceRepositoryDirectory();
        if (!string.IsNullOrWhiteSpace(sourceRepositoryDirectory))
        {
            Add(Path.Combine(sourceRepositoryDirectory, VersionFileName));
        }
        return paths;
    }

    private static string? ResolveInstallDirectory()
    {
        var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(Path.GetFileName(baseDirectory), "Application", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Directory.GetParent(baseDirectory)?.FullName;
            if (!string.IsNullOrWhiteSpace(parent))
            {
                return parent;
            }
        }

        var current = new DirectoryInfo(baseDirectory);
        for (var depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "nwos-full-desktop.install.json"))
                || File.Exists(Path.Combine(current.FullName, "Start-NWOS.bat"))
                || File.Exists(Path.Combine(current.FullName, "Cardinal", "NWOS.Bootstrap.Windows.exe")))
            {
                return current.FullName;
            }
        }

        return null;
    }

    private static void RenameFoldersToVersion(NwosVersion version)
    {
        var newFolderName = $"NWOS {version}";
        foreach (var folder in new[] { ResolveInstallDirectory(), ResolveSourceRepositoryDirectory() })
        {
            RenameFolderToVersion(folder, newFolderName);
        }
    }

    private static void RenameFolderToVersion(string? folder, string newFolderName)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        try
        {
            if (string.Equals(Path.GetFileName(folder), newFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var parent = Path.GetDirectoryName(folder);
            if (string.IsNullOrWhiteSpace(parent))
            {
                return;
            }

            var newPath = Path.Combine(parent, newFolderName);
            if (Directory.Exists(newPath))
            {
                return;
            }

            Directory.Move(folder, newPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string? ResolveSourceRepositoryDirectory()
    {
        try
        {
            var pathFile = Path.Combine(DataDirectory, UpdateSourceRepositoryFileName);
            if (File.Exists(pathFile))
            {
                var value = File.ReadAllText(pathFile).Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(value) && Directory.Exists(value))
                {
                    return value;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        var current = new DirectoryInfo(Path.GetFullPath(AppContext.BaseDirectory));
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "version.txt"))
                || Directory.Exists(Path.Combine(current.FullName, ".git")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return null;
    }

    public static async Task<NwosUpdateCheck> CheckForUpdateAsync(
        NwosVersion localVersion,
        CancellationToken cancellationToken = default)
    {
        var releaseCheck = await TryGetLatestReleaseAsync(localVersion, cancellationToken);
        if (releaseCheck is not null)
        {
            return releaseCheck;
        }

        var apiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/commits/{RepositoryBranch}";
        using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"GitHub antwortete mit HTTP {(int)response.StatusCode}. Bitte Internetverbindung und Repository prüfen.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var commit = root.TryGetProperty("sha", out var shaElement) ? shaElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(commit))
        {
            throw new InvalidOperationException("GitHub lieferte keine Commit-ID für die aktuelle Version.");
        }

        var commitTitle = string.Empty;
        var message = string.Empty;
        if (root.TryGetProperty("commit", out var commitElement)
            && commitElement.TryGetProperty("message", out var messageElement))
        {
            message = messageElement.GetString() ?? string.Empty;
            commitTitle = message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim() ?? string.Empty;
        }

        var remoteFromCommit = NwosVersion.FindInText(message);
        var remoteFromFile = await TryReadRemoteVersionFileAsync(commit, cancellationToken);
        var remoteVersion = NwosVersion.Newest(remoteFromFile, remoteFromCommit);
        if (remoteVersion is null)
        {
            throw new InvalidOperationException(
                "Auf GitHub wurde keine gültige NWOS-Versionsnummer (z. B. VPT3 3.5.1.2) gefunden.");
        }

        return new NwosUpdateCheck(
            localVersion,
            remoteVersion,
            commit,
            commitTitle,
            remoteVersion.CompareTo(localVersion) > 0);
    }

    private static async Task<NwosUpdateCheck?> TryGetLatestReleaseAsync(
        NwosVersion localVersion,
        CancellationToken cancellationToken)
    {
        var apiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases?per_page=20";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            NwosUpdateCheck? best = null;
            foreach (var release in document.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draftElement) && draftElement.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (release.TryGetProperty("prerelease", out var prereleaseElement) && prereleaseElement.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                var tag = TryGetString(release, "tag_name") ?? string.Empty;
                var name = TryGetString(release, "name") ?? string.Empty;
                var version = NwosVersion.FindInText(tag) ?? NwosVersion.FindInText(name);
                if (version is null
                    || !release.TryGetProperty("assets", out var assetsElement)
                    || assetsElement.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                string? assetUrl = null;
                string? assetName = null;
                foreach (var candidate in new[] { "Setup.exe", "NWOS-Setup.exe" })
                {
                    foreach (var asset in assetsElement.EnumerateArray())
                    {
                        var assetFileName = TryGetString(asset, "name");
                        var downloadUrl = TryGetString(asset, "browser_download_url");
                        if (!string.IsNullOrWhiteSpace(downloadUrl)
                            && string.Equals(assetFileName, candidate, StringComparison.OrdinalIgnoreCase))
                        {
                            assetUrl = downloadUrl;
                            assetName = candidate;
                            break;
                        }
                    }

                    if (assetUrl is not null)
                    {
                        break;
                    }
                }

                if (assetUrl is null)
                {
                    continue;
                }

                var candidateCheck = new NwosUpdateCheck(
                    localVersion,
                    version,
                    string.IsNullOrWhiteSpace(tag) ? name : tag,
                    string.IsNullOrWhiteSpace(name) ? tag : name,
                    version.CompareTo(localVersion) > 0,
                    tag,
                    assetUrl,
                    assetName);
                if (best is null || candidateCheck.RemoteVersion.CompareTo(best.RemoteVersion) > 0)
                {
                    best = candidateCheck;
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
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static async Task<NwosVersion?> TryReadRemoteVersionFileAsync(
        string commit,
        CancellationToken cancellationToken)
    {
        var url = $"https://raw.githubusercontent.com/{RepositoryOwner}/{RepositoryName}/{commit}/{VersionFileName}";
        try
        {
            using var response = await Http.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            return NwosVersion.TryParse(content, out var version) ? version : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public static async Task<string> PrepareUpdateAsync(
        NwosUpdateCheck check,
        CancellationToken cancellationToken = default)
    {
        var installDirectory = ResolveInstallDirectory()
            ?? throw new InvalidOperationException(
                "Der lokale NWOS-Installationsordner konnte nicht ermittelt werden.");
        Directory.CreateDirectory(installDirectory);

        var workDirectory = Path.Combine(Path.GetTempPath(), "NWOS-Update", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);

        try
        {
            var targetVersion = check.IsNewer ? check.RemoteVersion : check.LocalVersion;
            var installer = await ResolveInstallerAsync(check, workDirectory, cancellationToken);
            var scriptPath = Path.Combine(workDirectory, "apply-update.ps1");
            var script = BuildApplyScript(
                targetVersion,
                installer.Kind,
                installer.Path,
                installer.Commit,
                installDirectory,
                workDirectory);
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return scriptPath;
        }
        catch
        {
            try
            {
                Directory.Delete(workDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            throw;
        }
    }

    private sealed record InstallerSelection(string Kind, string Path, string? Commit);

    private static async Task<InstallerSelection> ResolveInstallerAsync(
        NwosUpdateCheck check,
        string workDirectory,
        CancellationToken cancellationToken)
    {
        if (check.IsNewer)
        {
            if (!string.IsNullOrWhiteSpace(check.InstallerAssetUrl))
            {
                var releaseInstaller = await DownloadReleaseAssetAsync(
                    check.InstallerAssetUrl,
                    check.InstallerAssetName,
                    workDirectory,
                    cancellationToken);
                return new InstallerSelection("setup", releaseInstaller, check.ReleaseTag);
            }

            var sourceDirectory = await DownloadAndExtractArchiveAsync(
                check.RemoteCommit,
                workDirectory,
                cancellationToken);
            return FindInstallerInDirectory(sourceDirectory, check.RemoteCommit)
                ?? throw new InvalidOperationException(
                    "Das GitHub-Update-Archiv enthält weder Setup.exe noch NWOS-Setup.exe oder Install-NWOS.ps1.");
        }

        var localSetup = FindLocalSetupPath();
        if (localSetup is not null)
        {
            return new InstallerSelection("setup", localSetup, null);
        }

        var localInstallerScript = FindLocalSourceInstaller();
        if (localInstallerScript is not null)
        {
            return new InstallerSelection("legacy", localInstallerScript, null);
        }

        if (check.RemoteVersion.CompareTo(check.LocalVersion) == 0
            && !string.IsNullOrWhiteSpace(check.InstallerAssetUrl))
        {
            var releaseInstaller = await DownloadReleaseAssetAsync(
                check.InstallerAssetUrl,
                check.InstallerAssetName,
                workDirectory,
                cancellationToken);
            return new InstallerSelection("setup", releaseInstaller, check.ReleaseTag);
        }

        // Fallback, falls kein lokaler Installer mehr vorhanden ist: gleiche Version
        // erneut von GitHub beziehen und installieren; die Versionsnummer bleibt gleich.
        var fallbackSource = await DownloadAndExtractArchiveAsync(
            check.RemoteCommit,
            workDirectory,
            cancellationToken);
        return FindInstallerInDirectory(fallbackSource, check.RemoteCommit)
            ?? throw new InvalidOperationException(
                "Es wurde kein lokaler NWOS-Installer gefunden und das GitHub-Archiv enthält keinen Installer.");
    }

    private static async Task<string> DownloadReleaseAssetAsync(
        string assetUrl,
        string? assetName,
        string workDirectory,
        CancellationToken cancellationToken)
    {
        var safeName = Path.GetFileName(assetName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(safeName)
            || !safeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            safeName = "Setup.exe";
        }

        var releaseDirectory = Path.Combine(workDirectory, "release");
        Directory.CreateDirectory(releaseDirectory);
        var targetPath = Path.Combine(releaseDirectory, safeName);
        using var response = await Http.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Das GitHub-Release-Asset konnte nicht heruntergeladen werden (HTTP {(int)response.StatusCode}).");
        }

        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var destination = File.Create(targetPath))
        {
            await source.CopyToAsync(destination, cancellationToken);
        }

        return targetPath;
    }

    private static string? FindLocalSetupPath()
    {
        var candidates = new List<string>();

        void AddCandidate(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                candidates.Add(path);
            }
        }

        try
        {
            var updateSourcePath = Path.Combine(DataDirectory, UpdateSourceFileName);
            if (File.Exists(updateSourcePath))
            {
                AddCandidate(File.ReadAllText(updateSourcePath).Trim().Trim('"'));
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        var installDirectory = ResolveInstallDirectory();
        if (installDirectory is not null)
        {
            AddCandidate(Path.Combine(installDirectory, "Setup.exe"));
            AddCandidate(Path.Combine(installDirectory, "Application", "Setup.exe"));
        }

        try
        {
            var repositoryPathFile = Path.Combine(DataDirectory, UpdateSourceRepositoryFileName);
            if (File.Exists(repositoryPathFile))
            {
                var repositoryDirectory = File.ReadAllText(repositoryPathFile).Trim().Trim('"');
                AddCandidate(Path.Combine(repositoryDirectory, "Setup.exe"));
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        var localVersion = ReadLocalVersion();
        AddCandidate($@"C:\NWOS {localVersion}\NWOS {localVersion}\Setup.exe");
        AddCandidate($@"C:\NWOS {localVersion}\Setup.exe");

        var current = new DirectoryInfo(Path.GetFullPath(AppContext.BaseDirectory));
        for (var depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
        {
            if (!string.Equals(Path.GetFileName(current.FullName), "Application", StringComparison.OrdinalIgnoreCase))
            {
                AddCandidate(Path.Combine(current.FullName, "Setup.exe"));
            }
        }

        return candidates
            .Select(path =>
            {
                try
                {
                    return Path.GetFullPath(path.Trim().Trim('"'));
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return null;
                }
            })
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));
    }

    private static string? FindLocalSourceInstaller()
    {
        try
        {
            var repositoryPathFile = Path.Combine(DataDirectory, UpdateSourceRepositoryFileName);
            if (!File.Exists(repositoryPathFile))
            {
                return null;
            }

            var repositoryDirectory = File.ReadAllText(repositoryPathFile).Trim().Trim('"');
            var installer = Path.Combine(repositoryDirectory, "Install-NWOS.ps1");
            return File.Exists(installer) ? installer : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<string> DownloadAndExtractArchiveAsync(
        string commit,
        string workDirectory,
        CancellationToken cancellationToken)
    {
        var archivePath = Path.Combine(workDirectory, "update.zip");
        var archiveUrl = $"https://github.com/{RepositoryOwner}/{RepositoryName}/archive/{commit}.zip";
        using var response = await Http.GetAsync(archiveUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Das GitHub-Update konnte nicht heruntergeladen werden (HTTP {(int)response.StatusCode}).");
        }

        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var destination = File.Create(archivePath))
        {
            await source.CopyToAsync(destination, cancellationToken);
        }

        var sourceDirectory = Path.Combine(workDirectory, "source");
        ZipFile.ExtractToDirectory(archivePath, sourceDirectory);
        return sourceDirectory;
    }

    private static InstallerSelection? FindInstallerInDirectory(string directory, string commit)
    {
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToList();

        var setup = files.FirstOrDefault(path =>
            string.Equals(Path.GetFileName(path), "Setup.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(path), "NWOS-Setup.exe", StringComparison.OrdinalIgnoreCase));
        if (setup is not null)
        {
            return new InstallerSelection("setup", setup, commit);
        }

        var installerScript = files.FirstOrDefault(path =>
            string.Equals(Path.GetFileName(path), "Install-NWOS.ps1", StringComparison.OrdinalIgnoreCase));
        return installerScript is null ? null : new InstallerSelection("legacy", installerScript, commit);
    }

    private static string BuildApplyScript(
        NwosVersion targetVersion,
        string installerKind,
        string installerPath,
        string? commit,
        string installDirectory,
        string workDirectory)
    {
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

        return $$"""
            $ErrorActionPreference = 'Stop'
            $installDir = {{Quote(installDirectory)}}
            $installerKind = {{Quote(installerKind)}}
            $installerPath = {{Quote(installerPath)}}
            $commit = {{Quote(commit ?? string.Empty)}}
            $targetVersion = {{Quote(targetVersion.ToString())}}
            $workDirectory = {{Quote(workDirectory)}}
            $logDirectory = Join-Path $env:LOCALAPPDATA 'NWOS'
            New-Item -ItemType Directory -Force -Path $logDirectory | Out-Null
            $logPath = Join-Path $logDirectory 'update.log'
            $resultPath = Join-Path $logDirectory '{{UpdateResultFileName}}'

            function Write-UpdateLog([string]$message) {
                try {
                    Add-Content -LiteralPath $logPath -Value ('[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $message) -Encoding UTF8
                } catch { }
            }

            function Start-NwosAfterUpdate {
                $launcher = Join-Path $installDir 'Start-NWOS.bat'
                if (Test-Path -LiteralPath $launcher) {
                    Start-Process -FilePath 'cmd.exe' -ArgumentList @('/c', ('"' + $launcher + '"')) -WorkingDirectory $installDir -WindowStyle Minimized
                    return $true
                }
                return $false
            }

            $exitCode = 1
            try {
                Start-Sleep -Milliseconds 1500
                Write-UpdateLog ("Starte Update auf {0} ({1})." -f $targetVersion, $installerKind)
                $root = [IO.Path]::GetFullPath($installDir).TrimEnd('\') + '\'
                Get-CimInstance Win32_Process | Where-Object {
                    $_.ExecutablePath -and
                    $_.ExecutablePath.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -and
                    $_.Name -in @('NWOS.Bootstrap.Windows.exe', 'NWOS.DesktopShell.Ui.exe', 'NWOS.AutoUpdate.exe')
                } | ForEach-Object {
                    try { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } catch { }
                }
                Start-Sleep -Milliseconds 700

                if ($installerKind -eq 'setup') {
                    $arguments = '--install-dir "' + $installDir + '" --no-launch --without-local-ai'
                    Write-UpdateLog ("Starte Setup: {0} {1}" -f $installerPath, $arguments)
                    $process = Start-Process -FilePath $installerPath -ArgumentList $arguments -WorkingDirectory (Split-Path -Parent $installerPath) -WindowStyle Hidden -PassThru -Wait
                    $exitCode = $process.ExitCode
                } elseif ($installerKind -eq 'legacy') {
                    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $installerPath + '" -Quiet -NoLaunch -InstallDir "' + $installDir + '"'
                    if (-not [string]::IsNullOrWhiteSpace($commit)) {
                        $arguments += ' -VersionCommit ' + $commit
                    }
                    Write-UpdateLog ("Starte Quell-Installer: {0}" -f $installerPath)
                    $process = Start-Process -FilePath 'powershell.exe' -ArgumentList $arguments -WorkingDirectory (Split-Path -Parent $installerPath) -WindowStyle Hidden -PassThru -Wait
                    $exitCode = $process.ExitCode
                } else {
                    throw "Unbekannter Installer-Typ: $installerKind"
                }

                if ($exitCode -ne 0) {
                    throw "Installer beendete sich mit Exit-Code $exitCode."
                }

                $versionText = $targetVersion + [Environment]::NewLine
                $encoding = New-Object System.Text.UTF8Encoding($false)
                [IO.File]::WriteAllText((Join-Path $installDir 'version.txt'), $versionText, $encoding)
                $applicationDir = Join-Path $installDir 'Application'
                if (Test-Path -LiteralPath $applicationDir) {
                    [IO.File]::WriteAllText((Join-Path $applicationDir 'version.txt'), $versionText, $encoding)
                }
                $uiDir = Join-Path $installDir 'Ui'
                if (Test-Path -LiteralPath $uiDir) {
                    [IO.File]::WriteAllText((Join-Path $uiDir 'version.txt'), $versionText, $encoding)
                }
                [IO.File]::WriteAllText((Join-Path $logDirectory 'version.txt'), $versionText, $encoding)
                if (Test-Path -LiteralPath $resultPath) {
                    Remove-Item -LiteralPath $resultPath -Force
                }
                Write-UpdateLog ("Update auf {0} erfolgreich abgeschlossen." -f $targetVersion)
            } catch {
                $message = $_.Exception.Message
                Write-UpdateLog ("FEHLER: " + $message)
                try {
                    [IO.File]::WriteAllText($resultPath, ("Update auf {0} fehlgeschlagen: {1}" -f $targetVersion, $message), (New-Object System.Text.UTF8Encoding($false)))
                } catch { }
                $exitCode = 1
            } finally {
                try {
                    $sourceDir = Join-Path $workDirectory 'source'
                    if (Test-Path -LiteralPath $sourceDir) {
                        Remove-Item -LiteralPath $sourceDir -Recurse -Force -ErrorAction SilentlyContinue
                    }
                    $archiveFile = Join-Path $workDirectory 'update.zip'
                    if (Test-Path -LiteralPath $archiveFile) {
                        Remove-Item -LiteralPath $archiveFile -Force -ErrorAction SilentlyContinue
                    }
                    $releaseDir = Join-Path $workDirectory 'release'
                    if (Test-Path -LiteralPath $releaseDir) {
                        Remove-Item -LiteralPath $releaseDir -Recurse -Force -ErrorAction SilentlyContinue
                    }
                } catch { }
                if ($exitCode -ne 0) {
                    Write-UpdateLog 'Versuche NWOS nach fehlgeschlagenem Update neu zu starten.'
                }
                try { [void](Start-NwosAfterUpdate) } catch {
                    Write-UpdateLog ("Neustart fehlgeschlagen: " + $_.Exception.Message)
                }
            }
            """;
    }

    public static void StartApplyScript(string scriptPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? Path.GetTempPath(),
        };
        using var process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("Der Update-Prozess konnte nicht gestartet werden.");
        }
    }

    public static string? ConsumePendingErrorMessage()
    {
        try
        {
            var resultPath = Path.Combine(DataDirectory, UpdateResultFileName);
            if (!File.Exists(resultPath))
            {
                return null;
            }

            var message = File.ReadAllText(resultPath).Trim();
            File.Delete(resultPath);
            return string.IsNullOrWhiteSpace(message) ? null : message;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
