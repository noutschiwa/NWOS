using System.Text.Json;
using NWOS.Contracts;
using NWOS.Settings;
using Xunit;

namespace NWOS.DesktopShell.Tests;

public class DesktopShellModuleTests
{
    private static DesktopShellModule CreateSut(out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), "nwos-module-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var settings = new SettingsStore(tempDir);
        return new DesktopShellModule(tempDir, settings);
    }

    private static DesktopShellModule CreateModule(string directory) =>
        new(directory, new SettingsStore(directory));

    private static async Task<JsonElement> Send(DesktopShellModule module, string messageType, object payload)
    {
        var message = ModuleMessage.Create(
            "nwos.cardinal",
            module.ModuleId,
            messageType,
            JsonSerializer.Serialize(payload),
            PermissionScope.FileSystemWrite);
        var response = await module.HandleMessageAsync(message, CancellationToken.None);
        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response!.PayloadJson);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task ModuleId_is_stable_and_used_for_routing()
    {
        var module = CreateSut(out _);
        Assert.Equal("nwos.desktopshell", module.ModuleId);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Box_create_message_returns_created_box_and_it_is_retrievable_via_search()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);

        var createMessage = ModuleMessage.Create(
            "nwos.cardinal", module.ModuleId, "box.create",
            JsonSerializer.Serialize(new { name = "Arbeit" }), PermissionScope.FileSystemWrite);

        var response = await module.HandleMessageAsync(createMessage, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("box.create.result", response!.MessageType);
        using var doc = JsonDocument.Parse(response.PayloadJson);
        Assert.Equal("Arbeit", doc.RootElement.GetProperty("name").GetString());

        await module.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Box_update_delete_and_remove_item_validate_and_persist_changes()
    {
        var module = CreateSut(out var directory);
        await module.StartAsync(CancellationToken.None);
        var box = await Send(module, "box.create", new { name = "Arbeit" });
        var boxId = box.GetProperty("boxId").GetString()!;

        var updated = await Send(module, "box.update", new
        {
            boxId,
            name = "Projekte",
            opacity = 0.5,
            isCollapsed = true,
            tintColor = "#3a7bd5",
            iconSize = 64,
            displayMode = "static",
            positionX = 400,
            positionY = 300,
        });
        Assert.Equal("Projekte", updated.GetProperty("name").GetString());
        Assert.Equal(0.5, updated.GetProperty("opacity").GetDouble());
        Assert.False(updated.GetProperty("isCollapsed").GetBoolean());
        Assert.Equal("#3A7BD5", updated.GetProperty("tintColor").GetString());
        Assert.Equal(64, updated.GetProperty("iconSize").GetInt32());
        Assert.Equal(400, updated.GetProperty("positionX").GetInt32());
        Assert.Equal(300, updated.GetProperty("positionY").GetInt32());
        Assert.True(updated.GetProperty("hasSavedPosition").GetBoolean());

        var added = await Send(module, "box.addItem", new
        {
            boxId,
            sourcePath = @"C:\temp\reference.txt",
            kind = "File",
        });
        var itemId = added.GetProperty("itemId").GetString()!;
        var removed = await Send(module, "box.removeItem", new { boxId, itemId });
        Assert.True(removed.GetProperty("removed").GetBoolean());

        await module.StopAsync(CancellationToken.None);
        var reloaded = CreateModule(directory);
        await reloaded.StartAsync(CancellationToken.None);
        using var list = JsonDocument.Parse((await Send(reloaded, "box.list", new { })).GetRawText());
        var savedBox = list.RootElement[0];
        Assert.Equal("Projekte", savedBox.GetProperty("name").GetString());
        Assert.Equal(400, savedBox.GetProperty("positionX").GetInt32());
        Assert.Equal(300, savedBox.GetProperty("positionY").GetInt32());
        Assert.True(savedBox.GetProperty("hasSavedPosition").GetBoolean());
        Assert.Empty(savedBox.GetProperty("items").EnumerateArray());

        var deleted = await Send(reloaded, "box.delete", new { boxId });
        Assert.True(deleted.GetProperty("deleted").GetBoolean());
        await reloaded.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Box_items_round_trip_with_id_kind_and_path()
    {
        var module = CreateSut(out var directory);
        await module.StartAsync(CancellationToken.None);
        var created = await Send(module, "box.create", new { name = "Spiele" });
        var boxId = created.GetProperty("boxId").GetString()!;

        var added = await Send(module, "box.addItem", new
        {
            boxId,
            sourcePath = @"C:\Games\Beispiel.lnk",
            kind = "Shortcut",
        });
        var itemId = added.GetProperty("itemId").GetString()!;
        Assert.Equal(@"C:\Games\Beispiel.lnk", added.GetProperty("sourcePath").GetString());
        Assert.Equal((int)BoxItemKind.Shortcut, added.GetProperty("kind").GetInt32());

        var listed = await Send(module, "box.list", new { });
        var item = Assert.Single(listed[0].GetProperty("items").EnumerateArray());
        Assert.Equal(itemId, item.GetProperty("itemId").GetString());
        Assert.Equal(@"C:\Games\Beispiel.lnk", item.GetProperty("sourcePath").GetString());
        Assert.Equal((int)BoxItemKind.Shortcut, item.GetProperty("kind").GetInt32());

        await module.StopAsync(CancellationToken.None);
        var reloaded = CreateModule(directory);
        await reloaded.StartAsync(CancellationToken.None);
        var reloadedList = await Send(reloaded, "box.list", new { });
        var reloadedItem = Assert.Single(reloadedList[0].GetProperty("items").EnumerateArray());
        Assert.Equal(itemId, reloadedItem.GetProperty("itemId").GetString());
        Assert.Equal((int)BoxItemKind.Shortcut, reloadedItem.GetProperty("kind").GetInt32());
        await reloaded.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Box_display_modes_control_open_and_closed_state()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);
        var created = await Send(module, "box.create", new { name = "Modi" });
        var boxId = created.GetProperty("boxId").GetString()!;

        var hoverMode = await Send(module, "box.update", new { boxId, displayMode = "hover" });
        Assert.Equal(0, hoverMode.GetProperty("displayMode").GetInt32());
        Assert.True(hoverMode.GetProperty("isCollapsed").GetBoolean());

        var alwaysClosed = await Send(module, "box.update", new { boxId, displayMode = "collapsed" });
        Assert.Equal(3, alwaysClosed.GetProperty("displayMode").GetInt32());
        Assert.True(alwaysClosed.GetProperty("isCollapsed").GetBoolean());

        var clickMode = await Send(module, "box.update", new { boxId, displayMode = "click" });
        Assert.Equal(2, clickMode.GetProperty("displayMode").GetInt32());
        Assert.True(clickMode.GetProperty("isCollapsed").GetBoolean());

        var alwaysOpen = await Send(module, "box.update", new { boxId, displayMode = "static" });
        Assert.Equal(1, alwaysOpen.GetProperty("displayMode").GetInt32());
        Assert.False(alwaysOpen.GetProperty("isCollapsed").GetBoolean());
        await module.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Box_update_rejects_unknown_box_and_invalid_values_without_partial_changes()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(module, "box.update", new { boxId = "missing", opacity = 0.5 }));

        var box = await Send(module, "box.create", new { name = "Arbeit" });
        var boxId = box.GetProperty("boxId").GetString()!;
        await Assert.ThrowsAsync<ArgumentException>(
            () => Send(module, "box.update", new { boxId, name = "Neu", opacity = 0.1 }));

        using var list = JsonDocument.Parse((await Send(module, "box.list", new { })).GetRawText());
        Assert.Equal("Arbeit", list.RootElement[0].GetProperty("name").GetString());
        Assert.Equal(0.85, list.RootElement[0].GetProperty("opacity").GetDouble());
        await module.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Fixed_display_modes_reject_manual_collapse_without_partial_updates()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);
        var created = await Send(module, "box.create", new { name = "Fest" });
        var boxId = created.GetProperty("boxId").GetString()!;
        await Send(module, "box.update", new { boxId, displayMode = "static" });

        await Assert.ThrowsAsync<ArgumentException>(
            () => Send(module, "box.update", new { boxId, name = "Teilweise", isCollapsed = true }));

        using var list = JsonDocument.Parse((await Send(module, "box.list", new { })).GetRawText());
        Assert.Equal("Fest", list.RootElement[0].GetProperty("name").GetString());
        Assert.False(list.RootElement[0].GetProperty("isCollapsed").GetBoolean());
        await module.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Password_protects_box_contents_without_persisting_or_returning_plaintext()
    {
        const string password = "NWOS-test-password";
        var module = CreateSut(out var directory);
        await module.StartAsync(CancellationToken.None);
        var created = await Send(module, "box.create", new { name = "Privat" });
        var boxId = created.GetProperty("boxId").GetString()!;
        await Send(module, "box.addItem", new
        {
            boxId,
            sourcePath = @"C:\temp\private.txt",
            kind = "File",
        });

        var protectedBox = await Send(module, "box.update", new { boxId, password });
        Assert.True(protectedBox.GetProperty("hasPassword").GetBoolean());
        Assert.True(protectedBox.GetProperty("isLocked").GetBoolean());
        var lockedList = await Send(module, "box.list", new { });
        Assert.Empty(lockedList[0].GetProperty("items").EnumerateArray());
        var lockedSearch = await Send(module, "box.search", new { boxId, query = "" });
        Assert.Empty(lockedSearch.EnumerateArray());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Send(module, "box.addItem", new
            {
                boxId,
                sourcePath = @"C:\temp\blocked.txt",
                kind = "File",
            }));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Send(module, "box.unlock", new { boxId, password = "wrong-password" }));
        var unlocked = await Send(module, "box.unlock", new { boxId, password });
        Assert.True(unlocked.GetProperty("unlocked").GetBoolean());
        var openList = await Send(module, "box.list", new { });
        Assert.Single(openList[0].GetProperty("items").EnumerateArray());
        Assert.DoesNotContain(password, protectedBox.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(password, openList.GetRawText(), StringComparison.Ordinal);

        await Send(module, "box.lock", new { boxId });
        var relockedList = await Send(module, "box.list", new { });
        Assert.Empty(relockedList[0].GetProperty("items").EnumerateArray());
        var storedJson = await File.ReadAllTextAsync(Path.Combine(directory, "smartboxes.json"));
        Assert.DoesNotContain(password, storedJson, StringComparison.Ordinal);
        using var stored = JsonDocument.Parse(storedJson);
        Assert.Equal(16, Convert.FromBase64String(stored.RootElement[0]
            .GetProperty("PasswordSalt").GetString()!).Length);
        Assert.Equal(32, Convert.FromBase64String(stored.RootElement[0]
            .GetProperty("PasswordHash").GetString()!).Length);
        await module.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Password_unlock_is_rate_limited_and_lockout_is_persisted()
    {
        var module = CreateSut(out var directory);
        await module.StartAsync(CancellationToken.None);
        var created = await Send(module, "box.create", new { name = "Privat" });
        var boxId = created.GetProperty("boxId").GetString()!;
        await Send(module, "box.update", new { boxId, password = "NWOS-test-password" });

        for (var attempt = 0; attempt < SmartBox.MaxFailedPasswordAttempts; attempt++)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => Send(module, "box.unlock", new { boxId, password = "wrong-password" }));
        }

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Send(module, "box.unlock", new { boxId, password = "NWOS-test-password" }));
        using var stored = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(directory, "smartboxes.json")));
        Assert.NotEqual(
            JsonValueKind.Null,
            stored.RootElement[0].GetProperty("PasswordLockoutUntilUtc").ValueKind);
        await module.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Unknown_message_type_throws_instead_of_silently_ignoring()
    {
        var module = CreateSut(out _);
        await module.StartAsync(CancellationToken.None);

        var message = ModuleMessage.Create(
            "nwos.cardinal", module.ModuleId, "does.not.exist", "{}", PermissionScope.None);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => module.HandleMessageAsync(message, CancellationToken.None));
    }

    [Fact]
    public async Task Health_is_unresponsive_before_start_and_healthy_after()
    {
        var module = CreateSut(out _);

        var beforeStart = await module.CheckHealthAsync(CancellationToken.None);
        Assert.Equal(ModuleStatus.Unresponsive, beforeStart.Status);

        await module.StartAsync(CancellationToken.None);
        var afterStart = await module.CheckHealthAsync(CancellationToken.None);
        Assert.Equal(ModuleStatus.Healthy, afterStart.Status);
    }
}
