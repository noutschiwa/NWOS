using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NWOS.Contracts;

namespace NWOS.DesktopShell.Ui;

public partial class TestEnvironmentWindow : Window
{
    private readonly CardinalClient _cardinal;
    private readonly string _featureId;
    private readonly string _featureVersion;
    private readonly string _featureTitle;
    private bool _busy;

    public TestEnvironmentWindow(
        CardinalClient cardinal,
        string featureId,
        string featureVersion,
        string featureTitle)
    {
        InitializeComponent();
        _cardinal = cardinal;
        _featureId = featureId;
        _featureVersion = featureVersion;
        _featureTitle = featureTitle;
        Title = $"NWOS TESTUMGEBUNG – {featureTitle} v{featureVersion}";
        FeatureInfoTextBlock.Text =
            $"Feature: {featureTitle}\nFeature-ID: {featureId}\nFeature-Version: v{featureVersion}\n" +
            $"Testlauf: {Environment.GetEnvironmentVariable("NWOS_TEST_RUN_ID") ?? "unbekannt"}";
        var workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left + 12, workArea.Right - Width - 16);
        Top = Math.Max(workArea.Top + 12, workArea.Bottom - 340);
    }

    private async void AcceptFeature_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        SetStatus("Akzeptiere Feature in der Testumgebung ...", isError: false);
        try
        {
            var reply = await SendCardinalCommandAsync($"/safe accept {_featureId}");
            SetStatus(reply, isError: false);
        }
        catch (Exception ex)
        {
            SetStatus("Akzeptieren fehlgeschlagen: " + ex.Message, isError: true);
        }
        finally
        {
            _busy = false;
        }
    }

    private async void ReportError_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var description = FeedbackDescriptionBox.Text.Trim();
        if (description.Length == 0)
        {
            SetStatus("Bitte eine Fehlerbeschreibung eingeben.", isError: true);
            return;
        }

        _busy = true;
        SetStatus("Sende Fehlerbericht mit Logs und Systeminfos an Cardinal ...", isError: false);
        try
        {
            var reproducible = (ReproducibleComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Unbekannt";
            var safeDescription = description.Replace("|", "/").Replace("\r", " ").Replace("\n", " ");
            if (safeDescription.Length > 1500)
            {
                safeDescription = safeDescription[..1500];
            }

            var reply = await SendCardinalCommandAsync($"/safe feedback {_featureId} {safeDescription} | {reproducible}");
            SetStatus(reply, isError: false);
            FeedbackDescriptionBox.Clear();
        }
        catch (Exception ex)
        {
            SetStatus("Fehlerbericht fehlgeschlagen: " + ex.Message, isError: true);
        }
        finally
        {
            _busy = false;
        }
    }

    private async void CloseTestEnvironment_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        SetStatus("Schließe Testumgebung ...", isError: false);
        try
        {
            await SendCardinalCommandAsync("/safe testenv stop");
        }
        catch (Exception)
        {
            // Die Testumgebung wird trotzdem beendet; Testinfos liegen bereits gespeichert vor.
        }

        Application.Current.Shutdown();
    }

    private async Task<string> SendCardinalCommandAsync(string command)
    {
        using var response = await _cardinal.CallAsync(
            "nwos.cardinal",
            "cardinal.chat",
            new
            {
                messages = new[] { new { role = "user", content = command } },
            },
            PermissionScope.None);
        if (response is null)
        {
            throw new InvalidOperationException(_cardinal.LastError ?? "Cardinal ist nicht erreichbar.");
        }

        if (response.RootElement.TryGetProperty("reply", out var replyElement)
            && replyElement.ValueKind == JsonValueKind.String)
        {
            return replyElement.GetString() ?? string.Empty;
        }

        return "Antwort von Cardinal erhalten.";
    }

    private void SetStatus(string message, bool isError)
    {
        StatusTextBlock.Text = message;
        StatusTextBlock.Foreground = new SolidColorBrush(
            isError ? Color.FromRgb(252, 165, 165) : Color.FromRgb(134, 239, 172));
    }
}
