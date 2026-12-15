using System.Text.Json;

namespace NWOS.DesktopShell;

/// <summary>
/// Verwaltet die Menge aller Smart Boxes eines Nutzers (Abschnitt 17/23).
/// Persistiert lokal (Abschnitt 34). Enthält bewusst keine UI-Logik (Drag&amp;Drop-
/// Erkennung, Hover-Events) - das ist Aufgabe der späteren UI-Schicht, die
/// diese Klasse als Datenmodell verwendet.
/// </summary>
public sealed class BoxManager
{
    private readonly string _storageFilePath;
    private readonly Dictionary<string, SmartBox> _boxes = new();

    public BoxManager(string storageDirectory)
    {
        Directory.CreateDirectory(storageDirectory);
        _storageFilePath = Path.Combine(storageDirectory, "smartboxes.json");
    }

    public SmartBox CreateBox(string name)
    {
        var box = SmartBox.Create(name);
        _boxes[box.BoxId] = box;
        return box;
    }

    public bool TryGetBox(string boxId, out SmartBox box) =>
        _boxes.TryGetValue(boxId, out box!);

    public bool DeleteBox(string boxId) => _boxes.Remove(boxId);

    public IReadOnlyCollection<SmartBox> AllBoxes => _boxes.Values;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_storageFilePath))
        {
            return;
        }

        await using var stream = File.OpenRead(_storageFilePath);
        var records = await JsonSerializer.DeserializeAsync<List<BoxRecord>>(stream, cancellationToken: cancellationToken)
            ?? new List<BoxRecord>();

        _boxes.Clear();
        foreach (var record in records)
        {
            var box = new SmartBox(record.BoxId, record.Name)
            {
                DisplayMode = record.DisplayMode,
                Width = record.Width,
                Height = record.Height,
                PositionX = record.PositionX,
                PositionY = record.PositionY,
                HasSavedPosition = record.HasSavedPosition,
                Opacity = record.Opacity,
                IsCollapsed = record.IsCollapsed,
                TintColor = record.TintColor,
                IconSize = record.IconSize,
            };
            box.RestorePassword(
                record.PasswordSalt,
                record.PasswordHash,
                record.PasswordIterations,
                record.FailedPasswordAttempts,
                record.PasswordLockoutUntilUtc);

            foreach (var item in record.Items)
            {
                var itemId = string.IsNullOrWhiteSpace(item.ItemId)
                    ? Guid.NewGuid().ToString("N")
                    : item.ItemId;
                var addedAt = item.AddedAt == default ? DateTimeOffset.UtcNow : item.AddedAt;
                box.RestoreItem(itemId, item.SourcePath, item.Kind, addedAt);
            }

            _boxes[box.BoxId] = box;
        }
    }

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        var records = _boxes.Values.Select(b => new BoxRecord
        {
            BoxId = b.BoxId,
            Name = b.Name,
            DisplayMode = b.DisplayMode,
            Width = b.Width,
            Height = b.Height,
            PositionX = b.PositionX,
            PositionY = b.PositionY,
            HasSavedPosition = b.HasSavedPosition,
            Opacity = b.Opacity,
            IsCollapsed = b.IsCollapsed,
            TintColor = b.TintColor,
            IconSize = b.IconSize,
            PasswordSalt = b.PasswordSaltBase64,
            PasswordHash = b.PasswordHashBase64,
            PasswordIterations = b.HasPassword ? SmartBox.PasswordIterations : 0,
            FailedPasswordAttempts = b.FailedPasswordAttempts,
            PasswordLockoutUntilUtc = b.PasswordLockoutUntilUtc,
            Items = b.Items.ToList(),
        }).ToList();

        await using var stream = File.Create(_storageFilePath);
        await JsonSerializer.SerializeAsync(stream, records, new JsonSerializerOptions { WriteIndented = true }, cancellationToken);
    }

    private sealed record BoxRecord
    {
        public string BoxId { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public BoxDisplayMode DisplayMode { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int PositionX { get; init; }
        public int PositionY { get; init; }
        public bool HasSavedPosition { get; init; }
        public double Opacity { get; init; } = SmartBox.DefaultOpacity;
        public bool IsCollapsed { get; init; }
        public string? TintColor { get; init; }
        public int IconSize { get; init; } = SmartBox.DefaultIconSize;
        public string? PasswordSalt { get; init; }
        public string? PasswordHash { get; init; }
        public int PasswordIterations { get; init; }
        public int FailedPasswordAttempts { get; init; }
        public DateTimeOffset? PasswordLockoutUntilUtc { get; init; }
        public List<BoxItem> Items { get; init; } = new();
    }
}
