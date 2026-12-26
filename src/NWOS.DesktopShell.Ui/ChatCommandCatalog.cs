using System;
using System.Collections.Generic;
using System.Linq;

namespace NWOS.DesktopShell.Ui;

internal sealed record ChatCommandInfo(string Command, string Description);

internal static class ChatCommandCatalog
{
    public const string BlockedMessage =
        "Funktion ist noch blockiert. Bitte warte bis zur NWE-Ablössung am ende von VPT5 wir danken für ihre geduld.";

#if NWOS_INTERNAL_BUILD
    public static IReadOnlyList<ChatCommandInfo> AdminConsoleCommands { get; } = new ChatCommandInfo[]
    {
        new("/help", "Befehlsübersicht anzeigen"),
        new("/call \"Alya\"", "Chat mit Alya öffnen"),
        new("/call \"Alice\"", "Chat mit Alice öffnen"),
        new("/call \"Cardinal\"", "Chat mit Cardinal öffnen"),
        new("status", "Alya-Status abrufen"),
        new("events", "Letzte Alice-Ereignisse abrufen"),
        new("scan", "Alice-Sicherheits-Scan starten"),
        new("hide", "Funktionskanal schließen"),
        new("/workspace", "Aktuellen Arbeitsbereich anzeigen"),
        new("/workspace auto", "Arbeitsbereich automatisch finden"),
        new("/workspace \"<Pfad>\"", "Arbeitsbereich manuell setzen"),
        new("/review <ID>", "Codevorschlag anzeigen"),
        new("/abbrechen <ID>", "Codevorschlag verwerfen"),
        new("ANWENDEN <ID>", "Codevorschlag anwenden"),
        new("/safe", "Safe-Workspace-Status anzeigen"),
        new("/safe feature new <Titel> | <Beschreibung>", "Isoliertes Feature erstellen"),
        new("/safe feature list", "Isolierte Features auflisten"),
        new("/safe use <ID>", "Feature-Workspace verwenden"),
        new("/safe test <ID>", "Qualitätszyklus ausführen"),
        new("/safe publish <ID>", "Feature veröffentlichen"),
        new("/safe accept <ID>", "Feature akzeptieren"),
        new("/safe reject <ID> [Grund]", "Feature ablehnen"),
        new("/safe integrate <ID> BESTAETIGEN", "Feature nach Freigabe integrieren"),
        new("/safe feedback <ID> <Beschreibung> | <Reproduzierbarkeit>", "Fehlerbericht senden"),
        new("/safe testenv <ID>", "Isolierte Testumgebung starten"),
        new("/safe testenv stop", "Testumgebung beenden"),
        new("/safe backups", "Sicherungen auflisten"),
        new("/safe recover", "Letzten funktionsfähigen Stand wiederherstellen"),
    };

    public static IReadOnlyList<ChatCommandInfo> CaiSlashCommands { get; } = AdminConsoleCommands
        .Where(command => command.Command.StartsWith("/", StringComparison.Ordinal))
        .Concat(new[]
        {
            new ChatCommandInfo("/nwos <Auftrag>", "NWOS-Entwicklungsauftrag an Marc"),
        })
        .ToArray();
#endif

    public static IReadOnlyList<ChatCommandInfo> Filter(
        IReadOnlyList<ChatCommandInfo> commands,
        string? input)
    {
        var text = (input ?? string.Empty).TrimStart();
        if (!text.StartsWith("/", StringComparison.Ordinal))
        {
            return Array.Empty<ChatCommandInfo>();
        }

        if (text == "/")
        {
            return commands;
        }

        var withoutSlash = text[1..];
        return commands
            .Where(command =>
                command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase)
                || (!command.Command.StartsWith("/", StringComparison.Ordinal)
                    && command.Command.StartsWith(withoutSlash, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }
}
