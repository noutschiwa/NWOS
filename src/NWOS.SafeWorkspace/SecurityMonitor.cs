namespace NWOS.SafeWorkspace;

public sealed class SafeWorkspaceSecurityMonitor
{
    private readonly SafeWorkspaceOptions _options;
    private readonly SafeWorkspacePaths _paths;
    private readonly SafeWorkspaceAudit _audit;
    private readonly SandboxPermissionManager _permissions;
    private readonly ResourceGuard _resourceGuard;
    private readonly FeatureManifestService _manifests;

    public SafeWorkspaceSecurityMonitor(
        SafeWorkspaceOptions options,
        SafeWorkspacePaths paths,
        SafeWorkspaceAudit audit,
        SandboxPermissionManager permissions,
        ResourceGuard resourceGuard,
        FeatureManifestService manifests)
    {
        _options = options;
        _paths = paths;
        _audit = audit;
        _permissions = permissions;
        _resourceGuard = resourceGuard;
        _manifests = manifests;
    }

    public SecuritySupervisionReport EvaluatePublication(
        FeatureRecord feature,
        string workspace,
        IReadOnlyList<string>? changedFiles = null)
    {
        var report = Inspect("publish", feature, workspace, changedFiles);
        if (feature.Status is FeatureStatus.Rejected or FeatureStatus.Failed)
        {
            report.Problems.Add($"Feature-Status '{feature.Status}' erlaubt keine Veröffentlichung.");
        }

        FinalizeReport(report);
        return report;
    }

    public SecuritySupervisionReport EvaluateIntegration(
        FeatureRecord feature,
        string workspace,
        string sourceRoot,
        IReadOnlyList<string>? changedFiles = null)
    {
        var report = Inspect("integrate", feature, workspace, changedFiles);
        if (feature.AcceptedAt is null && feature.Status != FeatureStatus.Accepted)
        {
            report.Problems.Add("Feature wurde in der Testumgebung noch nicht akzeptiert.");
        }

        if (feature.Status is FeatureStatus.Rejected or FeatureStatus.Integrated)
        {
            report.Problems.Add($"Feature-Status '{feature.Status}' erlaubt keine Integration.");
        }

        if (!SafeWorkspaceOptions.IsSourceRoot(sourceRoot))
        {
            report.Problems.Add("Integrationsziel ist kein gültiger NWOS-Quellworkspace.");
        }

        var grantProbe = _permissions.CreateIntegrationGrant(
            "security-probe",
            sourceRoot,
            (changedFiles ?? Array.Empty<string>()).Append("version.txt"));
        var writeProbe = Path.Combine(sourceRoot, "version.txt");
        if (!grantProbe.Allows(writeProbe))
        {
            report.Problems.Add("Integrationsfreigabe deckt version.txt nicht ab.");
        }

        FinalizeReport(report);
        return report;
    }

    public SecuritySupervisionReport Inspect(
        string scope,
        FeatureRecord feature,
        string workspace,
        IReadOnlyList<string>? changedFiles = null)
    {
        var report = new SecuritySupervisionReport
        {
            Scope = scope,
            FeatureId = feature.Id,
            EvaluatedAt = DateTimeOffset.UtcNow,
        };

        var sandboxProblems = new List<string>();
        var isolation = _permissions.DescribeIsolation();
        if (!isolation.PolicyEnforcementActive)
        {
            sandboxProblems.Add("Sandbox-Policy ist nicht aktiv.");
        }

        var workspaceProbe = Path.Combine(workspace, ".nwos-sandbox-probe");
        if (!_permissions.EvaluateFileWrite(workspaceProbe, workspace).Allowed)
        {
            sandboxProblems.Add("Schreiben im eigenen Workspace ist nicht erlaubt.");
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var protectedProbe = Path.Combine(
            string.IsNullOrWhiteSpace(windows) ? Path.GetTempPath() : windows,
            "nwos-sandbox-probe-" + Guid.NewGuid().ToString("N"));
        if (_permissions.EvaluateFileWrite(protectedProbe, workspace).Allowed)
        {
            sandboxProblems.Add("Geschützter Systempfad ist nicht gesperrt.");
        }

        if (_permissions.EvaluateRegistryWrite(@"HKLM\Software\NWOS\SecurityProbe").Allowed)
        {
            sandboxProblems.Add("Registry-Schreibzugriff außerhalb der Sandbox ist nicht gesperrt.");
        }

        if (!_options.AllowNetworkAccess && _permissions.EvaluateNetwork("https://example.invalid").Allowed)
        {
            sandboxProblems.Add("Netzwerkzugriff ist trotz Sperre erlaubt.");
        }

        report.Checks.Add(new SecurityCheckResult
        {
            Name = "Sandbox-Integrität",
            Passed = sandboxProblems.Count == 0,
            Details = sandboxProblems.Count == 0
                ? $"Modus {isolation.Mode}; JobObjects={isolation.WindowsJobObjectsAvailable}; Container={isolation.ContainerOrVmActive}."
                : string.Join("; ", sandboxProblems),
        });
        report.Problems.AddRange(sandboxProblems);

        var permissionProblems = new List<string>();
        if (!_permissions.EvaluateRegistryWrite(SandboxPermissionManager.SandboxRegistryPrefix + @"\Probe").Allowed)
        {
            permissionProblems.Add("Sandbox-Registrybereich ist nicht erlaubt.");
        }

        var grant = _permissions.CreateIntegrationGrant(
            "permission-probe",
            feature.SourceRoot,
            (changedFiles ?? Array.Empty<string>()).Append("version.txt"));
        var allowedTarget = Path.Combine(feature.SourceRoot, "version.txt");
        if (!grant.Allows(allowedTarget))
        {
            permissionProblems.Add("Integrations-Grant erlaubt freigegebene Zieldatei nicht.");
        }

        var unrelatedTarget = Path.Combine(feature.SourceRoot, "unrelated-" + Guid.NewGuid().ToString("N") + ".cs");
        if (grant.Allows(unrelatedTarget))
        {
            permissionProblems.Add("Integrations-Grant erlaubt nicht freigegebene Datei.");
        }

        var workspaceWrite = _permissions.EvaluateFileWrite(workspaceProbe, workspace);
        if (!workspaceWrite.Allowed || workspaceWrite.Policy != "workspace-write")
        {
            permissionProblems.Add("Workspace-Schreibpolicy greift nicht.");
        }

        report.Checks.Add(new SecurityCheckResult
        {
            Name = "Berechtigungsverwaltung",
            Passed = permissionProblems.Count == 0,
            Details = permissionProblems.Count == 0
                ? "Lesen/Schreiben im Workspace erlaubt; produktive Pfade, sensible Daten, Registry außerhalb der Sandbox und Netzwerk gesperrt."
                : string.Join("; ", permissionProblems),
        });
        report.Problems.AddRange(permissionProblems);

        var resourceProblems = new List<string>();
        var snapshot = _resourceGuard.GetSnapshot(workspace);
        if (snapshot.ActiveProcesses > snapshot.MaxActiveProcesses)
        {
            resourceProblems.Add("Maximale aktive Prozesse überschritten.");
        }

        if (snapshot.WorkspaceBytes > snapshot.WorkspaceLimitBytes)
        {
            resourceProblems.Add("Workspace-Größenlimit überschritten.");
        }

        if (snapshot.DiskBytes > snapshot.DiskLimitBytes)
        {
            resourceProblems.Add("Disk-Limit überschritten.");
        }

        if (snapshot.AuditLogBytes > snapshot.MaxLogBytes + 64 * 1024)
        {
            resourceProblems.Add("Loggröße überschreitet das konfigurierte Limit.");
        }

        if (snapshot.RetryCounts.Values.Any(count => count > snapshot.RetryLimit))
        {
            resourceProblems.Add("Retry-Limit wurde überschritten.");
        }

        try
        {
            _resourceGuard.EnforceWorkspaceLimits(workspace);
        }
        catch (ResourceGuardLimitExceededException ex)
        {
            resourceProblems.Add(ex.Message);
        }

        report.Checks.Add(new SecurityCheckResult
        {
            Name = "Resource Guard",
            Passed = resourceProblems.Count == 0,
            Details = resourceProblems.Count == 0
                ? $"Prozesse {snapshot.ActiveProcesses}/{snapshot.MaxActiveProcesses}; Workspace {snapshot.WorkspaceBytes}/{snapshot.WorkspaceLimitBytes} Bytes; Disk {snapshot.DiskBytes}/{snapshot.DiskLimitBytes} Bytes; Retries max {snapshot.RetryLimit}."
                : string.Join("; ", resourceProblems),
        });
        report.Problems.AddRange(resourceProblems);

        var manifestProblems = new List<string>();
        var manifest = _manifests.VerifyManifest(feature, workspace, changedFiles);
        if (!manifest.Passed)
        {
            manifestProblems.AddRange(manifest.Problems);
        }

        report.Checks.Add(new SecurityCheckResult
        {
            Name = "Manifest- und Build-Verifikation",
            Passed = manifest.Passed,
            Details = manifest.Passed
                ? $"Signiertes Manifest {manifest.ManifestHash[..Math.Min(16, manifest.ManifestHash.Length)]} verifiziert."
                : manifest.Summary,
        });
        report.Problems.AddRange(manifestProblems);

        var qualityProblems = new List<string>();
        if (!feature.AllQualityChecksPassed)
        {
            qualityProblems.Add(
                $"Qualitätsprüfungen unvollständig: Build={feature.BuildPassed}, Tests={feature.TestsPassed}, Sicherheit={feature.SecurityPassed}, Kompatibilität={feature.CompatibilityPassed}, Manifest={feature.ManifestPassed}.");
        }

        report.Checks.Add(new SecurityCheckResult
        {
            Name = "Qualitäts- und Integrationsfreigaben",
            Passed = qualityProblems.Count == 0,
            Details = qualityProblems.Count == 0
                ? "Build, Tests, Sicherheitsprüfung, Kompatibilitätsprüfung und Manifest sind bestanden."
                : string.Join("; ", qualityProblems),
        });
        report.Problems.AddRange(qualityProblems);

        return report;
    }

    public SecuritySupervisionReport EnsurePublicationAllowed(
        FeatureRecord feature,
        string workspace,
        IReadOnlyList<string>? changedFiles = null)
    {
        var report = EvaluatePublication(feature, workspace, changedFiles);
        if (!report.Allowed)
        {
            _audit.WriteCritical("security.publish.blocked", feature.Id, report.Summary);
        }

        return report;
    }

    private void FinalizeReport(SecuritySupervisionReport report)
    {
        report.Allowed = report.Problems.Count == 0;
        try
        {
            Directory.CreateDirectory(_paths.SandboxDirectory);
            SafeWorkspaceStorage.WriteJson(
                Path.Combine(
                    _paths.SandboxDirectory,
                    $"security-{report.Scope}-{SafeWorkspaceStorage.SanitizeFileName(report.FeatureId)}.json"),
                report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        _audit.Write(
            "security.supervision",
            $"{report.Scope}:{report.FeatureId}",
            report.Summary,
            report.Allowed);
    }
}
