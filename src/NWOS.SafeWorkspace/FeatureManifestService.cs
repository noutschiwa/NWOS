using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NWOS.SafeWorkspace;

public sealed class FeatureManifestService
{
    private static readonly string[] RequiredSourceEntries =
    {
        "NWOS.sln",
        Path.Combine("NWOS-KISysteme", "NWOS.Cardinal", "NWOS.Cardinal.csproj"),
        Path.Combine("src", "NWOS.Host", "NWOS.Host.csproj"),
    };

    private static readonly Regex ProjectReferenceRegex = new(
        @"<ProjectReference\s+[^>]*Include\s*=\s*""(?<path>[^""]+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SolutionProjectRegex = new(
        @"Project\(""[^""]*""\)\s*=\s*""[^""]*""\s*,\s*""(?<path>[^""]+\.csproj)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly SafeWorkspaceOptions _options;
    private readonly SafeWorkspacePaths _paths;
    private readonly SafeWorkspaceAudit _audit;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ManifestSigningService _signing;

    public FeatureManifestService(
        SafeWorkspaceOptions options,
        SafeWorkspacePaths paths,
        SafeWorkspaceAudit audit,
        Func<DateTimeOffset> clock)
    {
        _options = options;
        _paths = paths;
        _audit = audit;
        _clock = clock;
        _signing = new ManifestSigningService(options, paths, audit, clock);
    }

    public ManifestSigningService Signing => _signing;

    public string ManifestPath(string featureId) =>
        Path.Combine(_paths.FeaturesDirectory, SafeWorkspaceStorage.SanitizeFileName(featureId), "manifest.json");

    public string VerificationPath(string featureId) =>
        Path.Combine(_paths.FeaturesDirectory, SafeWorkspaceStorage.SanitizeFileName(featureId), "manifest-verification.json");

    public FeatureManifest? ReadManifest(string featureId) =>
        SafeWorkspaceStorage.ReadJson<FeatureManifest>(ManifestPath(featureId));

    public FeatureManifest CreateManifest(
        FeatureRecord feature,
        string workspace,
        IReadOnlyList<string> changedFiles)
    {
        var manifest = new FeatureManifest
        {
            FeatureId = feature.Id,
            FeatureVersion = feature.FeatureVersion,
            CreatedAt = _clock(),
            TargetNwosVersion = feature.TargetNwosVersion,
            SourceNwosVersion = SafeWorkspaceManager.ReadVersion(feature.SourceRoot),
            BuildConfiguration = "Debug / dotnet build NWOS.sln --nologo -v minimal; dotnet test NWOS.sln --nologo -v minimal --no-build",
            BuildPassed = feature.BuildPassed == true,
            TestsPassed = feature.TestsPassed == true,
            SecurityPassed = feature.SecurityPassed == true,
            CompatibilityPassed = feature.CompatibilityPassed == true,
            Tests = feature.Tests.Select(CloneTestStep).ToList(),
        };

        foreach (var relative in changedFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!SafeWorkspaceStorage.IsSafeRelativePath(relative))
            {
                continue;
            }

            var target = SafeWorkspaceStorage.ResolveUnderRoot(workspace, relative);
            var entry = new ManifestFileEntry
            {
                RelativePath = SafeWorkspaceStorage.NormalizeRelativePath(relative),
            };
            if (File.Exists(target) && !SafeWorkspaceStorage.IsReparsePoint(target))
            {
                var bytes = File.ReadAllBytes(target);
                entry.Length = bytes.LongLength;
                entry.Sha256 = SafeWorkspaceStorage.ComputeHash(bytes);
                entry.Required = true;
                entry.Kind = "changed";
            }
            else
            {
                // Bewusst als Löschung markiert; es werden keine leeren Platzhalter erzeugt.
                entry.Required = false;
                entry.Kind = "deleted";
            }

            manifest.Files.Add(entry);
        }

        foreach (var relative in RequiredSourceEntries)
        {
            var target = Path.Combine(workspace, relative);
            var dependency = new ManifestDependency
            {
                Name = Path.GetFileName(relative),
                RelativePath = SafeWorkspaceStorage.NormalizeRelativePath(relative),
                Required = true,
            };
            if (File.Exists(target) && !SafeWorkspaceStorage.IsReparsePoint(target))
            {
                var bytes = File.ReadAllBytes(target);
                dependency.Length = bytes.LongLength;
                dependency.Sha256 = SafeWorkspaceStorage.ComputeHash(bytes);
            }

            manifest.Dependencies.Add(dependency);
        }

        var components = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NWOS.Cardinal",
            "NWOS.Host",
        };
        foreach (var relative in changedFiles)
        {
            if (relative.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                var name = Path.GetFileNameWithoutExtension(relative);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    components.Add(name);
                }
            }
        }

        manifest.RequiredComponents = components.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

        // Signatur-Metadaten und kanonische Signatur über den kontrollierten
        // DPAPI-geschützten Signaturdienst (Schlüssel niemals im Workspace).
        var keyInfo = _signing.GetKeyInfo();
        manifest.SignatureVersion = 2;
        manifest.SignatureAlgorithm = "HMAC-SHA256";
        manifest.KeyId = keyInfo.ActiveKeyId;
        manifest.KeyProtection = keyInfo.Protection;
        manifest.ManifestHash = _signing.SignInternal(ComputeCanonicalV2(manifest));

        var directory = Path.Combine(_paths.FeaturesDirectory, SafeWorkspaceStorage.SanitizeFileName(feature.Id));
        Directory.CreateDirectory(Path.Combine(directory, "manifests"));
        SafeWorkspaceStorage.WriteJson(ManifestPath(feature.Id), manifest);
        SafeWorkspaceStorage.WriteJson(
            Path.Combine(
                directory,
                "manifests",
                $"manifest-{SafeWorkspaceStorage.SanitizeFileName(feature.FeatureVersion)}.json"),
            manifest);
        _audit.Write(
            "manifest.create",
            feature.Id,
            $"Version {feature.FeatureVersion}, {manifest.Files.Count} Dateien, KeyId {manifest.KeyId}, " +
            $"Signatur {manifest.ManifestHash[..Math.Min(16, manifest.ManifestHash.Length)]}");
        return manifest;
    }

    public ManifestVerificationResult VerifyManifest(
        FeatureRecord feature,
        string workspace,
        IReadOnlyList<string>? currentChangedFiles = null)
    {
        var result = new ManifestVerificationResult
        {
            VerifiedAt = _clock(),
        };

        var manifest = ReadManifest(feature.Id);
        if (manifest is null)
        {
            result.Problems.Add("Manifest fehlt oder ist nicht lesbar.");
            result.MissingFiles.Add(ManifestPath(feature.Id));
            return FinishVerification(feature, result);
        }

        result.ManifestHash = manifest.ManifestHash;
        result.SignatureAlgorithm = string.IsNullOrWhiteSpace(manifest.SignatureAlgorithm)
            ? "HMAC-SHA256"
            : manifest.SignatureAlgorithm;
        result.KeyId = manifest.KeyId;
        result.KeyProtection = manifest.KeyProtection;

        var isLegacySignature = manifest.SignatureVersion < 2;
        var canonicalPayload = isLegacySignature
            ? ComputeLegacyCanonical(manifest)
            : ComputeCanonicalV2(manifest);
        var signatureCheck = _signing.VerifyCanonical(
            canonicalPayload,
            manifest.ManifestHash,
            manifest.KeyId,
            manifest.SignatureVersion);
        result.AuthenticityVerified = signatureCheck.Verified;
        result.KeyId = signatureCheck.KeyId;
        result.KeyProtection = string.IsNullOrWhiteSpace(signatureCheck.Protection)
            ? manifest.KeyProtection
            : signatureCheck.Protection;
        result.SignatureTrust = signatureCheck.TrustLevel;
        if (!signatureCheck.Verified)
        {
            result.Problems.Add(
                "Manifest-Signatur ungültig: " + (signatureCheck.Error ?? "Manifest wurde nach der Erstellung verändert."));
            result.TrustNotes.Add(
                "Ohne gültige Signatur sind weder Authentizität noch Integrität des Manifests nachgewiesen.");
        }
        else
        {
            if (isLegacySignature)
            {
                result.TrustNotes.Add(
                    "Legacy-Manifest (Schema v1) mit migriertem lokalem Schlüssel verifiziert. " +
                    "Die Signatur belegt Integrität/Authentizität gegenüber dem lokalen Schlüssel, keine extern vertrauenswürdige Herkunft.");
            }
            else if (string.Equals(signatureCheck.Protection, "DPAPI-CurrentUser", StringComparison.OrdinalIgnoreCase))
            {
                result.TrustNotes.Add(
                    $"Lokale HMAC-SHA256-Signatur mit DPAPI-geschütztem Schlüssel '{signatureCheck.KeyId}' (aktueller Windows-Benutzerkontext). " +
                    "Sie belegt Integrität und Authentizität gegenüber diesem lokalen Schlüssel, aber ohne externe Vertrauensquelle keine vertrauenswürdige Herkunft.");
            }
            else
            {
                result.TrustNotes.Add(
                    $"Lokale HMAC-SHA256-Signatur mit Schlüssel '{signatureCheck.KeyId}' (Schutz: {signatureCheck.Protection}). " +
                    "Kein DPAPI-Schutz auf dieser Plattform; keine extern vertrauenswürdige Herkunft nachgewiesen.");
            }

            var external = _signing.ExternalTrustVerifier;
            if (external is not null)
            {
                try
                {
                    if (external.Verify(canonicalPayload, manifest.ManifestHash, signatureCheck.KeyId, out var details))
                    {
                        result.TrustedOriginVerified = true;
                        result.SignatureTrust = "external-verified";
                        result.TrustNotes.Add("Externe Vertrauensquelle bestätigt die Herkunft: " + details);
                    }
                    else
                    {
                        result.TrustedOriginVerified = false;
                        result.Problems.Add(
                            "Externe Vertrauensprüfung fehlgeschlagen: " +
                            (string.IsNullOrWhiteSpace(details) ? "Signatur nicht bestätigt." : details));
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    result.TrustedOriginVerified = false;
                    result.Problems.Add("Externe Vertrauensprüfung nicht ausführbar: " + ex.Message);
                }
            }
            else
            {
                result.TrustNotes.Add(
                    "Vertrauenswürdige externe Herkunft nicht nachgewiesen (keine externe Signatur-/Verifikationsquelle konfiguriert).");
            }
        }

        if (!string.Equals(manifest.FeatureId, feature.Id, StringComparison.OrdinalIgnoreCase))
        {
            result.Problems.Add("Manifest gehört zu einer anderen Feature-ID.");
            result.StaleReferences.Add("Feature-ID: " + manifest.FeatureId);
        }

        if (!string.Equals(manifest.FeatureVersion, feature.FeatureVersion, StringComparison.OrdinalIgnoreCase))
        {
            result.Problems.Add(
                $"Manifest ist veraltet: Feature-Version {feature.FeatureVersion}, Manifest-Version {manifest.FeatureVersion}.");
            result.StaleReferences.Add("Feature-Version: " + manifest.FeatureVersion);
        }

        if (!manifest.BuildPassed)
        {
            result.Problems.Add("Build ist im Manifest als nicht bestanden/unvollständig markiert.");
        }

        if (!manifest.TestsPassed)
        {
            result.Problems.Add("Tests sind im Manifest als nicht bestanden markiert.");
        }

        if (!manifest.SecurityPassed)
        {
            result.Problems.Add("Sicherheitsprüfung ist im Manifest als nicht bestanden markiert.");
        }

        if (!manifest.CompatibilityPassed)
        {
            result.Problems.Add("Kompatibilitätsprüfung ist im Manifest als nicht bestanden markiert.");
        }

        var buildStep = manifest.Tests.FirstOrDefault(step =>
            string.Equals(step.Name, "Build", StringComparison.OrdinalIgnoreCase));
        var testStep = manifest.Tests.FirstOrDefault(step =>
            string.Equals(step.Name, "Tests", StringComparison.OrdinalIgnoreCase));
        if (buildStep is null || !buildStep.Passed)
        {
            result.Problems.Add("Build-Testbericht fehlt oder ist fehlgeschlagen.");
        }

        if (testStep is null || !testStep.Passed)
        {
            result.Problems.Add("Testbericht fehlt oder ist fehlgeschlagen.");
        }

        var currentVersion = SafeWorkspaceManager.ReadVersion(feature.SourceRoot);
        if (!string.IsNullOrWhiteSpace(manifest.SourceNwosVersion)
            && !string.IsNullOrWhiteSpace(currentVersion)
            && !string.Equals(manifest.SourceNwosVersion, currentVersion, StringComparison.OrdinalIgnoreCase))
        {
            result.Problems.Add(
                $"Manifest-Quellversion {manifest.SourceNwosVersion} passt nicht zur aktuellen Version {currentVersion}.");
            result.StaleReferences.Add("Quellversion: " + manifest.SourceNwosVersion);
        }

        if (!string.IsNullOrWhiteSpace(manifest.TargetNwosVersion)
            && manifest.TargetNwosVersion != "entwicklungsstand"
            && !string.IsNullOrWhiteSpace(currentVersion)
            && !string.Equals(manifest.TargetNwosVersion, currentVersion, StringComparison.OrdinalIgnoreCase))
        {
            result.Problems.Add(
                $"Zielversion {manifest.TargetNwosVersion} ist nicht mit der aktuellen NWOS-Version {currentVersion} kompatibel.");
        }

        if (manifest.Files.Count == 0)
        {
            result.Problems.Add("Manifest enthält keine Dateien und ist kein gültiger Build-Nachweis.");
        }

        var manifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Files)
        {
            if (!SafeWorkspaceStorage.IsSafeRelativePath(entry.RelativePath))
            {
                result.Problems.Add("Ungültiger Pfad im Manifest: " + entry.RelativePath);
                continue;
            }

            var relative = SafeWorkspaceStorage.NormalizeRelativePath(entry.RelativePath);
            manifestPaths.Add(relative);
            string target;
            try
            {
                target = SafeWorkspaceStorage.ResolveUnderRoot(workspace, relative);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
            {
                result.Problems.Add("Unsicherer Pfad im Manifest: " + relative);
                continue;
            }

            if (string.Equals(entry.Kind, "deleted", StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(target))
                {
                    result.Problems.Add($"Als gelöscht markierte Datei ist noch vorhanden: {relative}");
                    result.StaleReferences.Add(relative);
                }

                continue;
            }

            if (!File.Exists(target))
            {
                result.MissingFiles.Add(relative);
                result.Problems.Add($"Erwartete Datei fehlt: {relative}");
                continue;
            }

            if (SafeWorkspaceStorage.IsReparsePoint(target))
            {
                result.Problems.Add($"Reparse-Point im Build-Ergebnis: {relative}");
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Problems.Add($"Datei nicht lesbar: {relative} ({ex.Message})");
                continue;
            }

            if (bytes.LongLength != entry.Length
                || !string.Equals(SafeWorkspaceStorage.ComputeHash(bytes), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                result.ChangedFiles.Add(relative);
                result.Problems.Add($"Datei weicht vom Manifest-Hash ab: {relative}");
            }
        }

        foreach (var required in RequiredSourceEntries)
        {
            var normalized = SafeWorkspaceStorage.NormalizeRelativePath(required);
            if (!File.Exists(Path.Combine(workspace, required)))
            {
                if (!result.MissingDependencies.Contains(normalized))
                {
                    result.MissingDependencies.Add(normalized);
                }

                result.Problems.Add($"Erforderliche Projektdatei fehlt: {normalized}");
            }
        }

        foreach (var dependency in manifest.Dependencies)
        {
            if (!SafeWorkspaceStorage.IsSafeRelativePath(dependency.RelativePath))
            {
                result.Problems.Add("Ungültiger Abhängigkeitspfad im Manifest: " + dependency.RelativePath);
                continue;
            }

            var relative = SafeWorkspaceStorage.NormalizeRelativePath(dependency.RelativePath);
            var target = SafeWorkspaceStorage.ResolveUnderRoot(workspace, relative);
            if (!File.Exists(target))
            {
                if (dependency.Required)
                {
                    if (!result.MissingDependencies.Contains(relative))
                    {
                        result.MissingDependencies.Add(relative);
                    }

                    result.Problems.Add($"Erforderliche Abhängigkeit fehlt: {relative}");
                }

                continue;
            }

            if (!string.IsNullOrWhiteSpace(dependency.Sha256))
            {
                var actual = SafeWorkspaceStorage.ComputeFileHash(target);
                if (!string.Equals(actual, dependency.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    result.ChangedFiles.Add(relative);
                    result.Problems.Add($"Abhängigkeit weicht vom Manifest-Hash ab: {relative}");
                }
            }
        }

        var projectFiles = EnumerateProjectFiles(workspace);
        foreach (var component in manifest.RequiredComponents)
        {
            var exists = projectFiles.Any(file =>
                string.Equals(Path.GetFileNameWithoutExtension(file), component, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                result.Problems.Add($"Referenzierte Komponente fehlt: {component}");
            }
        }

        foreach (var entry in manifest.Files)
        {
            if (string.Equals(entry.Kind, "deleted", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var extension = Path.GetExtension(entry.RelativePath);
            if (!extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".sln", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var file = SafeWorkspaceStorage.ResolveUnderRoot(workspace, entry.RelativePath);
            if (!File.Exists(file))
            {
                continue;
            }

            var content = File.ReadAllText(file);
            if (extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Match match in ProjectReferenceRegex.Matches(content))
                {
                    var include = match.Groups["path"].Value.Replace('\\', Path.DirectorySeparatorChar);
                    if (Path.IsPathRooted(include))
                    {
                        result.StaleReferences.Add(include);
                        result.Problems.Add($"Absolute Projekt-Referenz abgelehnt: {entry.RelativePath} -> {include}");
                        continue;
                    }

                    var referenced = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, include));
                    if (!File.Exists(referenced))
                    {
                        result.StaleReferences.Add(include);
                        result.Problems.Add($"Veraltete Projekt-Referenz in {entry.RelativePath}: {include}");
                    }
                }
            }
            else
            {
                foreach (Match match in SolutionProjectRegex.Matches(content))
                {
                    var include = match.Groups["path"].Value.Replace('\\', Path.DirectorySeparatorChar);
                    var referenced = Path.GetFullPath(Path.Combine(workspace, include));
                    if (!File.Exists(referenced))
                    {
                        result.StaleReferences.Add(include);
                        result.Problems.Add($"Veraltete Solution-Referenz: {include}");
                    }
                }
            }
        }

        if (currentChangedFiles is not null)
        {
            foreach (var changed in currentChangedFiles)
            {
                var normalized = SafeWorkspaceStorage.NormalizeRelativePath(changed);
                if (!manifestPaths.Contains(normalized))
                {
                    result.StaleReferences.Add(normalized);
                    result.Problems.Add("Änderung ist nicht im Manifest enthalten: " + normalized);
                }
            }
        }

        return FinishVerification(feature, result, signatureCheck.Verified);
    }

    private ManifestVerificationResult FinishVerification(
        FeatureRecord feature,
        ManifestVerificationResult result,
        bool? signatureVerified = null)
    {
        result.Passed = result.Problems.Count == 0;
        result.IntegrityVerified = result.Passed
            && (signatureVerified ?? result.AuthenticityVerified)
            && result.MissingFiles.Count == 0
            && result.ChangedFiles.Count == 0
            && result.MissingDependencies.Count == 0
            && result.StaleReferences.Count == 0;
        result.AuthenticityVerified = result.AuthenticityVerified
            && (signatureVerified ?? result.AuthenticityVerified);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(VerificationPath(feature.Id))!);
            SafeWorkspaceStorage.WriteJson(VerificationPath(feature.Id), result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        if (result.Passed)
        {
            _audit.Write("manifest.verify", feature.Id, result.Summary);
        }
        else
        {
            _audit.WriteCritical("manifest.verify.failed", feature.Id, result.Summary);
        }

        return result;
    }

    private static byte[] ComputeCanonicalV2(FeatureManifest manifest)
    {
        var canonical = new ManifestCanonicalV2
        {
            FeatureId = manifest.FeatureId,
            FeatureVersion = manifest.FeatureVersion,
            CreatedAt = manifest.CreatedAt,
            TargetNwosVersion = manifest.TargetNwosVersion,
            SourceNwosVersion = manifest.SourceNwosVersion,
            BuildConfiguration = manifest.BuildConfiguration,
            BuildPassed = manifest.BuildPassed,
            TestsPassed = manifest.TestsPassed,
            SecurityPassed = manifest.SecurityPassed,
            CompatibilityPassed = manifest.CompatibilityPassed,
            Files = manifest.Files,
            Dependencies = manifest.Dependencies,
            RequiredComponents = manifest.RequiredComponents,
            Tests = manifest.Tests,
            SignatureVersion = 2,
            SignatureAlgorithm = string.IsNullOrWhiteSpace(manifest.SignatureAlgorithm)
                ? "HMAC-SHA256"
                : manifest.SignatureAlgorithm,
            KeyId = manifest.KeyId,
            KeyProtection = manifest.KeyProtection,
            ManifestHash = string.Empty,
        };
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, SafeWorkspaceJson.CompactOptions));
    }

    private static byte[] ComputeLegacyCanonical(FeatureManifest manifest)
    {
        // Exakte Abbildung des früheren FeatureManifest-Formats (ohne neue Signaturfelder),
        // damit bereits signierte Altmanifeste nach der Migration weiter prüfbar bleiben.
        var legacy = new LegacyManifestCanonical
        {
            FeatureId = manifest.FeatureId,
            FeatureVersion = manifest.FeatureVersion,
            CreatedAt = manifest.CreatedAt,
            TargetNwosVersion = manifest.TargetNwosVersion,
            SourceNwosVersion = manifest.SourceNwosVersion,
            BuildConfiguration = manifest.BuildConfiguration,
            BuildPassed = manifest.BuildPassed,
            TestsPassed = manifest.TestsPassed,
            SecurityPassed = manifest.SecurityPassed,
            CompatibilityPassed = manifest.CompatibilityPassed,
            Files = manifest.Files,
            Dependencies = manifest.Dependencies,
            RequiredComponents = manifest.RequiredComponents,
            Tests = manifest.Tests,
            ManifestHash = string.Empty,
        };
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(legacy, SafeWorkspaceJson.CompactOptions));
    }

    private sealed class ManifestCanonicalV2
    {
        public string FeatureId { get; set; } = string.Empty;
        public string FeatureVersion { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; }
        public string TargetNwosVersion { get; set; } = string.Empty;
        public string SourceNwosVersion { get; set; } = string.Empty;
        public string BuildConfiguration { get; set; } = string.Empty;
        public bool BuildPassed { get; set; }
        public bool TestsPassed { get; set; }
        public bool SecurityPassed { get; set; }
        public bool CompatibilityPassed { get; set; }
        public List<ManifestFileEntry> Files { get; set; } = new();
        public List<ManifestDependency> Dependencies { get; set; } = new();
        public List<string> RequiredComponents { get; set; } = new();
        public List<TestStepResult> Tests { get; set; } = new();
        public int SignatureVersion { get; set; }
        public string SignatureAlgorithm { get; set; } = string.Empty;
        public string KeyId { get; set; } = string.Empty;
        public string KeyProtection { get; set; } = string.Empty;
        public string ManifestHash { get; set; } = string.Empty;
    }

    private sealed class LegacyManifestCanonical
    {
        public string FeatureId { get; set; } = string.Empty;
        public string FeatureVersion { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; }
        public string TargetNwosVersion { get; set; } = string.Empty;
        public string SourceNwosVersion { get; set; } = string.Empty;
        public string BuildConfiguration { get; set; } = string.Empty;
        public bool BuildPassed { get; set; }
        public bool TestsPassed { get; set; }
        public bool SecurityPassed { get; set; }
        public bool CompatibilityPassed { get; set; }
        public List<ManifestFileEntry> Files { get; set; } = new();
        public List<ManifestDependency> Dependencies { get; set; } = new();
        public List<string> RequiredComponents { get; set; } = new();
        public List<TestStepResult> Tests { get; set; } = new();
        public string ManifestHash { get; set; } = string.Empty;
    }

    private static IEnumerable<string> EnumerateProjectFiles(string workspace)
    {
        if (!Directory.Exists(workspace))
        {
            yield break;
        }

        var pending = new Stack<string>();
        pending.Push(workspace);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            IEnumerable<string> files;
            IEnumerable<string> children;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.csproj").ToArray();
                children = Directory.EnumerateDirectories(directory).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (name is "bin" or "obj" or ".git" or "node_modules" or ".nwos-safe")
                {
                    continue;
                }

                if (SafeWorkspaceStorage.IsReparsePoint(child))
                {
                    continue;
                }

                pending.Push(child);
            }
        }
    }

    private static TestStepResult CloneTestStep(TestStepResult step) =>
        new()
        {
            Name = step.Name,
            Passed = step.Passed,
            ExitCode = step.ExitCode,
            Summary = step.Summary,
            Output = step.Output,
            DurationMilliseconds = step.DurationMilliseconds,
            ExecutedAt = step.ExecutedAt,
        };
}
