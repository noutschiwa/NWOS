using System.Collections.Concurrent;
using System.Text.Json;
using NWOS.Contracts;
using NWOS.Settings;

namespace NWOS.DesktopShell;

/// <summary>
/// Registriert sich bei Cardinal als "nwos.desktopshell" (Architekturdokument
/// Abschnitt 15: Desktop-Grundgerüst). Bündelt Icons, Boxen und Suche zu
/// einem Modul, weil sie fachlich zusammengehören und gemeinsam laden/speichern -
/// das entspricht der Empfehlung aus den Persistenz-Hinweisen, zusammengehörige
/// Daten nicht unnötig in viele Einzelaufrufe zu splitten.
///
/// Nimmt Nachrichten über <see cref="HandleMessageAsync"/> entgegen (Abschnitt 7:
/// alle Modul-Kommunikation läuft über Cardinal, nie direkt). Unterstützte
/// MessageType-Werte:
///   - "icon.toggleVisibility"  { "iconId": string }
///   - "box.create"             { "name": string }
///   - "box.addItem"            { "boxId": string, "sourcePath": string, "kind": string }
///   - "box.update"             { "boxId": string, appearance fields }
///   - "box.delete"             { "boxId": string }
///   - "box.removeItem"         { "boxId": string, "itemId": string }
///   - "box.search"             { "boxId": string, "query": string }
///   - "search.global"          { "query": string }
///   - "search.rebuildIndex"    { "rootDirectory": string }
///   - "icon.listStates"        (kein Payload nötig)
///   - "box.list"               (kein Payload nötig)
/// </summary>
public sealed class DesktopShellModule : IModule
{
    public string ModuleId => "nwos.desktopshell";
    public string DisplayName => "Desktop Shell";

    private readonly IconVisibilityStore _iconVisibility;
    private readonly BoxManager _boxManager;
    private readonly SearchIndex _searchIndex;
    private readonly SettingsStore _settings;
    private readonly ConcurrentDictionary<string, byte> _unlockedBoxIds = new(StringComparer.Ordinal);

    private bool _started;

    public DesktopShellModule(string stateDirectory, SettingsStore settings)
    {
        _iconVisibility = new IconVisibilityStore(stateDirectory);
        _boxManager = new BoxManager(stateDirectory);
        _searchIndex = new SearchIndex();
        _settings = settings;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _iconVisibility.LoadAsync(cancellationToken);
        await _boxManager.LoadAsync(cancellationToken);
        _unlockedBoxIds.Clear();
        // Bewusst KEIN automatischer Such-Index-Rebuild beim Start: ein
        // vollständiger Reindex ist teuer (Performance-Grundsatz, Abschnitt 35)
        // und der Wurzelordner ist noch nicht konfiguriert. Wird explizit über
        // "search.rebuildIndex" ausgelöst, z. B. beim ersten Einrichten der
        // Suche oder auf Nutzeranforderung.
        _started = true;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (!_started)
        {
            return;
        }

        await _iconVisibility.SaveAsync(cancellationToken);
        await _boxManager.SaveAsync(cancellationToken);
        _started = false;
    }

    public Task<ModuleHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ModuleHealth(
            ModuleId,
            _started ? ModuleStatus.Healthy : ModuleStatus.Unresponsive,
            $"Boxen: {_boxManager.AllBoxes.Count}, Such-Index-Einträge: {_searchIndex.EntryCount}"));

    public async Task<ModuleMessage?> HandleMessageAsync(ModuleMessage message, CancellationToken cancellationToken)
    {
        using var payload = JsonDocument.Parse(message.PayloadJson);
        var root = payload.RootElement;

        object result = message.MessageType switch
        {
            "icon.toggleVisibility" => new
            {
                iconId = root.GetProperty("iconId").GetString(),
                isVisible = _iconVisibility.ToggleVisibility(root.GetProperty("iconId").GetString()!),
            },

            "box.create" => HandleBoxCreate(root),

            "box.update" => HandleBoxUpdate(root),

            "box.delete" => HandleBoxDelete(root),

            "box.unlock" => await HandleBoxUnlockAsync(root, cancellationToken),

            "box.lock" => HandleBoxLock(root),

            "box.removeItem" => HandleRemoveItem(root),

            "icon.listStates" => _iconVisibility.GetAllStates(),

            "box.list" => _boxManager.AllBoxes.Select(b => new
            {
                b.BoxId,
                b.Name,
                b.DisplayMode,
                b.Width,
                b.Height,
                b.PositionX,
                b.PositionY,
                b.HasSavedPosition,
                b.Opacity,
                b.IsCollapsed,
                b.TintColor,
                b.IconSize,
                hasPassword = b.HasPassword,
                isLocked = b.HasPassword && !_unlockedBoxIds.ContainsKey(b.BoxId),
                Items = b.HasPassword && !_unlockedBoxIds.ContainsKey(b.BoxId)
                    ? Array.Empty<object>()
                    : b.Items.Select(i => (object)new { i.ItemId, i.SourcePath, i.Kind }).ToArray(),
            }).ToList(),

            "box.addItem" => HandleAddItem(root),

            "box.search" => HandleBoxSearch(root),

            "search.global" => _searchIndex.Search(root.GetProperty("query").GetString() ?? string.Empty),

            "search.rebuildIndex" => await HandleRebuildIndexAsync(root, cancellationToken),

            _ => throw new NotSupportedException($"Unbekannter MessageType '{message.MessageType}' für {ModuleId}."),
        };

        // Änderungen sofort sichern: der Zustand darf nicht davon abhängen, dass
        // Cardinal später sauber beendet wird (Abschnitt 36).
        if (message.MessageType is "icon.toggleVisibility" or "box.create" or "box.addItem"
            or "box.update" or "box.delete" or "box.removeItem")
        {
            await _iconVisibility.SaveAsync(cancellationToken);
            await _boxManager.SaveAsync(cancellationToken);
        }

        var responsePayload = JsonSerializer.Serialize(result, NwosJson.ResponseOptions);
        return message with
        {
            MessageId = Guid.NewGuid().ToString("N"),
            SourceModuleId = ModuleId,
            TargetModuleId = message.SourceModuleId,
            MessageType = $"{message.MessageType}.result",
            PayloadJson = responsePayload,
        };
    }

    private object HandleAddItem(JsonElement root)
    {
        var boxId = root.GetProperty("boxId").GetString()!;
        if (!_boxManager.TryGetBox(boxId, out var box))
        {
            throw new InvalidOperationException($"Box '{boxId}' existiert nicht.");
        }
        EnsureBoxUnlocked(box);

        var kind = Enum.Parse<BoxItemKind>(root.GetProperty("kind").GetString()!, ignoreCase: true);
        var item = box.AddItem(root.GetProperty("sourcePath").GetString()!, kind);
        return item;
    }

    private object HandleBoxCreate(JsonElement root)
    {
        var name = root.GetProperty("name").GetString();
        if (!SmartBox.IsValidName(name))
        {
            throw new ArgumentException(
                $"name muss eine nicht-leere Zeichenkette mit höchstens {SmartBox.MaxNameLength} Zeichen sein.");
        }

        return DescribeBox(_boxManager.CreateBox(name!.Trim()));
    }

    private SmartBox FindBox(JsonElement root)
    {
        var boxId = root.GetProperty("boxId").GetString();
        if (string.IsNullOrWhiteSpace(boxId) || !_boxManager.TryGetBox(boxId, out var box))
        {
            throw new InvalidOperationException($"Box '{boxId}' existiert nicht.");
        }

        return box;
    }

    private object HandleBoxUpdate(JsonElement root)
    {
        var box = FindBox(root);
        string? newName = null;
        double? newOpacity = null;
        bool? newCollapsed = null;
        string? newTint = null;
        var tintSpecified = false;
        int? newIconSize = null;
        int? newPositionX = null;
        int? newPositionY = null;
        BoxDisplayMode? newDisplayMode = null;
        var changed = false;
        var passwordSpecified = root.TryGetProperty("password", out var passwordElement);
        string? newPassword = null;

        if (passwordSpecified)
        {
            if (passwordElement.ValueKind == JsonValueKind.String)
            {
                newPassword = passwordElement.GetString();
                if (newPassword is null
                    || newPassword.Length is < SmartBox.PasswordMinLength or > SmartBox.PasswordMaxLength)
                {
                    throw new ArgumentException(
                        $"Das Passwort muss {SmartBox.PasswordMinLength} bis {SmartBox.PasswordMaxLength} Zeichen lang sein.");
                }
            }
            else if (passwordElement.ValueKind != JsonValueKind.Null)
            {
                throw new ArgumentException("password muss eine Zeichenkette oder null sein.");
            }

            if (box.HasPassword && !_unlockedBoxIds.ContainsKey(box.BoxId))
            {
                throw new UnauthorizedAccessException("Die Box ist gesperrt. Entsperre sie zuerst.");
            }
        }

        if (root.TryGetProperty("name", out var nameElement))
        {
            var value = nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() : null;
            if (!SmartBox.IsValidName(value))
            {
                throw new ArgumentException(
                    $"name muss eine nicht-leere Zeichenkette mit höchstens {SmartBox.MaxNameLength} Zeichen sein.");
            }
            newName = value!.Trim();
            changed = true;
        }

        if (root.TryGetProperty("opacity", out var opacityElement))
        {
            if (opacityElement.ValueKind != JsonValueKind.Number
                || !opacityElement.TryGetDouble(out var value)
                || !SmartBox.IsValidOpacity(value))
            {
                throw new ArgumentException(
                    $"opacity muss eine Zahl von {SmartBox.MinOpacity} bis {SmartBox.MaxOpacity} sein.");
            }
            newOpacity = value;
            changed = true;
        }

        if (root.TryGetProperty("isCollapsed", out var collapsedElement))
        {
            if (collapsedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new ArgumentException("isCollapsed muss true oder false sein.");
            }
            newCollapsed = collapsedElement.GetBoolean();
            changed = true;
        }

        if (root.TryGetProperty("tintColor", out var tintElement))
        {
            if (tintElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
                || !SmartBox.TryNormalizeTintColor(tintElement.GetString(), out newTint))
            {
                throw new ArgumentException("tintColor muss \"#RRGGBB\" oder null sein.");
            }
            tintSpecified = true;
            changed = true;
        }

        if (root.TryGetProperty("iconSize", out var iconSizeElement))
        {
            if (iconSizeElement.ValueKind != JsonValueKind.Number
                || !iconSizeElement.TryGetInt32(out var value)
                || !SmartBox.IsValidIconSize(value))
            {
                throw new ArgumentException(
                    $"iconSize muss eine ganze Zahl von {SmartBox.MinIconSize} bis {SmartBox.MaxIconSize} sein.");
            }
            newIconSize = value;
            changed = true;
        }

        if (root.TryGetProperty("positionX", out var positionXElement))
        {
            if (positionXElement.ValueKind != JsonValueKind.Number
                || !positionXElement.TryGetInt32(out var value))
            {
                throw new ArgumentException("positionX muss eine ganze Zahl sein.");
            }
            newPositionX = value;
            changed = true;
        }

        if (root.TryGetProperty("positionY", out var positionYElement))
        {
            if (positionYElement.ValueKind != JsonValueKind.Number
                || !positionYElement.TryGetInt32(out var value))
            {
                throw new ArgumentException("positionY muss eine ganze Zahl sein.");
            }
            newPositionY = value;
            changed = true;
        }

        if (root.TryGetProperty("displayMode", out var modeElement))
        {
            newDisplayMode = modeElement.ValueKind == JsonValueKind.String
                ? modeElement.GetString()?.ToLowerInvariant() switch
                {
                    "hover" => BoxDisplayMode.Hover,
                    "static" => BoxDisplayMode.Static,
                    "click" => BoxDisplayMode.Click,
                    "collapsed" => BoxDisplayMode.Collapsed,
                    _ => null,
                }
                : null;
            if (newDisplayMode is null)
            {
                throw new ArgumentException(
                    "displayMode muss \"hover\", \"static\", \"click\" oder \"collapsed\" sein.");
            }
            changed = true;
        }

        if (!changed && !passwordSpecified)
        {
            throw new ArgumentException(
                "box.update braucht mindestens ein unterstütztes Feld: name, opacity, isCollapsed, tintColor, iconSize, displayMode, positionX, positionY oder password.");
        }

        if (newDisplayMode is null
            && newCollapsed is not null
            && (box.DisplayMode is BoxDisplayMode.Static or BoxDisplayMode.Collapsed))
        {
            throw new ArgumentException("Der Zustand kann bei diesem Anzeigemodus nicht manuell geändert werden.");
        }

        if (newName is not null) box.Name = newName;
        if (newOpacity is not null) box.Opacity = newOpacity.Value;
        if (newCollapsed is not null) box.IsCollapsed = newCollapsed.Value;
        if (tintSpecified) box.TintColor = newTint;
        if (newIconSize is not null) box.IconSize = newIconSize.Value;
        if (newPositionX is not null) box.PositionX = newPositionX.Value;
        if (newPositionY is not null) box.PositionY = newPositionY.Value;
        if (newPositionX is not null || newPositionY is not null) box.HasSavedPosition = true;
        if (newDisplayMode is not null)
        {
            box.DisplayMode = newDisplayMode.Value;
            if (newDisplayMode == BoxDisplayMode.Static)
            {
                box.IsCollapsed = false;
            }
            else if (newDisplayMode == BoxDisplayMode.Collapsed)
            {
                box.IsCollapsed = true;
            }
            else if (newDisplayMode == BoxDisplayMode.Hover)
            {
                box.IsCollapsed = true;
            }
            else if (newCollapsed is not null)
            {
                box.IsCollapsed = newCollapsed.Value;
            }
        }
        else if (newCollapsed is not null)
        {
            box.IsCollapsed = newCollapsed.Value;
        }
        if (passwordSpecified)
        {
            box.SetPassword(newPassword);
            _unlockedBoxIds.TryRemove(box.BoxId, out _);
        }
        return DescribeBox(box);
    }

    private object HandleBoxDelete(JsonElement root)
    {
        var box = FindBox(root);
        _boxManager.DeleteBox(box.BoxId);
        _unlockedBoxIds.TryRemove(box.BoxId, out _);
        return new { boxId = box.BoxId, deleted = true };
    }

    private async Task<object> HandleBoxUnlockAsync(
        JsonElement root,
        CancellationToken cancellationToken)
    {
        var box = FindBox(root);
        var password = root.TryGetProperty("password", out var passwordElement)
            && passwordElement.ValueKind == JsonValueKind.String
                ? passwordElement.GetString()
                : null;
        if (password is null || password.Length > SmartBox.PasswordMaxLength)
        {
            throw new ArgumentException(
                $"password muss eine Zeichenkette mit höchstens {SmartBox.PasswordMaxLength} Zeichen sein.");
        }

        var now = DateTimeOffset.UtcNow;
        if (box.PasswordLockoutUntilUtc is { } lockoutUntil && lockoutUntil > now)
        {
            throw new UnauthorizedAccessException("Zu viele Fehlversuche. Bitte warte 30 Sekunden.");
        }

        if (!box.HasPassword || box.VerifyPassword(password))
        {
            _unlockedBoxIds.TryAdd(box.BoxId, 0);
            box.ResetPasswordFailures();
            await _boxManager.SaveAsync(cancellationToken);
            return new { boxId = box.BoxId, unlocked = true };
        }

        var isLockedOut = box.RecordFailedPasswordAttempt(now);
        await _boxManager.SaveAsync(cancellationToken);
        if (isLockedOut)
        {
            throw new UnauthorizedAccessException("Zu viele Fehlversuche. Bitte warte 30 Sekunden.");
        }
        throw new UnauthorizedAccessException("Das Passwort ist falsch.");
    }

    private object HandleBoxLock(JsonElement root)
    {
        var box = FindBox(root);
        _unlockedBoxIds.TryRemove(box.BoxId, out _);
        return new { boxId = box.BoxId, locked = box.HasPassword };
    }

    private object HandleRemoveItem(JsonElement root)
    {
        var box = FindBox(root);
        EnsureBoxUnlocked(box);
        var itemId = root.GetProperty("itemId").GetString();
        if (string.IsNullOrWhiteSpace(itemId) || !box.RemoveItem(itemId))
        {
            throw new InvalidOperationException($"Eintrag '{itemId}' existiert nicht in Box '{box.BoxId}'.");
        }
        return new { boxId = box.BoxId, itemId, removed = true };
    }

    private object HandleBoxSearch(JsonElement root)
    {
        var boxId = root.GetProperty("boxId").GetString()!;
        if (!_boxManager.TryGetBox(boxId, out var box))
        {
            throw new InvalidOperationException($"Box '{boxId}' existiert nicht.");
        }

        var query = root.TryGetProperty("query", out var q) ? q.GetString() ?? string.Empty : string.Empty;
        return box.HasPassword && !_unlockedBoxIds.ContainsKey(box.BoxId)
            ? new List<BoxItem>()
            : box.SearchContent(query).ToList();
    }

    private void EnsureBoxUnlocked(SmartBox box)
    {
        if (box.HasPassword && !_unlockedBoxIds.ContainsKey(box.BoxId))
        {
            throw new UnauthorizedAccessException("Die Box ist gesperrt. Entsperre sie zuerst.");
        }
    }

    private async Task<object> HandleRebuildIndexAsync(JsonElement root, CancellationToken cancellationToken)
    {
        var rootDirectory = root.GetProperty("rootDirectory").GetString()!;
        await _searchIndex.RebuildAsync(rootDirectory, cancellationToken);
        return new { entryCount = _searchIndex.EntryCount };
    }

    private object DescribeBox(SmartBox box) => new
    {
        box.BoxId,
        box.Name,
        box.DisplayMode,
        box.Width,
        box.Height,
        box.PositionX,
        box.PositionY,
        box.HasSavedPosition,
        box.Opacity,
        box.IsCollapsed,
        box.TintColor,
        box.IconSize,
        hasPassword = box.HasPassword,
        isLocked = box.HasPassword && !_unlockedBoxIds.ContainsKey(box.BoxId),
    };
}
