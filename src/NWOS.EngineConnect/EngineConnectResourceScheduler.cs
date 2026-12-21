namespace NWOS.EngineConnect;

public sealed class EngineConnectResourceScheduler
{
    public EngineConnectAssignment? ChooseTarget(
        EngineConnectTask task,
        EngineConnectResourceSnapshot localResources,
        IEnumerable<EngineConnectDevice> devices,
        EngineConnectSettings settings,
        string localDeviceId,
        string localDeviceName)
    {
        var localLimit = settings.Resources.For(task.RequiredResource);
        var localAvailable = GetAvailableUnits(localResources, task.RequiredResource);
        var localScore = localAvailable * (localLimit.MaxSharePercent / 100.0);
        var candidates = new List<Candidate>
        {
            new(localDeviceId, string.IsNullOrWhiteSpace(localDeviceName) ? Environment.MachineName : localDeviceName,
                true, localScore, localAvailable, GetTotalUnits(localResources, task.RequiredResource)),
        };

        if (settings.ShareCompute
            && settings.ResourcePolicy != ResourceDistributionPolicy.LocalOnly)
        {
            foreach (var device in devices)
            {
                if (device.AuthorizationState != DeviceAuthorizationState.Authorized
                    || !device.IsOnline
                    || !device.Capabilities.Compute
                    || !Supports(device.Capabilities, task.RequiredResource))
                {
                    continue;
                }

                var available = GetAvailableUnits(device.Resources, task.RequiredResource);
                if (available <= 0)
                {
                    continue;
                }

                candidates.Add(new Candidate(
                    device.Id,
                    device.Name,
                    false,
                    available,
                    available,
                    GetTotalUnits(device.Resources, task.RequiredResource)));
            }
        }

        Candidate? best;
        string reason;
        if (settings.ResourcePolicy == ResourceDistributionPolicy.LocalOnly
            || !settings.ShareCompute
            || candidates.Count == 1)
        {
            best = candidates[0];
            reason = settings.ResourcePolicy == ResourceDistributionPolicy.LocalOnly
                ? "Nur lokale Verarbeitung konfiguriert"
                : !settings.ShareCompute
                    ? "Rechenleistung teilen ist deaktiviert"
                    : "Kein verbundenes Gerät für diese Ressource verfügbar";
        }
        else if (settings.ResourcePolicy == ResourceDistributionPolicy.Balanced)
        {
            best = candidates
                .OrderByDescending(candidate => candidate.Score / Math.Max(1.0, candidate.TotalUnits))
                .ThenByDescending(candidate => candidate.IsLocal)
                .First();
            reason = "Ausgeglichen: höchster freier Anteil der Gesamtkapazität";
        }
        else
        {
            best = candidates
                .OrderByDescending(candidate => candidate.Score)
                .ThenByDescending(candidate => candidate.IsLocal)
                .First();
            reason = "Dynamisch: höchste freie Kapazität";
        }

        if (best.Score <= 0 && !best.IsLocal)
        {
            return null;
        }

        return new EngineConnectAssignment(
            task.Id,
            best.DeviceId,
            best.DeviceName,
            best.IsLocal,
            Math.Round(best.Score, 2),
            reason);
    }

    public static double GetAvailableUnits(
        EngineConnectResourceSnapshot snapshot,
        EngineConnectResourceKind kind)
    {
        if (snapshot is null)
        {
            return 0;
        }

        return kind switch
        {
            EngineConnectResourceKind.Cpu =>
                Math.Max(0, snapshot.CpuLogicalCores * (1.0 - Math.Clamp(snapshot.CpuLoadPercent, 0, 100) / 100.0)),
            EngineConnectResourceKind.Gpu =>
                snapshot.HasGpu
                    ? Math.Max(1, snapshot.AvailableVramMb > 0 ? snapshot.AvailableVramMb : 1024)
                    : 0,
            EngineConnectResourceKind.Ram => Math.Max(0, snapshot.AvailableRamMb),
            EngineConnectResourceKind.Vram => Math.Max(0, snapshot.AvailableVramMb),
            _ => 0,
        };
    }

    private static double GetTotalUnits(
        EngineConnectResourceSnapshot snapshot,
        EngineConnectResourceKind kind) => kind switch
    {
        EngineConnectResourceKind.Cpu => Math.Max(1, snapshot.CpuLogicalCores),
        EngineConnectResourceKind.Gpu => snapshot.HasGpu ? Math.Max(1, snapshot.TotalVramMb > 0 ? snapshot.TotalVramMb : 1024) : 0,
        EngineConnectResourceKind.Ram => Math.Max(1, snapshot.TotalRamMb),
        EngineConnectResourceKind.Vram => Math.Max(1, snapshot.TotalVramMb),
        _ => 1,
    };

    private static bool Supports(EngineConnectCapabilities capabilities, EngineConnectResourceKind kind) => kind switch
    {
        EngineConnectResourceKind.Cpu => capabilities.Cpu,
        EngineConnectResourceKind.Gpu => capabilities.Gpu,
        EngineConnectResourceKind.Ram => capabilities.Ram,
        EngineConnectResourceKind.Vram => capabilities.Vram,
        _ => false,
    };

    private sealed record Candidate(
        string DeviceId,
        string DeviceName,
        bool IsLocal,
        double Score,
        double AvailableUnits,
        double TotalUnits);
}
