using System.Net.Http.Headers;
using System.Text.Json;

namespace NWOS.AI;

/// <summary>
/// Einstellungen für die KI-System-Ressourcennutzung.
/// Wird aus der Datei <c>settings.json</c> unter dem Abschnitt "KI" geladen.
/// Enthält Speicher-, GPU-, CPU- und RAM-Limits für lokale KI-Instanzen.
/// </summary>
public sealed class AiResourceLimits
{
    /// <summary>
    /// Maximale GPU-Nutzung in Prozent (0 = keine Begrenzung, Standard = 80).
    /// </summary>
    public int GpuUsagePercent { get; set; } = AiSettingsKeys.DefaultGpuUsagePercent;

    /// <summary>
    /// Maximale CPU-Nutzung in Prozent (0 = keine Begrenzung, Standard = 70).
    /// </summary>
    public int CpuUsagePercent { get; set; } = AiSettingsKeys.DefaultCpuUsagePercent;

    /// <summary>
    /// Maximale RAM-Nutzung in MB für lokale KI (0 = keine Begrenzung, Standard = 4096).
    /// </summary>
    public int MemoryLimitMb { get; set; } = AiSettingsKeys.DefaultMemoryLimitMb;

    /// <summary>
    /// Maximaler Speicherplatz in MB, den KI-Modelle und -Daten belegen dürfen
    /// (0 = keine Begrenzung, Standard = 10240).
    /// </summary>
    public int StorageLimitMb { get; set; } = AiSettingsKeys.DefaultStorageLimitMb;

    /// <summary>
    /// Lädt KI-Ressourcenlimits aus der settings.json Datei.
    /// Sucht nach dem Modul-Abschnitt "KI". Bei Fehlern werden Standardwerte verwendet.
    /// Zahlen werden sowohl als JSON-Zahl (ältere/manuelle Konfiguration) als auch
    /// als Zeichenkette (SettingsStore) akzeptiert.
    /// </summary>
    public static AiResourceLimits FromSettingsFile(string settingsDirectory)
    {
        try
        {
            var path = Path.Combine(settingsDirectory, "settings.json");
            if (!File.Exists(path))
            {
                return new AiResourceLimits();
            }

            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Suche nach dem Abschnitt "KI"
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty(AiSettingsKeys.Section, out var kiSection)
                || kiSection.ValueKind != JsonValueKind.Object)
            {
                return new AiResourceLimits();
            }

            var gpu = ReadInt(kiSection, AiSettingsKeys.GpuUsagePercent, AiSettingsKeys.DefaultGpuUsagePercent);
            var cpu = ReadInt(kiSection, AiSettingsKeys.CpuUsagePercent, AiSettingsKeys.DefaultCpuUsagePercent);
            var memory = ReadInt(kiSection, AiSettingsKeys.MemoryLimitMb, AiSettingsKeys.DefaultMemoryLimitMb);
            var storage = ReadInt(kiSection, AiSettingsKeys.StorageLimitMb, AiSettingsKeys.DefaultStorageLimitMb);

            // Validierung: Werte müssen zwischen 0 und 100 liegen (0 = keine Begrenzung)
            if (gpu < 0) gpu = 0;
            if (gpu > 100) gpu = 100;
            if (cpu < 0) cpu = 0;
            if (cpu > 100) cpu = 100;
            if (memory < 0) memory = 0;
            if (storage < 0) storage = 0;

            return new AiResourceLimits
            {
                GpuUsagePercent = gpu,
                CpuUsagePercent = cpu,
                MemoryLimitMb = memory,
                StorageLimitMb = storage
            };
        }
        catch
        {
            // Fallback auf Standardwerte bei jedem Fehler
            return new AiResourceLimits();
        }
    }

    private static int ReadInt(JsonElement section, string propertyName, int defaultValue)
    {
        if (!section.TryGetProperty(propertyName, out var element))
        {
            return defaultValue;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number))
        {
            return number;
        }

        if (element.ValueKind == JsonValueKind.String
            && int.TryParse(element.GetString()?.Trim(), out var parsed))
        {
            return parsed;
        }

        return defaultValue;
    }
}

public sealed record OpenAiChatMessage(string Role, string Content);

public sealed class OpenAiChatClient
{
    private const string OpenAiEndpoint = "https://api.openai.com/v1/chat/completions";
    private const string DefaultLocalEndpoint = "http://127.0.0.1:11434/v1/chat/completions";
    private const string DefaultLocalModel = "llama3.2";

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(90),
    };

    private static readonly HttpClient LocalHttpClient = new(
        new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
        })
    {
        Timeout = TimeSpan.FromSeconds(300),
    };

    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly string _endpoint;
    private readonly bool _local;
    private readonly AiResourceLimits _resourceLimits;

    // Hilfsmethode zum Lesen der Einstellungen aus der Konfigurationsdatei
    private static AiResourceLimits LoadResourceLimits(string settingsDirectory)
    {
        return AiResourceLimits.FromSettingsFile(settingsDirectory);
    }

    public OpenAiChatClient()
        : this(
            IsLocalMode ? LocalHttpClient : SharedHttpClient,
            Environment.GetEnvironmentVariable("OPENAI_API_KEY")?.Trim() ?? string.Empty,
            IsLocalMode
                ? Environment.GetEnvironmentVariable("NWOS_LOCAL_AI_MODEL")?.Trim() is { Length: > 0 } localModel
                    ? localModel
                    : DefaultLocalModel
                : Environment.GetEnvironmentVariable("OPENAI_MODEL")?.Trim() is { Length: > 0 } model
                    ? model
                    : "gpt-4o-mini",
            IsLocalMode,
            IsLocalMode
                ? Environment.GetEnvironmentVariable("NWOS_LOCAL_AI_URL")?.Trim() is { Length: > 0 } localUrl
                    ? localUrl
                    : DefaultLocalEndpoint
                : OpenAiEndpoint,
            LoadResourceLimits(AiSettingsLocation.ResolveDirectory()))
    {
    }

    public OpenAiChatClient(HttpClient httpClient, string apiKey, string model)
        : this(httpClient, apiKey, model, local: false, OpenAiEndpoint, LoadResourceLimits(AiSettingsLocation.ResolveDirectory()))
    {
    }

    public OpenAiChatClient(HttpClient httpClient, string apiKey, string model, AiResourceLimits resourceLimits)
        : this(httpClient, apiKey, model, local: false, OpenAiEndpoint, resourceLimits)
    {
    }

    public OpenAiChatClient(HttpClient httpClient, string apiKey, string model, bool local, string endpoint)
        : this(httpClient, apiKey, model, local, endpoint, LoadResourceLimits(AiSettingsLocation.ResolveDirectory()))
    {
    }

    public OpenAiChatClient(HttpClient httpClient, string apiKey, string model, bool local, string endpoint, AiResourceLimits resourceLimits)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _apiKey = apiKey ?? throw new ArgumentException("Eine KI-API-Schlüssel muss angegeben sein.", nameof(apiKey));
        _model = string.IsNullOrWhiteSpace(model)
            ? throw new ArgumentException("Ein KI-Modell muss angegeben sein.", nameof(model))
            : model;
        _local = local;
        _endpoint = string.IsNullOrWhiteSpace(endpoint)
            ? throw new ArgumentException("Ein KI-Endpunkt muss angegeben sein.", nameof(endpoint))
            : endpoint;
        _resourceLimits = resourceLimits ?? new AiResourceLimits();
    }

    public static bool IsLocalMode =>
        (Environment.GetEnvironmentVariable("NWOS_AI_PROVIDER")?.Trim().ToLowerInvariant()) switch
        {
            null or "" or "openai" => false,
            "local" => true,
            var provider => throw new InvalidOperationException(
                $"Unbekannter NWOS_AI_PROVIDER '{provider}'. Erlaubt sind 'local' und 'openai'."),
        };

    private string Provider => _local ? "Lokale KI" : "OpenAI";

    public async Task<string> CompleteAsync(
        string systemPrompt,
        IReadOnlyList<OpenAiChatMessage> messages,
        CancellationToken cancellationToken)
        => await CompleteAsync(
            systemPrompt,
            messages,
            maxMessageLength: 4000,
            maxConversationLength: 16000,
            cancellationToken);

    public async Task<string> CompleteWithContextAsync(
        string systemPrompt,
        string userMessage,
        CancellationToken cancellationToken)
        => await CompleteAsync(
            systemPrompt,
            new[] { new OpenAiChatMessage("user", userMessage) },
            maxMessageLength: 90000,
            maxConversationLength: 90000,
            cancellationToken);

    public async Task<string?> CheckLocalAvailabilityAsync(CancellationToken cancellationToken)
    {
        if (!_local)
        {
            return null;
        }

        Uri statusUri;
        try
        {
            EnsureLocalEndpoint(_endpoint);
            var builder = new UriBuilder(_endpoint)
            {
                Path = "/api/tags",
                Query = string.Empty,
                Fragment = string.Empty,
            };
            statusUri = builder.Uri;
        }
        catch (UriFormatException)
        {
            return "Die lokale KI-URL ist ungültig. Bitte prüfe NWOS_LOCAL_AI_URL.";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var response = await _httpClient.GetAsync(
                statusUri,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return $"Ollama antwortet unter {statusUri} mit HTTP {(int)response.StatusCode}. " +
                       "Bitte prüfe, ob Ollama läuft.";
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("models", out var models)
                || models.ValueKind != JsonValueKind.Array)
            {
                return "Ollama hat keine gültige Modellliste zurückgegeben. Bitte aktualisiere oder starte Ollama neu.";
            }

            var modelAvailable = models.EnumerateArray().Any(entry =>
                entry.ValueKind == JsonValueKind.Object
                && entry.TryGetProperty("name", out var name)
                && name.ValueKind == JsonValueKind.String
                && (string.Equals(name.GetString(), _model, StringComparison.OrdinalIgnoreCase)
                    || name.GetString()!.StartsWith(_model + ":", StringComparison.OrdinalIgnoreCase)));
            return modelAvailable
                ? null
                : $"Ollama läuft, aber das Modell „{_model}“ fehlt. Öffne PowerShell und führe `ollama pull {_model}` aus.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return $"Ollama ist nicht erreichbar. Starte Ollama über das Startmenü oder installiere es erneut. " +
                   $"Erwarteter lokaler Endpunkt: {statusUri} ({ex.Message})";
        }
    }

    private async Task<string> CompleteAsync(
        string systemPrompt,
        IReadOnlyList<OpenAiChatMessage> messages,
        int maxMessageLength,
        int maxConversationLength,
        CancellationToken cancellationToken)
    {
        if (_local)
        {
            EnsureLocalEndpoint(_endpoint);
        }

        if (!_local && string.IsNullOrWhiteSpace(_apiKey))
        {
            throw new InvalidOperationException(
                "OpenAI ist nicht konfiguriert. Setze OPENAI_API_KEY als Benutzer- oder Systemumgebungsvariable und starte NWOS neu.");
        }

        if (messages.Count == 0 || messages.Count > 20)
        {
            throw new ArgumentOutOfRangeException(nameof(messages), "Der Chat muss 1 bis 20 Nachrichten enthalten.");
        }

        if (messages.Any(message => message.Content.Length > maxMessageLength)
            || messages.Sum(message => (long)message.Content.Length) > maxConversationLength)
        {
            throw new ArgumentException("Der Chat-Verlauf überschreitet das erlaubte Größenlimit.", nameof(messages));
        }

        // Resource limits are read and acknowledged; actual enforcement
        // is handled by the host orchestration / OS job objects.
        // The values can be displayed in the UI and used for monitoring.
        _ = _resourceLimits.GpuUsagePercent;
        _ = _resourceLimits.CpuUsagePercent;
        _ = _resourceLimits.MemoryLimitMb;
        _ = _resourceLimits.StorageLimitMb;

        using var requestBody = new MemoryStream();
        using (var writer = new Utf8JsonWriter(requestBody))
        {
            writer.WriteStartObject();
            writer.WriteString("model", _model);
            writer.WriteStartArray("messages");
            writer.WriteStartObject();
            writer.WriteString("role", "system");
            writer.WriteString("content", systemPrompt);
            writer.WriteEndObject();

            foreach (var message in messages)
            {
                if (message.Role is not ("user" or "assistant"))
                {
                    throw new ArgumentException("Ungültige oder zu lange Chat-Nachricht.", nameof(messages));
                }

                writer.WriteStartObject();
                writer.WriteString("role", message.Role);
                writer.WriteString("content", message.Content);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            _endpoint);
        if (!_local)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }

        request.Content = new ByteArrayContent(requestBody.ToArray());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
        }
        catch (HttpRequestException ex) when (_local)
        {
            throw new HttpRequestException(
                $"Lokale KI nicht erreichbar unter {_endpoint}. Läuft Ollama oder ein kompatibler lokaler KI-Server, " +
                $"und ist das Modell '{_model}' geladen?",
                ex);
        }

        using var responseScope = response;
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"{Provider} antwortete mit HTTP {(int)response.StatusCode}: {LimitErrorText(responseBody)}");
        }

        using var document = JsonDocument.Parse(responseBody);
        if (!document.RootElement.TryGetProperty("choices", out var choices)
            || choices.GetArrayLength() == 0
            || !choices[0].TryGetProperty("message", out var assistantMessage)
            || !assistantMessage.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(content.GetString()))
        {
            throw new InvalidDataException($"{Provider}-Antwort enthält keine Chat-Nachricht.");
        }

        return content.GetString()!;
    }

    private static void EnsureLocalEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !uri.IsLoopback
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException(
                "Lokale KI: Die URL muss ein HTTP(S)-Endpunkt auf diesem Rechner sein (127.0.0.1, localhost oder ::1), ohne Zugangsdaten oder Weiterleitungen.");
        }
    }

    private static string LimitErrorText(string responseBody)
    {
        var text = responseBody.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 500 ? text : text[..500] + "...";
    }
}