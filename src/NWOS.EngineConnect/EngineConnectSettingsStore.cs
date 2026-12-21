using System.Text.Json;

namespace NWOS.EngineConnect;

public sealed class EngineConnectSettingsStore
{
    private readonly string _filePath;

    public EngineConnectSettingsStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Konfigurationsverzeichnis darf nicht leer sein.", nameof(directory));
        }

        Directory.CreateDirectory(directory);
        _filePath = Path.Combine(directory, "engine-connect.json");
    }

    public string FilePath => _filePath;

    public static string ResolveDefaultDirectory() =>
        Environment.GetEnvironmentVariable("NWOS_CONFIG_DIR")
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NWOS");

    public async Task<EngineConnectPersistentState> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return new EngineConnectPersistentState();
        }

        try
        {
            await using var stream = File.OpenRead(_filePath);
            var state = await JsonSerializer.DeserializeAsync<EngineConnectPersistentState>(
                stream,
                EngineConnectJson.Options,
                cancellationToken);
            if (state is null)
            {
                return new EngineConnectPersistentState();
            }

            state.Settings ??= new EngineConnectSettings();
            state.Settings.Normalize();
            state.Devices ??= new List<EngineConnectDevice>();
            if (string.IsNullOrWhiteSpace(state.LocalDeviceId))
            {
                state.LocalDeviceId = Guid.NewGuid().ToString("N");
            }

            foreach (var device in state.Devices)
            {
                device.Capabilities ??= new EngineConnectCapabilities();
                device.Resources ??= new EngineConnectResourceSnapshot();
                device.IsOnline = false;
            }

            return state;
        }
        catch (JsonException)
        {
            return new EngineConnectPersistentState();
        }
        catch (IOException)
        {
            return new EngineConnectPersistentState();
        }
    }

    public async Task SaveAsync(EngineConnectPersistentState state, CancellationToken cancellationToken = default)
    {
        var temporaryPath = _filePath + ".tmp";
        await using (var stream = File.Create(temporaryPath))
        {
            await JsonSerializer.SerializeAsync(stream, state, EngineConnectJson.Options, cancellationToken);
        }

        File.Move(temporaryPath, _filePath, overwrite: true);
    }
}
