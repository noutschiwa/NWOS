using System;
using System.IO;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NWOS.Contracts;
using NWOS.DesktopShell;
using NWOS.DeviceChanger;
using NWOS.DesktopShell.Ui.Button;
using NWOS.DesktopShell.Ui.ViewModels;
using NWOS.EngineConnect;

namespace NWOS.DesktopShell.Ui
{

    public sealed class SearchResultItem
        {
            private ImageSource? _iconImage;
            private bool _iconLoaded;

            public string Icon { get; init; } = "🔹";
            public string Title { get; init; } = string.Empty;
            public string Subtitle { get; init; } = string.Empty;
            public string Category { get; init; } = "App";
            public string? TargetPath { get; init; }
            public string? AlicePrompt { get; init; }

            [JsonIgnore]
            public ImageSource? IconImage
            {
                get
                {
                    if (!_iconLoaded)
                    {
                        if (!string.IsNullOrWhiteSpace(TargetPath))
                        {
                            _iconImage = IconHelper.GetIcon(TargetPath);
                        }
                        _iconLoaded = true;
                    }
                    return _iconImage;
                }
            }

            [JsonIgnore]
            public bool HasIcon => IconImage != null;
        }

    public sealed class AliceSuggestedAction
    {
        public string Label { get; init; } = string.Empty;
        public string Target { get; init; } = string.Empty;
        public string Action { get; init; } = string.Empty;
        public string Payload { get; init; } = string.Empty;
        public string LaunchPath { get; init; } = string.Empty;
    }

    public class AppIconItem : INotifyPropertyChanged
    {
        public string Name { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;

        private ImageSource? _iconImage;
        private bool _iconLoaded;
        private bool _isRunning;

        public void RefreshIcon()
        {
            _iconImage = null;
            _iconLoaded = false;
            OnPropertyChanged(nameof(IconImage));
            OnPropertyChanged(nameof(HasIcon));
        }

        [JsonIgnore]
        public ImageSource? IconImage
        {
            get
            {
                if (!_iconLoaded)
                {
                    _iconImage = IconHelper.GetIcon(ExecutablePath);
                    _iconLoaded = true;
                }
                return _iconImage;
            }
        }

        [JsonIgnore]
        public bool HasIcon => IconImage != null;

        [JsonIgnore]
        public bool IsRunning
        {
            get => _isRunning;
            set
            {
                if (_isRunning != value)
                {
                    _isRunning = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public partial class MainWindow : Window
    {
        private const string DesktopShellId = "nwos.desktopshell";
        private const string WidgetsId = "nwos.widgets";
        private const double TaskbarRevealHeight = 3;
        private const double EdgeActivationDistance = 8;
        private static readonly TimeSpan TaskbarHideDelay = TimeSpan.FromMilliseconds(350);
        private const int WhKeyboardLl = 13;
        private const int WmKeyDown = 0x0100;
        private const int WmKeyUp = 0x0101;
        private const int WmSysKeyDown = 0x0104;
        private const int WmSysKeyUp = 0x0105;
        private const int VkLWin = 0x5B;
        private const int VkRWin = 0x5C;
        private const int VkShift = 0x10;
        private const int VkControl = 0x11;
        private const int VkMenu = 0x12;
        private const int VkLShift = 0xA0;
        private const int VkRShift = 0xA1;
        private const int VkLControl = 0xA2;
        private const int VkRControl = 0xA3;
        private const int VkLMenu = 0xA4;
        private const int VkRMenu = 0xA5;
        private const uint LlkhfInjected = 0x10;

        private static string AppHubStoragePath => Path.Combine(
            Environment.GetEnvironmentVariable("NWOS_DATA_DIR")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NWOS"),
            "apphub.json");
        private static readonly string WindowsPinnedTaskbarPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft",
            "Internet Explorer",
            "Quick Launch",
            "User Pinned",
            "TaskBar");

        // Win32 APIs für Fensterfokus & Wiederherstellung
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnableWindow(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool enable);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(
            int idHook,
            LowLevelKeyboardProc callback,
            IntPtr module,
            uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out NativePoint point);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

        private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LowLevelKeyboardData
        {
            public uint VirtualKey;
            public uint ScanCode;
            public uint Flags;
            public uint Time;
            public UIntPtr ExtraInfo;
        }

        private const int SW_RESTORE = 9;
        private const int SW_HIDE = 0;
        private const int SW_SHOWNA = 8;
        private const int SW_MAXIMIZE = 3;

        private readonly CardinalClient _cardinal;
        private readonly DeviceProfile _deviceProfile;
        private readonly EngineConnectService _engineConnectService;
        private EngineConnectWindow? _engineConnectWindow;
        private TestEnvironmentWindow? _testEnvironmentWindow;
        private readonly ObservableCollection<IconViewModel> _icons = new();
        private readonly ObservableCollection<BoxViewModel> _boxes = new();
        private readonly Dictionary<string, SmartBoxWindow> _boxWindows = new(StringComparer.Ordinal);
        private readonly ObservableCollection<WidgetViewModel> _widgets = new();
        private readonly ObservableCollection<AppIconItem> _leftAppIcons = new();
        private readonly ObservableCollection<AppIconItem> _rightAppIcons = new();
#if NWOS_INTERNAL_BUILD
        private readonly Dictionary<string, List<ConsoleChatTurn>> _consoleChatHistory = new(StringComparer.OrdinalIgnoreCase);
#endif

        private readonly DispatcherTimer _widgetRefreshTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _appStateTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
        private readonly DispatcherTimer _pinnedShortcutsTimer = new() { Interval = TimeSpan.FromSeconds(15) };
        private readonly DispatcherTimer _taskbarPointerTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
        private readonly DispatcherTimer _windowsTaskbarGuardTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
        private readonly DispatcherTimer _appPreviewShowTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
        private readonly DispatcherTimer _appPreviewHideTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
        private readonly DispatcherTimer _appPreviewCheckTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private TaskbarThumbnailPreview? _appPreviewWindow;
        private AppIconItem? _appPreviewItem;
        private FrameworkElement? _appPreviewAnchor;
        private IntPtr _appPreviewWindowHandle;
        private bool _appPreviewPointerInsideIcon;
        private bool _appPreviewPointerInsidePreview;
        private readonly LowLevelKeyboardProc _keyboardHookCallback;
        private IntPtr _keyboardHook;
        private int _pendingWindowsKey;
        private bool _windowsKeyPending;
        private bool _windowsKeyForwarded;
        private bool _taskbarVisible = true;
        private bool _windowsTaskbarSuppressed;
        private bool _windowsTaskbarRestored;
        private int _openPopupCount;
        private DateTime _lastPointerInTaskbar = DateTime.UtcNow;
        private bool _refreshingWidgets;
        private int _lastIndexCount;

        // App-Hub Drag & Drop Felder
        private Point _dragStartPoint;
        private AppIconItem? _draggedItem;
        public ObservableCollection<AppIconItem> AppIcons { get; } = new();

        // Zone-2 Such-Cache
        private List<SearchResultItem>? _cachedStartMenuApps;
#if NWOS_INTERNAL_BUILD
        private sealed record ConsoleChatTurn(string Role, string Content);
#endif

        // 1. Parameterloser Konstruktor für den automatischen Start durch WPF (StartupUri)
        public MainWindow() : this(new CardinalClient())
        {
        }

        // 2. Hauptkonstruktor mit Cardinal-Client, App-Hub und Taskleisten-Positionierung
        public MainWindow(CardinalClient cardinal)
        {
            InitializeComponent();
            _keyboardHookCallback = KeyboardHookCallback;
            _cardinal = cardinal;
            _deviceProfile = DeviceProfileDetector.Detect(SystemParameters.PrimaryScreenWidth);
            _engineConnectService = new EngineConnectService(
                new EngineConnectSettingsStore(EngineConnectSettingsStore.ResolveDefaultDirectory()));
            Title = $"NWOS System Shell - {_deviceProfile.DisplayName}";
            ApplyDeviceProfile();
            AlyaAssistantButton.Configure(_cardinal);

            WindowStartupLocation = WindowStartupLocation.Manual;
            _taskbarPointerTimer.Tick += (_, _) => UpdateTaskbarVisibility();
            _windowsTaskbarGuardTimer.Tick += (_, _) => SuppressWindowsTaskbar();
            _appPreviewShowTimer.Tick += (_, _) => ShowAppPreviewForHoveredItem();
            _appPreviewHideTimer.Tick += (_, _) => HideAppPreviewIfPointerLeft();
            _appPreviewCheckTimer.Tick += (_, _) => CheckAppPreviewWindowStillValid();
            _pinnedShortcutsTimer.Tick += (_, _) => ImportWindowsPinnedShortcuts();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreWindowsTaskbar();
            Loaded += (_, _) =>
            {
                ApplyDeviceProfile();
                SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
                RegisterPopupTracking(this, new HashSet<DependencyObject>());
                _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardHookCallback, IntPtr.Zero, 0);
                if (_keyboardHook == IntPtr.Zero)
                {
                    Debug.WriteLine($"Windows-Tasten-Hook konnte nicht eingerichtet werden: {Marshal.GetLastWin32Error()}");
                }

                // Normale Windows-Taskleiste während der gesamten NWOS-Laufzeit vollständig deaktivieren
                _windowsTaskbarSuppressed = true;
                _windowsTaskbarRestored = false;
                SuppressWindowsTaskbar();
                _windowsTaskbarGuardTimer.Start();
                ApplyDeviceProfile();

                _taskbarPointerTimer.Start();
                _pinnedShortcutsTimer.Start();
                _ = _engineConnectService.InitializeAsync();
            };
            Closed += (_, _) =>
            {
                SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
                _taskbarPointerTimer.Stop();
                _windowsTaskbarGuardTimer.Stop();
                _appPreviewShowTimer.Stop();
                _appPreviewHideTimer.Stop();
                _appPreviewCheckTimer.Stop();
                if (_appPreviewWindow is not null)
                {
                    _appPreviewWindow.Close();
                    _appPreviewWindow = null;
                }
                _pinnedShortcutsTimer.Stop();
                RestoreWindowsTaskbar();
                _engineConnectWindow?.Close();
                _engineConnectWindow = null;
                _ = _engineConnectService.DisposeAsync();
                foreach (var boxWindow in _boxWindows.Values.ToList())
                {
                    boxWindow.Close();
                }
                _boxWindows.Clear();
                if (_keyboardHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_keyboardHook);
                    _keyboardHook = IntPtr.Zero;
                }
            };

            // App-Hub Standard-Icons laden und Prozess-Überwachung starten
            InitializeAppHub();
            AppIcons.CollectionChanged += OnAppIconsCollectionChanged;
            CenterMasterFlyout.SearchRequested += query =>
            {
                SearchBox.Text = query;
                SearchBox.Focus();
                SearchBox.CaretIndex = SearchBox.Text.Length;
            };
#if NWOS_INTERNAL_BUILD
            CenterMasterFlyout.ConsoleActionRequested = ExecuteWhitelistedConsoleActionAsync;
            CenterMasterFlyout.ConsoleTextCommandRequested = TryHandleCallChatCommand;
            CenterMasterFlyout.ChatMessageRequested = SendConsoleChatMessageAsync;
#endif
            CenterMasterFlyout.BoxMessageRequested = (action, payload) =>
                _cardinal.CallAsync(
                    DesktopShellId,
                    action,
                    payload,
                    action == "box.list"
                        ? PermissionScope.FileSystemRead
                        : PermissionScope.FileSystemWrite);
            CenterMasterFlyout.BoxMessageError = () => _cardinal.LastError;
            CenterMasterFlyout.BoxAppearanceChanged += () => _ = LoadBoxesAsync();
            CenterMasterFlyout.WidgetMessageRequested = (action, payload) =>
                _cardinal.CallAsync(
                    WidgetsId,
                    action,
                    payload,
                    action is "widget.listTypes" or "widget.list"
                        ? PermissionScope.FileSystemRead
                        : PermissionScope.FileSystemWrite);
            CenterMasterFlyout.WidgetMessageError = () => _cardinal.LastError;
            CenterMasterFlyout.WidgetsChanged += () => _ = LoadWidgetsAsync();
            CenterMasterFlyout.EngineConnectRequested += ShowEngineConnectWindow;
            _appStateTimer.Tick += (_, _) => UpdateRunningAppsState();
            _appStateTimer.Start();
            UpdateRunningAppsState();

            // Weitere ItemsSources zuweisen
            WidgetsItemsControl.ItemsSource = _widgets;

            _widgetRefreshTimer.Tick += async (_, _) => await RefreshWidgetsAsync();
            StateChanged += (_, _) =>
            {
                if (WindowState == WindowState.Minimized) _widgetRefreshTimer.Stop();
                else if (_widgets.Count > 0) _widgetRefreshTimer.Start();
            };

            Loaded += async (_, _) =>
            {
                try
                {
                    await InitializeAsync();
                }
                finally
                {
                    if (Application.Current is App app)
                    {
                        await app.FinishSplashAsync();
                    }
                    ShowTestEnvironmentWindowIfNeeded();
                }
            };
        }

        private void ShowTestEnvironmentWindowIfNeeded()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("NWOS_TEST_ENV"), "1", StringComparison.Ordinal))
            {
                return;
            }

            var featureId = Environment.GetEnvironmentVariable("NWOS_TEST_FEATURE_ID") ?? string.Empty;
            var featureVersion = Environment.GetEnvironmentVariable("NWOS_TEST_FEATURE_VERSION") ?? "unbekannt";
            var featureTitle = Environment.GetEnvironmentVariable("NWOS_TEST_FEATURE_TITLE") ?? featureId;
            if (_testEnvironmentWindow is { IsLoaded: true })
            {
                _testEnvironmentWindow.Activate();
                return;
            }

            _testEnvironmentWindow = new TestEnvironmentWindow(_cardinal, featureId, featureVersion, featureTitle);
            _testEnvironmentWindow.Closed += (_, _) => _testEnvironmentWindow = null;
            _testEnvironmentWindow.Show();
        }

        private void ShowEngineConnectWindow()
        {
            if (_engineConnectWindow is { IsLoaded: true })
            {
                _engineConnectWindow.Activate();
                return;
            }

            _engineConnectWindow = new EngineConnectWindow(_engineConnectService);
            _engineConnectWindow.Closed += (_, _) => _engineConnectWindow = null;
            _engineConnectWindow.Show();
        }

        private static bool IsWindowsTaskbarWindow(IntPtr hWnd)
        {
            var className = new StringBuilder(64);
            if (GetClassName(hWnd, className, className.Capacity) == 0)
                return false;

            var name = className.ToString();
            return name.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase);
        }

        private void SuppressWindowsTaskbar()
        {
            if (!_windowsTaskbarSuppressed || _windowsTaskbarRestored)
                return;

            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowsTaskbarWindow(hWnd))
                    return true;

                if (IsWindowVisible(hWnd))
                {
                    ShowWindow(hWnd, SW_HIDE);
                }

                if (IsWindowEnabled(hWnd))
                {
                    EnableWindow(hWnd, false);
                }

                return true;
            }, IntPtr.Zero);
        }

        private void RestoreWindowsTaskbar()
        {
            if (_windowsTaskbarRestored)
                return;

            _windowsTaskbarRestored = true;
            _windowsTaskbarSuppressed = false;

            try
            {
                EnumWindows((hWnd, _) =>
                {
                    if (!IsWindowsTaskbarWindow(hWnd))
                        return true;

                    EnableWindow(hWnd, true);
                    ShowWindow(hWnd, SW_SHOWNA);
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
                // Beim Beenden keine Ausnahme mehr auslösen
            }
        }

        private Rect GetTaskbarWorkArea()
        {
            // Während die Windows-Taskleiste deaktiviert ist, steht der komplette Bildschirm zur Verfügung
            if (_windowsTaskbarSuppressed)
            {
                return new Rect(
                    0,
                    0,
                    SystemParameters.PrimaryScreenWidth,
                    SystemParameters.PrimaryScreenHeight);
            }

            var workArea = SystemParameters.WorkArea;
            if (workArea.Width > 0 && workArea.Height > 0)
            {
                return workArea;
            }

            return new Rect(
                0,
                0,
                SystemParameters.PrimaryScreenWidth,
                SystemParameters.PrimaryScreenHeight);
        }

        private double GetTaskbarTop(bool visible)
        {
            var workArea = GetTaskbarWorkArea();
            return workArea.Bottom - (visible ? Height : TaskbarRevealHeight);
        }

        private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(SystemParameters.WorkArea)
                or nameof(SystemParameters.PrimaryScreenWidth)
                or nameof(SystemParameters.PrimaryScreenHeight)))
            {
                return;
            }

            Dispatcher.BeginInvoke(() =>
            {
                var workArea = GetTaskbarWorkArea();
                Left = workArea.Left;
                Width = Math.Max(120, workArea.Width);
                Top = GetTaskbarTop(_taskbarVisible);
            });
        }

        private void ApplyDeviceProfile()
        {
            var workArea = GetTaskbarWorkArea();
            Height = _deviceProfile.TaskbarHeight;
            Width = Math.Max(120, workArea.Width);
            Left = workArea.Left;
            Top = GetTaskbarTop(_taskbarVisible);

            var isPhone = _deviceProfile.FormFactor == DeviceFormFactor.Phone;
            var isCompact = _deviceProfile.IsCompact;
            Zone1Panel.Visibility = isPhone ? Visibility.Collapsed : Visibility.Visible;
            Zone2Panel.Visibility = Visibility.Visible;
            AppHubLeftPanel.Visibility = Visibility.Visible;
            AppHubRightPanel.Visibility = Visibility.Visible;
            Zone4Panel.Visibility = Visibility.Visible;
            Zone5Panel.Visibility = Visibility.Visible;
            MonitorButton.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;
            if (isPhone)
            {
                SearchBox.Width = 100;
                AliceSearchButton.Visibility = Visibility.Collapsed;
                WorkspaceFlyoutButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                SearchBox.Width = 150;
                AliceSearchButton.Visibility = Visibility.Visible;
                WorkspaceFlyoutButton.Visibility = Visibility.Visible;
            }
        }

        private IntPtr KeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0)
            {
                return CallNextHookEx(_keyboardHook, code, wParam, lParam);
            }

            var message = wParam.ToInt32();
            if (message is not (WmKeyDown or WmSysKeyDown or WmKeyUp or WmSysKeyUp))
            {
                return CallNextHookEx(_keyboardHook, code, wParam, lParam);
            }

            var keyData = Marshal.PtrToStructure<LowLevelKeyboardData>(lParam);
            if ((keyData.Flags & LlkhfInjected) != 0)
            {
                return CallNextHookEx(_keyboardHook, code, wParam, lParam);
            }

            var virtualKey = (int)keyData.VirtualKey;
            var isKeyDown = message is WmKeyDown or WmSysKeyDown;
            if (virtualKey is VkLWin or VkRWin)
            {
                if (isKeyDown)
                {
                    if (_windowsKeyForwarded)
                    {
                        return CallNextHookEx(_keyboardHook, code, wParam, lParam);
                    }

                    _windowsKeyPending = true;
                    _pendingWindowsKey = virtualKey;
                    return new IntPtr(1);
                }

                if (_windowsKeyForwarded)
                {
                    _windowsKeyForwarded = false;
                    _windowsKeyPending = false;
                    return CallNextHookEx(_keyboardHook, code, wParam, lParam);
                }

                if (_windowsKeyPending)
                {
                    _windowsKeyPending = false;
                    _pendingWindowsKey = 0;
                    Dispatcher.BeginInvoke(() =>
                    {
                        SetTaskbarVisible(true);
                        CenterMasterFlyout.ToggleFromSystemKey();
                    });
                    return new IntPtr(1);
                }
            }
            else if (isKeyDown && _windowsKeyPending && !IsModifierKey(virtualKey))
            {
                keybd_event((byte)_pendingWindowsKey, 0, 0, UIntPtr.Zero);
                _windowsKeyPending = false;
                _windowsKeyForwarded = true;
            }

            return CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        private static bool IsModifierKey(int virtualKey) =>
            virtualKey is VkShift or VkControl or VkMenu
                or VkLShift or VkRShift or VkLControl or VkRControl or VkLMenu or VkRMenu;

        private void UpdateTaskbarVisibility()
        {
            if (_openPopupCount > 0 || _appPreviewWindow?.IsVisible == true)
            {
                _lastPointerInTaskbar = DateTime.UtcNow;
                SetTaskbarVisible(true);
                return;
            }

            if (!GetCursorPos(out var cursorPosition))
            {
                return;
            }

            var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
            if (!transform.HasValue)
            {
                return;
            }

            var cursor = transform.Value.Transform(new Point(cursorPosition.X, cursorPosition.Y));
            var workArea = GetTaskbarWorkArea();
            var workAreaBottom = workArea.Bottom;
            var inTaskbarHorizontalRange = cursor.X >= Left && cursor.X <= Left + ActualWidth;
            var atRevealEdge = inTaskbarHorizontalRange && cursor.Y >= workAreaBottom - EdgeActivationDistance;

            if (atRevealEdge)
            {
                _lastPointerInTaskbar = DateTime.UtcNow;
                SetTaskbarVisible(true);
                return;
            }

            var insideVisibleTaskbar = _taskbarVisible
                && inTaskbarHorizontalRange
                && cursor.Y >= Top
                && cursor.Y <= workAreaBottom;
            if (insideVisibleTaskbar)
            {
                _lastPointerInTaskbar = DateTime.UtcNow;
                return;
            }

            if (_taskbarVisible && DateTime.UtcNow - _lastPointerInTaskbar >= TaskbarHideDelay)
            {
                SetTaskbarVisible(false);
            }
        }

        private void SetTaskbarVisible(bool visible)
        {
            if (_taskbarVisible == visible)
            {
                return;
            }

            _taskbarVisible = visible;
            Left = GetTaskbarWorkArea().Left;
            Top = GetTaskbarTop(visible);
        }

        private void RegisterPopupTracking(DependencyObject element, HashSet<DependencyObject> visited)
        {
            if (!visited.Add(element))
            {
                return;
            }

            if (element is System.Windows.Controls.Primitives.Popup popup)
            {
                if (popup.IsOpen)
                {
                    _openPopupCount++;
                }

                popup.Opened += (_, _) => _openPopupCount++;
                popup.Closed += (_, _) => _openPopupCount = Math.Max(0, _openPopupCount - 1);
            }

            if (element is Visual)
            {
                for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                {
                    RegisterPopupTracking(VisualTreeHelper.GetChild(element, index), visited);
                }
            }

            foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
            {
                RegisterPopupTracking(child, visited);
            }
        }

#if NWOS_INTERNAL_BUILD
        private bool TryHandleCallChatCommand(string? rawInput)
        {
            string text = (rawInput ?? string.Empty).Trim();
            if (!text.StartsWith("/call", StringComparison.OrdinalIgnoreCase)
                || (text.Length > "/call".Length && !char.IsWhiteSpace(text["/call".Length])))
            {
                return false;
            }

            string targetRaw = text["/call".Length..].Trim();
            if (targetRaw.Length >= 2
                && ((targetRaw[0] == '"' && targetRaw[^1] == '"')
                    || (targetRaw[0] == '\'' && targetRaw[^1] == '\'')))
            {
                targetRaw = targetRaw[1..^1].Trim();
            }

            switch (targetRaw.ToLowerInvariant())
            {
                case "alya":
                    CenterMasterFlyout.SetActiveChatTarget("Alya");
                    break;
                case "alice":
                    CenterMasterFlyout.SetActiveChatTarget("Alice");
                    break;
                case "cardinal":
                    CenterMasterFlyout.SetActiveChatTarget("Cardinal");
                    break;
                default:
                    CenterMasterFlyout.AddConsoleMessage(
                        "Konsole",
                        "Unbekanntes Ziel für /call. Erlaubt sind: /call \"Alya\", /call \"Alice\" oder /call \"Cardinal\".");
                    break;
            }

            return true;
        }

        private async Task<string> SendConsoleChatMessageAsync(string target, string message)
        {
            var (moduleId, action, requiredScope) = target.ToLowerInvariant() switch
            {
                "alya" => ("nwos.alya", "alya.chat", PermissionScope.NetworkGeneral),
                "alice" => ("nwos.alice", "alice.chat", PermissionScope.NetworkGeneral),
                "cardinal" => ("nwos.cardinal", "cardinal.chat", PermissionScope.None),
                _ => throw new ArgumentException("Nur Alya, Alice und Cardinal sind als Chat-Ziel freigegeben.", nameof(target)),
            };

            if (!_consoleChatHistory.TryGetValue(target, out var history))
            {
                history = new List<ConsoleChatTurn>();
                _consoleChatHistory.Add(target, history);
            }

            if (message.Length > 4000)
            {
                throw new ArgumentException("Nachrichten dürfen höchstens 4000 Zeichen lang sein.", nameof(message));
            }

            history.Add(new ConsoleChatTurn("user", message));
            if (history.Count > 20)
            {
                history.RemoveRange(0, history.Count - 20);
            }

            using var response = await _cardinal.CallAsync(
                moduleId,
                action,
                new
                {
                    messages = history.Select(turn => new { role = turn.Role, content = turn.Content }).ToArray(),
                },
                requiredScope);

            if (response is null)
            {
                history.RemoveAt(history.Count - 1);
                throw new InvalidOperationException(
                    _cardinal.LastError ?? "OpenAI-Chat konnte nicht erreicht werden.");
            }

            if (!response.RootElement.TryGetProperty("reply", out var replyElement)
                || replyElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(replyElement.GetString()))
            {
                history.RemoveAt(history.Count - 1);
                throw new InvalidDataException("Die KI-Antwort enthält keinen Nachrichtentext.");
            }

            var reply = replyElement.GetString()!;
            history.Add(new ConsoleChatTurn("assistant", reply));
            return reply;
        }

        private async Task ExecuteWhitelistedConsoleActionAsync(AllowedConsoleAction action)
        {
            string target;
            string messageType;
            object payload;
            string description;

            switch (action)
            {
                case AllowedConsoleAction.AlyaStatus:
                    target = "nwos.alya";
                    messageType = "chat.status";
                    payload = new { };
                    description = "Alya-Status";
                    break;
                case AllowedConsoleAction.AliceEvents:
                    target = "nwos.alice";
                    messageType = "alice.getRecentEvents";
                    payload = new { count = 10 };
                    description = "Alice-Ereignisse";
                    break;
                case AllowedConsoleAction.AliceScan:
                    target = "nwos.alice";
                    messageType = "alice.manualScan";
                    payload = new { };
                    description = "Alice-Sicherheits-Scan";
                    break;
                default:
                    CenterMasterFlyout.AddConsoleMessage(
                        "Konsole",
                        "Diese Aktion ist nicht freigegeben. Erlaubt: status, events, scan, hide.");
                    return;
            }

            CenterMasterFlyout.AddConsoleMessage("Konsole", $"Rufe {description} ab...");
            try
            {
                using var response = await _cardinal.CallAsync(
                    target,
                    messageType,
                    payload,
                    PermissionScope.FileSystemRead);

                CenterMasterFlyout.AddConsoleMessage(
                    action == AllowedConsoleAction.AlyaStatus ? "Alya" : "Alice",
                    response?.RootElement.ToString()
                        ?? $"Keine Antwort erhalten: {_cardinal.LastError ?? "IPC-Kanal nicht verfügbar"}.");
            }
            catch (Exception ex)
            {
                CenterMasterFlyout.AddConsoleMessage(
                    "Konsole",
                    $"{description} fehlgeschlagen: {ex.Message}");
            }
        }
#endif

        #region App-Hub Initialisierung, Persistenz & Prozess-Tracking

        private bool _deduplicatingAppIcons;
        private static readonly Dictionary<string, string?> ShortcutTargetCache = new(StringComparer.OrdinalIgnoreCase);

        private static string? TryResolveShortcutTarget(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            lock (ShortcutTargetCache)
            {
                if (ShortcutTargetCache.TryGetValue(path, out var cached))
                {
                    return cached;
                }
            }

            string? target = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType is not null)
                {
                    dynamic shell = Activator.CreateInstance(shellType)!;
                    dynamic shortcut = shell.CreateShortcut(path);
                    string resolved = shortcut.TargetPath;
                    if (!string.IsNullOrWhiteSpace(resolved))
                    {
                        target = resolved;
                    }
                }
            }
            catch (Exception)
            {
                target = null;
            }

            lock (ShortcutTargetCache)
            {
                ShortcutTargetCache[path] = target;
            }
            return target;
        }

        private static string GetAppKey(string? executablePath, string? fullName)
        {
            var normalizedPath = (executablePath ?? string.Empty).Trim().Trim('"');
            var resolved = TryResolveShortcutTarget(normalizedPath) ?? normalizedPath;
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                try
                {
                    var fileName = Path.GetFileName(resolved);
                    if (!string.IsNullOrWhiteSpace(fileName))
                    {
                        return fileName.ToLowerInvariant();
                    }
                }
                catch (ArgumentException)
                {
                }
            }

            return (fullName ?? string.Empty).Trim().ToLowerInvariant();
        }

        private static bool AreSameApp(string? pathA, string? nameA, string? pathB, string? nameB)
        {
            var keyA = GetAppKey(pathA, nameA);
            var keyB = GetAppKey(pathB, nameB);
            if (keyA.Length > 0 && string.Equals(keyA, keyB, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var trimmedNameA = (nameA ?? string.Empty).Trim();
            var trimmedNameB = (nameB ?? string.Empty).Trim();
            return trimmedNameA.Length > 0
                && string.Equals(trimmedNameA, trimmedNameB, StringComparison.OrdinalIgnoreCase);
        }

        private bool ContainsAppIcon(string executablePath, string? fullName) =>
            AppIcons.Any(existing => AreSameApp(existing.ExecutablePath, existing.FullName, executablePath, fullName));

        private bool RemoveDuplicateAppIcons()
        {
            if (AppIcons.Count < 2)
            {
                return false;
            }

            var unique = new List<AppIconItem>(AppIcons.Count);
            var duplicates = new List<AppIconItem>();
            foreach (var item in AppIcons)
            {
                var isDuplicate = unique.Any(existing =>
                    AreSameApp(existing.ExecutablePath, existing.FullName, item.ExecutablePath, item.FullName));
                if (isDuplicate)
                {
                    duplicates.Add(item);
                }
                else
                {
                    unique.Add(item);
                }
            }

            if (duplicates.Count == 0)
            {
                return false;
            }

            foreach (var duplicate in duplicates)
            {
                AppIcons.Remove(duplicate);
            }
            return true;
        }

        private void OnAppIconsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (!_deduplicatingAppIcons && e.Action == NotifyCollectionChangedAction.Add)
            {
                _deduplicatingAppIcons = true;
                try
                {
                    if (RemoveDuplicateAppIcons())
                    {
                        SaveAppHubState();
                    }
                }
                finally
                {
                    _deduplicatingAppIcons = false;
                }
            }
            RefreshAppHubHalves();
        }

        private static readonly string[] ShortcutSearchRoots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        };

        private static string? FindShortcutInKnownLocations(string shortcutPath)
        {
            var fileName = Path.GetFileName(shortcutPath);
            if (string.IsNullOrWhiteSpace(fileName)
                || !fileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            foreach (var root in ShortcutSearchRoots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                    continue;

                try
                {
                    var match = Directory.EnumerateFiles(root, fileName, SearchOption.AllDirectories)
                        .FirstOrDefault();
                    if (match is not null)
                        return match;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            return null;
        }

        private static bool TryRepairAppIconPath(AppIconItem item)
        {
            var path = (item.ExecutablePath ?? string.Empty).Trim().Trim('"');
            if (path.Length == 0 || File.Exists(path) || Directory.Exists(path))
                return false;

            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                return false;

            var found = FindShortcutInKnownLocations(path);
            if (found is null)
                return false;

            item.ExecutablePath = found;
            item.RefreshIcon();
            return true;
        }

        private static string GetProcessNameForPath(string executablePath)
        {
            var path = (executablePath ?? string.Empty).Trim().Trim('"');
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var target = TryResolveShortcutTarget(path);
                if (!string.IsNullOrWhiteSpace(target))
                {
                    path = target;
                }
            }

            return Path.GetFileNameWithoutExtension(path);
        }

        private void StartAppItem(AppIconItem item)
        {
            if (TryRepairAppIconPath(item))
            {
                SaveAppHubState();
            }

            StartAppPath(item.ExecutablePath);
        }

        private static void StartAppPath(string targetPath)
        {
            var path = (targetPath ?? string.Empty).Trim().Trim('"');
            if (path.Length == 0)
                throw new ArgumentException("Kein Startpfad vorhanden.", nameof(targetPath));

            // Fehlende Verknüpfung (z. B. alter Desktop-Pfad) in den bekannten Ordnern suchen
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && !File.Exists(path))
            {
                var found = FindShortcutInKnownLocations(path);
                if (found is not null)
                {
                    path = found;
                }
            }

            if (Path.IsPathRooted(path) && !File.Exists(path) && !Directory.Exists(path))
            {
                throw new FileNotFoundException(
                    $"Die Datei oder Verknüpfung wurde nicht gefunden: {path}",
                    path);
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                };

                if (File.Exists(path))
                {
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrWhiteSpace(dir))
                        psi.WorkingDirectory = dir;
                }

                Process.Start(psi);
            }
            catch
            {
                // Falls die Verknüpfung nicht über die Shell startet, direkt das Ziel starten
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                {
                    var target = TryResolveShortcutTarget(path);
                    if (!string.IsNullOrWhiteSpace(target) && File.Exists(target))
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = target,
                            WorkingDirectory = Path.GetDirectoryName(target) ?? string.Empty,
                            UseShellExecute = true
                        });
                        return;
                    }
                }

                // Fallback über explorer.exe (löst UWP-/Shell-Links zuverlässig wie ein Doppelklick auf dem Desktop)
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true
                });
            }
        }

        private void PinSearchResultToAppHub_Click(object sender, RoutedEventArgs e)
                {
                    SearchResultItem? item = null;

                    if (sender is MenuItem { Tag: SearchResultItem taggedItem })
                    {
                        item = taggedItem;
                    }
                    else if (sender is MenuItem { DataContext: SearchResultItem dcItem })
                    {
                        item = dcItem;
                    }
                    else if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement { Tag: SearchResultItem targetItem } } })
                    {
                        item = targetItem;
                    }

                    if (item == null || string.IsNullOrWhiteSpace(item.TargetPath))
                    {
                        MessageBox.Show("Dieser Eintrag besitzt keinen startbaren Pfad zum Anheften.",
                            "NWOS App-Hub", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }

                    bool alreadyPinned = ContainsAppIcon(item.TargetPath, item.Title);

                    if (alreadyPinned)
                    {
                        MessageBox.Show($"\"{item.Title}\" ist bereits im App-Hub angeheftet.",
                            "NWOS App-Hub", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }

                    string cleanTitle = item.Title.Trim();
                    string shortLabel = cleanTitle.Length >= 2
                        ? cleanTitle[..2].ToUpperInvariant()
                        : cleanTitle.ToUpperInvariant();

                    AppIcons.Add(new AppIconItem
                    {
                        Name = shortLabel,
                        FullName = cleanTitle,
                        ExecutablePath = item.TargetPath
                    });

                    SaveAppHubState();
                    UpdateRunningAppsState();
                }


        private void InitializeAppHub()
        {
            var hasSavedState = LoadAppHubState();
            var importedPins = ImportWindowsPinnedShortcuts();
            if (!hasSavedState && importedPins == 0)
            {
                // Standard-Apps nur beim allerersten Start anlegen
                AppIcons.Add(new AppIconItem { Name = "📁", FullName = "Explorer", ExecutablePath = "explorer.exe" });
                AppIcons.Add(new AppIconItem { Name = "🌐", FullName = "Microsoft Edge", ExecutablePath = "msedge.exe" });
                AppIcons.Add(new AppIconItem { Name = "💻", FullName = "Eingabeaufforderung", ExecutablePath = "cmd.exe" });
                AppIcons.Add(new AppIconItem { Name = "📝", FullName = "Editor", ExecutablePath = "notepad.exe" });

                SaveAppHubState();
            }

            AppHubLeftItemsControl.ItemsSource = _leftAppIcons;
            AppHubRightItemsControl.ItemsSource = _rightAppIcons;
            RefreshAppHubHalves();
        }

        private int ImportWindowsPinnedShortcuts()
        {
            if (!Directory.Exists(WindowsPinnedTaskbarPath))
            {
                return 0;
            }

            var importedCount = 0;
            try
            {
                foreach (var shortcutPath in Directory.EnumerateFiles(
                             WindowsPinnedTaskbarPath,
                             "*.lnk",
                             SearchOption.TopDirectoryOnly)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    var appName = Path.GetFileNameWithoutExtension(shortcutPath);
                    if (string.IsNullOrWhiteSpace(appName)
                        || ContainsAppIcon(shortcutPath, appName))
                    {
                        continue;
                    }

                    AppIcons.Add(new AppIconItem
                    {
                        Name = appName.Length >= 2 ? appName[..2].ToUpperInvariant() : appName.ToUpperInvariant(),
                        FullName = appName,
                        ExecutablePath = shortcutPath,
                    });
                    importedCount++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Windows-Taskleistenverknüpfungen konnten nicht eingelesen werden: {ex.Message}");
                return 0;
            }

            if (importedCount > 0)
            {
                SaveAppHubState();
                UpdateRunningAppsState();
            }

            return importedCount;
        }

        private void RefreshAppHubHalves()
        {
            _leftAppIcons.Clear();
            _rightAppIcons.Clear();
            var splitIndex = (AppIcons.Count + 1) / 2;
            for (var index = 0; index < AppIcons.Count; index++)
            {
                (index < splitIndex ? _leftAppIcons : _rightAppIcons).Add(AppIcons[index]);
            }
        }

        private void SaveAppHubState()
        {
            try
            {
                string? directory = Path.GetDirectoryName(AppHubStoragePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(AppIcons, options);
                File.WriteAllText(AppHubStoragePath, json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Fehler beim Speichern des App-Hubs: {ex.Message}");
            }
        }

        private bool LoadAppHubState()
        {
            try
            {
                if (!File.Exists(AppHubStoragePath))
                    return false;

                string json = File.ReadAllText(AppHubStoragePath);
                var savedItems = JsonSerializer.Deserialize<List<AppIconItem>>(json);

                if (savedItems != null && savedItems.Count > 0)
                {
                    var removedDuplicates = false;
                    var repairedPaths = false;
                    _deduplicatingAppIcons = true;
                    try
                    {
                        AppIcons.Clear();
                        foreach (var item in savedItems)
                        {
                            if (TryRepairAppIconPath(item))
                            {
                                repairedPaths = true;
                            }
                            if (ContainsAppIcon(item.ExecutablePath, item.FullName))
                            {
                                removedDuplicates = true;
                                continue;
                            }
                            AppIcons.Add(item);
                        }
                    }
                    finally
                    {
                        _deduplicatingAppIcons = false;
                    }

                    if (removedDuplicates || repairedPaths)
                    {
                        SaveAppHubState();
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Fehler beim Laden des App-Hubs: {ex.Message}");
            }

            return false;
        }

        private void UpdateRunningAppsState()
        {
            if (AppIcons.Count == 0) return;

            var allProcesses = Process.GetProcesses();
            try
            {
                var runningProcessNames = new HashSet<string>(
                    allProcesses.Select(p => p.ProcessName),
                    StringComparer.OrdinalIgnoreCase);

                // Für explorer.exe prüfen, ob tatsächlich ein sichtbares Explorer-Fenster offen ist
                bool hasOpenExplorerWindow = allProcesses.Any(p =>
                    p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
                    p.MainWindowHandle != IntPtr.Zero &&
                    !string.IsNullOrWhiteSpace(p.MainWindowTitle));

                foreach (var item in AppIcons)
                {
                    string processName = GetProcessNameForPath(item.ExecutablePath);
                    if (string.IsNullOrWhiteSpace(processName))
                    {
                        item.IsRunning = false;
                        continue;
                    }

                    if (processName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                    {
                        item.IsRunning = hasOpenExplorerWindow;
                    }
                    else
                    {
                        item.IsRunning = runningProcessNames.Contains(processName);
                    }
                }
            }
            finally
            {
                foreach (var p in allProcesses)
                {
                    p.Dispose();
                }
            }
        }

        private bool TryBringProcessToFront(string executablePath)
        {
            string processName = GetProcessNameForPath(executablePath);
            if (string.IsNullOrWhiteSpace(processName))
                return false;

            var processes = Process.GetProcessesByName(processName);
            try
            {
                var targetProcess = processes.FirstOrDefault(p =>
                    p.MainWindowHandle != IntPtr.Zero &&
                    (!processName.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                     !string.IsNullOrWhiteSpace(p.MainWindowTitle)));

                if (targetProcess != null)
                {
                    IntPtr hWnd = targetProcess.MainWindowHandle;

                    if (IsIconic(hWnd))
                    {
                        ShowWindow(hWnd, SW_RESTORE);
                    }

                    SetForegroundWindow(hWnd);
                    return true;
                }
            }
            finally
            {
                foreach (var p in processes)
                {
                    p.Dispose();
                }
            }

            return false;
        }

        #endregion

        #region Taskbar Zone Actions (Alya, Zone-2 Suche & Monitor)

        private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
        {
            RefreshSearchDropdown();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshSearchDropdown();
        }

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var firstItem = SearchResultsItemsControl.Items.OfType<SearchResultItem>().FirstOrDefault();
                if (firstItem != null)
                {
                    ExecuteSearchResult(firstItem);
                }
            }
            else if (e.Key == Key.Escape)
            {
                SearchResultsPopup.IsOpen = false;
            }
        }

        private async void AliceSearchButton_Click(object sender, RoutedEventArgs e)
        {
            string query = SearchBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(query))
            {
                await StartAliceSecurityScanAsync();
                return;
            }

            ExecuteSearchResult(new SearchResultItem
            {
                Icon = "🔍",
                Title = $"Alice fragen: \"{query}\"",
                Subtitle = "Anfrage an Alice / NWOS übergeben",
                Category = "Alice",
                AlicePrompt = query
            });
        }

        private async Task StartAliceSecurityScanAsync()
        {
            SearchResultsPopup.IsOpen = true;
            AliceResponseBorder.Visibility = Visibility.Visible;
            AliceResponseTextBlock.Text = "Alice startet den manuellen Software- und Viren-Scan...";
            AliceActionButtonsControl.ItemsSource = null;
            SearchStatusTextBlock.Text = "Alice-Sicherheits-Scan läuft";

            try
            {
                using var doc = await _cardinal.CallAsync(
                    "nwos.alice",
                    "alice.manualScan",
                    new { },
                    PermissionScope.FileSystemRead);

                AliceResponseTextBlock.Text = doc is null
                    ? $"Alice konnte den Sicherheits-Scan nicht starten: {_cardinal.LastError}"
                    : doc.RootElement.ToString();
                SearchStatusTextBlock.Text = doc is null
                    ? "Alice-Sicherheits-Scan nicht verfügbar"
                    : "Alice-Sicherheits-Scan abgeschlossen";
            }
            catch (Exception ex)
            {
                AliceResponseTextBlock.Text = $"Alice-Scan fehlgeschlagen: {ex.Message}";
                SearchStatusTextBlock.Text = "Alice-Sicherheits-Scan fehlgeschlagen";
            }
        }

        private void RefreshSearchDropdown()
        {
            AliceResponseBorder.Visibility = Visibility.Collapsed;
            AliceActionButtonsControl.ItemsSource = null;

            string query = SearchBox.Text.Trim();
            var items = new List<SearchResultItem>();

            if (!string.IsNullOrWhiteSpace(query))
            {
                items.Add(new SearchResultItem
                {
                    Icon = "🔍",
                    Title = $"Mit Alice suchen: \"{query}\"",
                    Subtitle = "KI-Suche & Systembefehl ausführen",
                    Category = "Alice",
                    AlicePrompt = query
                });

                SearchStatusTextBlock.Text = $"Treffer für \"{query}\"";
            }
            else
            {
                SearchStatusTextBlock.Text = "Schnellzugriffe & Alice";
            }

            var quickActions = new List<SearchResultItem>
            {
                new() { Icon = "📊", Title = "System Monitor", Subtitle = "Auslastung & Prozesse öffnen", Category = "System", TargetPath = "taskmgr.exe" },
                new() { Icon = "⚙️", Title = "Windows-Einstellungen", Subtitle = "Systemkonfiguration öffnen", Category = "System", TargetPath = "ms-settings:" },
                new() { Icon = "📁", Title = "Explorer", Subtitle = "Dateisystem durchsuchen", Category = "App", TargetPath = "explorer.exe" }
            };

            _cachedStartMenuApps ??= LoadStartMenuShortcuts();

            var candidates = quickActions.Concat(_cachedStartMenuApps);
            if (!string.IsNullOrWhiteSpace(query))
            {
                candidates = candidates
                    .Where(x =>
                        x.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        x.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x => x.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(x => x.Title.Length)
                    .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase);
            }

            items.AddRange(candidates.Take(8));

            SearchResultsItemsControl.ItemsSource = items;
            SearchResultsPopup.IsOpen = SearchBox.IsFocused || !string.IsNullOrWhiteSpace(query);
        }

        private static void StartShortcutOrTarget(string targetPath)
        {
            StartAppPath(targetPath);
        }

        private static List<SearchResultItem> LoadStartMenuShortcuts()
        {
            var results = new List<SearchResultItem>();
            var folders = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            };

            foreach (var rootFolder in folders.Where(Directory.Exists))
            {
                foreach (var file in EnumerateFilesSafe(rootFolder, "*.lnk"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name) ||
                        name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Deinstall", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Readme", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Hilfe", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string parentFolder = Path.GetFileName(Path.GetDirectoryName(file) ?? string.Empty);
                    string subtitle = string.IsNullOrWhiteSpace(parentFolder) ||
                                      parentFolder.Equals("Programs", StringComparison.OrdinalIgnoreCase)
                        ? "Startmenü-Verknüpfung"
                        : $"Startmenü • {parentFolder}";

                    results.Add(new SearchResultItem
                    {
                        Icon = "🚀",
                        Title = name,
                        Subtitle = subtitle,
                        Category = "App",
                        TargetPath = file
                    });
                }
            }

            return results
                .GroupBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static IEnumerable<string> EnumerateFilesSafe(string rootPath, string searchPattern)
        {
            var pending = new Stack<string>();
            pending.Push(rootPath);

            while (pending.Count > 0)
            {
                string currentDir = pending.Pop();

                string[] files;
                try
                {
                    files = Directory.GetFiles(currentDir, searchPattern);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                    yield return file;

                try
                {
                    foreach (var subDir in Directory.GetDirectories(currentDir))
                        pending.Push(subDir);
                }
                catch
                {
                    // Geschützte Unterordner überspringen
                }
            }
        }

        private void SearchResultItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button { Tag: SearchResultItem item })
            {
                ExecuteSearchResult(item);
            }
        }

        private async void ExecuteSearchResult(SearchResultItem item)
        {
            if (!string.IsNullOrWhiteSpace(item.AlicePrompt))
            {
                await SendQueryToAliceAsync(item.AlicePrompt);
                return;
            }

            SearchResultsPopup.IsOpen = false;
            AliceResponseBorder.Visibility = Visibility.Collapsed;

            if (!string.IsNullOrWhiteSpace(item.TargetPath))
            {
                try
                {
                    StartShortcutOrTarget(item.TargetPath);
                    SearchBox.Clear();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Konnte \"{item.Title}\" nicht starten:\n{ex.Message}",
                        "NWOS Suche", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private async Task SendQueryToAliceAsync(string query)
        {
            SearchResultsPopup.IsOpen = true;
            AliceResponseBorder.Visibility = Visibility.Visible;
            AliceResponseTextBlock.Text = "Alice verarbeitet Anfrage...";
            AliceActionButtonsControl.ItemsSource = null;
            SearchStatusTextBlock.Text = $"Alice-Anfrage: \"{query}\"";

            try
            {
                using var doc = await _cardinal.CallAsync(
                    "nwos.alice",
                    "search",
                    new { query },
                    PermissionScope.FileSystemRead);

                if (doc is null)
                {
                    AliceResponseTextBlock.Text = "Keine Antwort von Alice erhalten.";
                    return;
                }

                ApplyAliceResponseElement(doc.RootElement);
            }
            catch (Exception ex)
            {
                AliceResponseTextBlock.Text = $"IPC-Fehler zu Alice: {ex.Message}";
            }
        }

        private void ApplyAliceResponseElement(JsonElement root)
        {
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("result", out var resProp) && resProp.ValueKind == JsonValueKind.String)
                {
                    TryParseStructuredAliceJson(resProp.GetString() ?? string.Empty);
                    return;
                }

                if (root.TryGetProperty("response", out var respProp) && respProp.ValueKind == JsonValueKind.String)
                {
                    TryParseStructuredAliceJson(respProp.GetString() ?? string.Empty);
                    return;
                }
            }

            if (root.ValueKind == JsonValueKind.String)
            {
                TryParseStructuredAliceJson(root.GetString() ?? string.Empty);
                return;
            }

            AliceResponseTextBlock.Text = root.ToString();
        }

        private void TryParseStructuredAliceJson(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText))
            {
                AliceResponseTextBlock.Text = "Keine Antwort von Alice erhalten.";
                return;
            }

            try
            {
                using var innerDoc = JsonDocument.Parse(rawText);
                var obj = innerDoc.RootElement;

                string message = obj.TryGetProperty("message", out var msgProp) && msgProp.ValueKind == JsonValueKind.String
                    ? (msgProp.GetString() ?? rawText)
                    : rawText;

                AliceResponseTextBlock.Text = message;

                var actions = new List<AliceSuggestedAction>();
                if (obj.TryGetProperty("actions", out var actionsProp) && actionsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var act in actionsProp.EnumerateArray())
                    {
                        actions.Add(new AliceSuggestedAction
                        {
                            Label = act.TryGetProperty("label", out var l) ? (l.GetString() ?? "Aktion") : "Aktion",
                            Target = act.TryGetProperty("target", out var t) ? (t.GetString() ?? string.Empty) : string.Empty,
                            Action = act.TryGetProperty("action", out var a) ? (a.GetString() ?? string.Empty) : string.Empty,
                            Payload = act.TryGetProperty("payload", out var p) ? (p.GetString() ?? "{}") : "{}",
                            LaunchPath = act.TryGetProperty("launchPath", out var lp) ? (lp.GetString() ?? string.Empty) : string.Empty
                        });
                    }
                }

                AliceActionButtonsControl.ItemsSource = actions.Count > 0 ? actions : null;
            }
            catch (JsonException)
            {
                AliceResponseTextBlock.Text = rawText;
                AliceActionButtonsControl.ItemsSource = null;
            }
        }

        private async void AliceActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button { Tag: AliceSuggestedAction actionItem })
                return;

            try
            {
                if (!string.IsNullOrWhiteSpace(actionItem.LaunchPath))
                {
                    StartShortcutOrTarget(actionItem.LaunchPath);
                    SearchResultsPopup.IsOpen = false;
                    SearchBox.Clear();
                    return;
                }

                if (!string.IsNullOrWhiteSpace(actionItem.Target) && !string.IsNullOrWhiteSpace(actionItem.Action))
                {
                    AliceResponseTextBlock.Text = $"Führe \"{actionItem.Label}\" aus...";
                    AliceActionButtonsControl.ItemsSource = null;

                    using var doc = await _cardinal.CallAsync(
                        actionItem.Target,
                        actionItem.Action,
                        new { query = actionItem.Payload },
                        PermissionScope.FileSystemRead);

                    AliceResponseTextBlock.Text = doc != null
                        ? doc.RootElement.ToString()
                        : "Aktion abgeschlossen.";
                }
            }
            catch (Exception ex)
            {
                AliceResponseTextBlock.Text = $"Fehler bei Aktion: {ex.Message}";
            }
        }

        private void MonitorButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("taskmgr.exe")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Task Manager konnte nicht geöffnet werden: {ex.Message}", "NWOS Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        #endregion

        private void UpdateConnectionState()
                {
                    Title = _cardinal.LastError is null
                        ? "NWOS System Shell — mit Cardinal verbunden"
                        : $"NWOS System Shell — NICHT verbunden ({_cardinal.LastError})";
                }

                private async Task LoadIconsAsync()
                {
                    var states = new Dictionary<string, bool>();
                    using (var doc = await _cardinal.CallAsync(DesktopShellId, "icon.listStates", new { }, PermissionScope.FileSystemRead))
                    {
                        if (doc is not null)
                        {
                            foreach (var prop in doc.RootElement.EnumerateObject())
                                states[prop.Name] = prop.Value.GetBoolean();
                        }
                    }

                    var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    List<string> entries;
                    try { entries = Directory.EnumerateFileSystemEntries(desktop).OrderBy(p => p).ToList(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

                    _icons.Clear();
                    foreach (var path in entries)
                    {
                        var iconId = path.ToLowerInvariant();
                        _icons.Add(new IconViewModel(iconId, Path.GetFileNameWithoutExtension(path), path,
                            states.GetValueOrDefault(iconId, true)));
                    }
                }

                private async Task LoadBoxesAsync()
                {
                    using var doc = await _cardinal.CallAsync(DesktopShellId, "box.list", new { }, PermissionScope.FileSystemRead);
                    if (doc is null) return;

                    _boxes.Clear();
                    foreach (var boxWindow in _boxWindows.Values.ToList())
                    {
                        boxWindow.Close();
                    }
                    _boxWindows.Clear();
                    var boxIndex = 0;
                    foreach (var box in doc.RootElement.EnumerateArray())
                    {
                        var opacity = box.TryGetProperty("opacity", out var opacityValue)
                            && opacityValue.TryGetDouble(out var savedOpacity)
                                ? savedOpacity
                                : 0.85;
                        var isCollapsed = box.TryGetProperty("isCollapsed", out var collapsedValue)
                            && collapsedValue.ValueKind == JsonValueKind.True;
                        var tintColor = box.TryGetProperty("tintColor", out var tintValue)
                            && tintValue.ValueKind == JsonValueKind.String
                                ? tintValue.GetString()
                                : null;
                        var iconSize = box.TryGetProperty("iconSize", out var iconSizeValue)
                            && iconSizeValue.TryGetInt32(out var savedIconSize)
                                ? savedIconSize
                                : 48;
                        var displayMode = box.TryGetProperty("displayMode", out var modeValue)
                            && modeValue.TryGetInt32(out var mode)
                                ? mode switch
                                {
                                    1 => "static",
                                    2 => "click",
                                    3 => "collapsed",
                                    _ => "hover",
                                }
                                : "hover";
                        if (displayMode == "static") isCollapsed = false;
                        if (displayMode == "collapsed") isCollapsed = true;
                        var positionX = box.TryGetProperty("positionX", out var positionXValue)
                            && positionXValue.TryGetInt32(out var savedPositionX)
                                ? savedPositionX
                                : 0;
                        var positionY = box.TryGetProperty("positionY", out var positionYValue)
                            && positionYValue.TryGetInt32(out var savedPositionY)
                                ? savedPositionY
                                : 0;
                        var hasSavedPosition = box.TryGetProperty("hasSavedPosition", out var savedPositionValue)
                            && savedPositionValue.ValueKind == JsonValueKind.True;
                        var hasPassword = box.TryGetProperty("hasPassword", out var passwordValue)
                            && passwordValue.ValueKind == JsonValueKind.True;
                        var isLocked = box.TryGetProperty("isLocked", out var lockedValue)
                            && lockedValue.ValueKind == JsonValueKind.True;
                        var vm = new BoxViewModel(
                            box.GetProperty("boxId").GetString()!,
                            box.GetProperty("name").GetString()!,
                            opacity,
                            isCollapsed,
                            tintColor,
                            iconSize,
                            displayMode,
                            hasPassword,
                            isLocked,
                            positionX,
                            positionY);
                        foreach (var item in box.GetProperty("items").EnumerateArray())
                        {
                            var parsedItem = ParseBoxItem(item);
                            if (parsedItem is not null)
                            {
                                vm.Items.Add(new BoxItemViewModel(parsedItem));
                            }
                        }
                        _boxes.Add(vm);

                        var window = new SmartBoxWindow(
                            vm,
                            SaveBoxCollapsedStateAsync,
                            SaveBoxPositionAsync,
                            UnlockBoxAsync,
                            LockBoxAsync,
                            AddBoxItemAsync,
                            RemoveBoxItemAsync,
                            (action, payload) => _cardinal.CallAsync(
                                DesktopShellId,
                                action,
                                payload,
                                action == "box.list"
                                    ? PermissionScope.FileSystemRead
                                    : PermissionScope.FileSystemWrite),
                            () => _cardinal.LastError,
                            DeleteBoxAsync);
                        var workArea = SystemParameters.WorkArea;
                        var column = boxIndex / 3;
                        var row = boxIndex % 3;
                        window.Left = !hasSavedPosition
                            ? Math.Min(workArea.Left + 24 + column * 310, workArea.Right - window.Width)
                            : Math.Clamp(positionX, workArea.Left, workArea.Right - window.Width);
                        window.Top = !hasSavedPosition
                            ? workArea.Top + 80 + row * 190
                            : Math.Clamp(positionY, workArea.Top, workArea.Bottom - 44);
                        _boxWindows[vm.BoxId] = window;
                        window.Closed += (_, _) =>
                        {
                            _boxWindows.Remove(vm.BoxId);
                            _boxes.Remove(vm);
                        };
                        window.Show();
                        boxIndex++;
                    }
                }

                private async Task<bool> SaveBoxCollapsedStateAsync(string boxId, bool isCollapsed)
                {
                    using var response = await _cardinal.CallAsync(
                        DesktopShellId,
                        "box.update",
                        new { boxId, isCollapsed },
                        PermissionScope.FileSystemWrite);
                    return response is not null;
                }

                private async Task<bool> SaveBoxPositionAsync(string boxId, int positionX, int positionY)
                {
                    using var response = await _cardinal.CallAsync(
                        DesktopShellId,
                        "box.update",
                        new { boxId, positionX, positionY },
                        PermissionScope.FileSystemWrite);
                    return response is not null;
                }

                private async Task<IReadOnlyList<BoxItemData>?> UnlockBoxAsync(string boxId, string password)
                {
                    using var unlocked = await _cardinal.CallAsync(
                        DesktopShellId,
                        "box.unlock",
                        new { boxId, password },
                        PermissionScope.FileSystemWrite);
                    if (unlocked is null)
                    {
                        return null;
                    }

                    using var boxes = await _cardinal.CallAsync(
                        DesktopShellId,
                        "box.list",
                        new { },
                        PermissionScope.FileSystemRead);
                    if (boxes is null)
                    {
                        await LockBoxAsync(boxId);
                        return null;
                    }

                    foreach (var box in boxes.RootElement.EnumerateArray())
                    {
                        if (box.GetProperty("boxId").GetString() != boxId)
                        {
                            continue;
                        }

                        return box.GetProperty("items")
                            .EnumerateArray()
                            .Select(ParseBoxItem)
                            .Where(item => item is not null)
                            .Select(item => item!)
                            .ToArray();
                    }

                    await LockBoxAsync(boxId);
                    return null;
                }

                private async Task<bool> LockBoxAsync(string boxId)
                {
                    using var response = await _cardinal.CallAsync(
                        DesktopShellId,
                        "box.lock",
                        new { boxId },
                        PermissionScope.FileSystemWrite);
                    return response is not null;
                }

                private async Task<bool> DeleteBoxAsync(string boxId)
                {
                    using var response = await _cardinal.CallAsync(
                        DesktopShellId,
                        "box.delete",
                        new { boxId },
                        PermissionScope.FileSystemWrite);
                    return response is not null;
                }

                private async Task<BoxItemData?> AddBoxItemAsync(string boxId, string sourcePath, BoxItemKind kind)
                {
                    using var response = await _cardinal.CallAsync(
                        DesktopShellId,
                        "box.addItem",
                        new { boxId, sourcePath, kind = kind.ToString() },
                        PermissionScope.FileSystemWrite);
                    return response is null ? null : ParseBoxItem(response.RootElement);
                }

                private async Task<bool> RemoveBoxItemAsync(string boxId, string itemId)
                {
                    using var response = await _cardinal.CallAsync(
                        DesktopShellId,
                        "box.removeItem",
                        new { boxId, itemId },
                        PermissionScope.FileSystemWrite);
                    return response is not null
                        && response.RootElement.TryGetProperty("removed", out var removed)
                        && removed.ValueKind == JsonValueKind.True;
                }

                private static BoxItemData? ParseBoxItem(JsonElement item)
                {
                    if (!item.TryGetProperty("sourcePath", out var sourcePathValue)
                        || sourcePathValue.ValueKind != JsonValueKind.String)
                    {
                        return null;
                    }

                    var sourcePath = sourcePathValue.GetString();
                    if (string.IsNullOrWhiteSpace(sourcePath))
                    {
                        return null;
                    }

                    var itemId = item.TryGetProperty("itemId", out var itemIdValue)
                        && itemIdValue.ValueKind == JsonValueKind.String
                            ? itemIdValue.GetString()
                            : null;
                    if (string.IsNullOrWhiteSpace(itemId))
                    {
                        itemId = Guid.NewGuid().ToString("N");
                    }

                    return new BoxItemData(itemId, sourcePath, ParseBoxItemKind(item, sourcePath));
                }

                private static BoxItemKind ParseBoxItemKind(JsonElement item, string sourcePath)
                {
                    if (item.TryGetProperty("kind", out var kindValue))
                    {
                        if (kindValue.ValueKind == JsonValueKind.Number
                            && kindValue.TryGetInt32(out var numericKind)
                            && Enum.IsDefined(typeof(BoxItemKind), numericKind))
                        {
                            return (BoxItemKind)numericKind;
                        }

                        if (kindValue.ValueKind == JsonValueKind.String
                            && Enum.TryParse<BoxItemKind>(kindValue.GetString(), ignoreCase: true, out var parsedKind))
                        {
                            return parsedKind;
                        }
                    }

                    if (Directory.Exists(sourcePath))
                    {
                        return BoxItemKind.Folder;
                    }

                    var extension = Path.GetExtension(sourcePath);
                    if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
                    {
                        return BoxItemKind.Shortcut;
                    }

                    return BoxItemKind.File;
                }

                private async Task LoadWidgetsAsync()
                {
                    var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
                    using (var types = await _cardinal.CallAsync(
                        WidgetsId,
                        "widget.listTypes",
                        new { },
                        PermissionScope.FileSystemRead))
                    {
                        if (types is not null)
                        {
                            foreach (var type in types.RootElement.EnumerateArray())
                            {
                                if (!type.TryGetProperty("widgetTypeId", out var typeIdValue)
                                    || !type.TryGetProperty("displayName", out var displayNameValue))
                                {
                                    continue;
                                }

                                var typeId = typeIdValue.GetString();
                                var displayName = displayNameValue.GetString();
                                if (!string.IsNullOrWhiteSpace(typeId) && !string.IsNullOrWhiteSpace(displayName))
                                {
                                    displayNames[typeId] = displayName;
                                }
                            }
                        }
                    }

                    using var doc = await _cardinal.CallAsync(WidgetsId, "widget.list", new { }, PermissionScope.FileSystemRead);
                    if (doc is null)
                    {
                        return;
                    }

                    _widgets.Clear();
                    foreach (var w in doc.RootElement.EnumerateArray())
                    {
                        var widgetTypeId = w.GetProperty("widgetTypeId").GetString()!;
                        displayNames.TryGetValue(widgetTypeId, out var displayName);
                        _widgets.Add(new WidgetViewModel(
                            w.GetProperty("instanceId").GetString()!,
                            widgetTypeId,
                            displayName));
                    }

                    if (_widgets.Count > 0)
                    {
                        if (WindowState != WindowState.Minimized)
                        {
                            _widgetRefreshTimer.Start();
                        }
                    }
                    else
                    {
                        _widgetRefreshTimer.Stop();
                    }
                }

                private async void RemoveWidget_Click(object sender, RoutedEventArgs e)
                {
                    if (sender is not FrameworkElement { Tag: string instanceId })
                    {
                        return;
                    }

                    try
                    {
                        using var response = await _cardinal.CallAsync(
                            WidgetsId,
                            "widget.remove",
                            new { instanceId },
                            PermissionScope.FileSystemWrite);
                        if (response is null)
                        {
                            Debug.WriteLine($"Widget konnte nicht entfernt werden. {_cardinal.LastError}".Trim());
                            return;
                        }

                        var widget = _widgets.FirstOrDefault(item => item.InstanceId == instanceId);
                        if (widget is not null)
                        {
                            _widgets.Remove(widget);
                        }
                        if (_widgets.Count == 0)
                        {
                            _widgetRefreshTimer.Stop();
                        }
                    }
                    catch (Exception error)
                    {
                        Debug.WriteLine($"Widget konnte nicht entfernt werden: {error.Message}");
                    }
                }

                private void RemoveAppIcon_Click(object sender, RoutedEventArgs e)
                {
                    if (sender is MenuItem menuItem && menuItem.DataContext is AppIconItem item && AppIcons.Remove(item))
                        SaveAppHubState();
                }

                private void OpenNewInstance_Click(object sender, RoutedEventArgs e)
                {
                    if (sender is MenuItem menuItem && menuItem.DataContext is AppIconItem item)
                    {
                        try
                        {
                            StartAppItem(item);
                            UpdateRunningAppsState();
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show($"Neues Fenster für '{item.FullName}' konnte nicht geöffnet werden: {ex.Message}",
                                "NWOS App-Hub", MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                    }
                }

                private void CloseApp_Click(object sender, RoutedEventArgs e)
                {
                    if (sender is MenuItem menuItem && menuItem.DataContext is AppIconItem item)
                    {
                        CloseAppItem(item);
                    }
                }

        private void CloseAppItem(AppIconItem item)
        {
            string processName = GetProcessNameForPath(item.ExecutablePath);
            if (string.IsNullOrWhiteSpace(processName)) return;

            var processes = Process.GetProcessesByName(processName);
            try
            {
                foreach (var p in processes)
                {
                    if (processName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                    {
                        if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle))
                            p.CloseMainWindow();
                        continue;
                    }
                    if (!p.CloseMainWindow()) p.Kill();
                }
                UpdateRunningAppsState();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"'{item.FullName}' konnte nicht beendet werden: {ex.Message}",
                    "NWOS App-Hub", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                foreach (var p in processes) p.Dispose();
            }
        }

        private static IntPtr FindMainWindowHandleForApp(AppIconItem item)
        {
            var processName = GetProcessNameForPath(item.ExecutablePath);
            if (string.IsNullOrWhiteSpace(processName))
                return IntPtr.Zero;

            var processes = Process.GetProcessesByName(processName);
            try
            {
                IntPtr fallback = IntPtr.Zero;
                foreach (var process in processes)
                {
                    IntPtr handle;
                    string title;
                    try
                    {
                        handle = process.MainWindowHandle;
                        title = process.MainWindowTitle;
                    }
                    catch (InvalidOperationException)
                    {
                        continue;
                    }

                    if (handle == IntPtr.Zero)
                        continue;

                    if (processName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                        && string.IsNullOrWhiteSpace(title))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(title))
                        return handle;

                    if (fallback == IntPtr.Zero)
                        fallback = handle;
                }

                return fallback;
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }

        private TaskbarThumbnailPreview EnsureAppPreviewWindow()
        {
            if (_appPreviewWindow is not null)
                return _appPreviewWindow;

            var preview = new TaskbarThumbnailPreview();
            preview.CloseRequested += () =>
            {
                var item = _appPreviewItem;
                HideAppPreview();
                if (item is not null)
                {
                    CloseAppItem(item);
                }
            };
            preview.MaximizeRequested += MaximizeAppFromPreview;
            preview.PointerEnteredPreview += () =>
            {
                _appPreviewPointerInsidePreview = true;
                _appPreviewHideTimer.Stop();
            };
            preview.PointerLeftPreview += () =>
            {
                _appPreviewPointerInsidePreview = false;
                _appPreviewHideTimer.Stop();
                _appPreviewHideTimer.Start();
            };

            _appPreviewWindow = preview;
            return preview;
        }

        private void ShowAppPreviewForHoveredItem()
        {
            _appPreviewShowTimer.Stop();

            var item = _appPreviewItem;
            var anchor = _appPreviewAnchor;
            var hwnd = _appPreviewWindowHandle;
            if (item is null || anchor is null || hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return;

            if (!_appPreviewPointerInsideIcon && !_appPreviewPointerInsidePreview)
                return;

            var preview = EnsureAppPreviewWindow();

            var anchorPoint = anchor.TranslatePoint(new Point(anchor.ActualWidth / 2, 0), this);
            double anchorScreenX = Left + anchorPoint.X;
            double anchorScreenY = Top + anchorPoint.Y;
            double previewWidth = preview.Width;
            double previewHeight = preview.Height;
            var workArea = GetTaskbarWorkArea();

            double left = anchorScreenX - previewWidth / 2;
            left = Math.Max(workArea.Left + 8, Math.Min(left, workArea.Right - previewWidth - 8));

            double top = anchorScreenY - previewHeight - 8;
            if (top < workArea.Top + 8)
                top = workArea.Top + 8;

            preview.ShowForWindow(hwnd, item.FullName, left, top);
            _appPreviewCheckTimer.Start();
        }

        private void HideAppPreviewIfPointerLeft()
        {
            if (_appPreviewPointerInsideIcon || _appPreviewPointerInsidePreview)
                return;

            HideAppPreview();
        }

        private void CheckAppPreviewWindowStillValid()
        {
            if (_appPreviewWindow is not { IsVisible: true })
            {
                _appPreviewCheckTimer.Stop();
                return;
            }

            if (_appPreviewWindowHandle == IntPtr.Zero || !IsWindow(_appPreviewWindowHandle))
            {
                HideAppPreview();
            }
        }

        private void HideAppPreview()
        {
            _appPreviewShowTimer.Stop();
            _appPreviewHideTimer.Stop();
            _appPreviewCheckTimer.Stop();
            _appPreviewPointerInsideIcon = false;
            _appPreviewPointerInsidePreview = false;
            _appPreviewItem = null;
            _appPreviewAnchor = null;
            _appPreviewWindowHandle = IntPtr.Zero;
            _appPreviewWindow?.HidePreview();
        }

        private void MaximizeAppFromPreview()
        {
            var hwnd = _appPreviewWindow?.SourceWindowHandle ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
                hwnd = _appPreviewWindowHandle;

            HideAppPreview();

            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return;

            ShowWindow(hwnd, SW_MAXIMIZE);
            SetForegroundWindow(hwnd);
            UpdateRunningAppsState();
        }

                private void AppIcon_MouseEnter(object sender, MouseEventArgs e)
                {
                    if (sender is not FrameworkElement element || element.DataContext is not AppIconItem item)
                        return;

                    var windowHandle = FindMainWindowHandleForApp(item);
                    if (windowHandle == IntPtr.Zero)
                        return;

                    _appPreviewItem = item;
                    _appPreviewAnchor = element;
                    _appPreviewWindowHandle = windowHandle;
                    _appPreviewPointerInsideIcon = true;
                    _appPreviewPointerInsidePreview = false;
                    _appPreviewHideTimer.Stop();
                    _appPreviewShowTimer.Stop();
                    _appPreviewShowTimer.Start();
                }

                private void AppIcon_MouseLeave(object sender, MouseEventArgs e)
                {
                    _appPreviewPointerInsideIcon = false;
                    _appPreviewShowTimer.Stop();
                    _appPreviewHideTimer.Stop();
                    _appPreviewHideTimer.Start();
                }

                private void AppIcon_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
                {
                    _dragStartPoint = e.GetPosition(null);
                    if (sender is FrameworkElement element && element.DataContext is AppIconItem item)
                        _draggedItem = item;
                }

                private void AppIcon_MouseMove(object sender, MouseEventArgs e)
                {
                    if (e.LeftButton == MouseButtonState.Pressed && _draggedItem != null)
                    {
                        Point currentPosition = e.GetPosition(null);
                        Vector diff = _dragStartPoint - currentPosition;
                        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                        {
                            if (sender is DependencyObject dragSource)
                            {
                                DataObject dragData = new DataObject(typeof(AppIconItem), _draggedItem);
                                dragData.SetData(DataFormats.FileDrop, new[] { _draggedItem.ExecutablePath });
                                DragDrop.DoDragDrop(dragSource, dragData, DragDropEffects.Move | DragDropEffects.Copy);
                                _draggedItem = null;
                            }
                        }
                    }
                }

                private void AppHub_Drop(object sender, DragEventArgs e)
                {
                    if (e.Data.GetDataPresent(typeof(AppIconItem)))
                    {
                        if (e.Data.GetData(typeof(AppIconItem)) is not AppIconItem droppedItem) return;

                        if (sender is FrameworkElement targetElement && targetElement.DataContext is AppIconItem targetItem)
                        {
                            int oldIndex = AppIcons.IndexOf(droppedItem);
                            int newIndex = AppIcons.IndexOf(targetItem);
                            if (oldIndex != -1 && newIndex != -1 && oldIndex != newIndex)
                            {
                                AppIcons.Move(oldIndex, newIndex);
                                SaveAppHubState();
                            }
                        }
                        else
                        {
                            int oldIndex = AppIcons.IndexOf(droppedItem);
                            if (oldIndex != -1 && oldIndex != AppIcons.Count - 1)
                            {
                                AppIcons.Move(oldIndex, AppIcons.Count - 1);
                                SaveAppHubState();
                            }
                        }
                        e.Handled = true;
                        return;
                    }

                    if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] droppedFiles)
                    {
                        int insertIndex = AppIcons.Count;
                        if (sender is FrameworkElement targetElement && targetElement.DataContext is AppIconItem targetItem)
                        {
                            int targetIdx = AppIcons.IndexOf(targetItem);
                            if (targetIdx != -1) insertIndex = targetIdx;
                        }

                        bool changed = false;
                        foreach (string filePath in droppedFiles)
                        {
                            string fileName = Path.GetFileNameWithoutExtension(filePath);
                            if (string.IsNullOrWhiteSpace(fileName)) fileName = filePath;
                            if (ContainsAppIcon(filePath, fileName))
                                continue;

                            string shortLabel = fileName.Length >= 2 ? fileName[..2].ToUpperInvariant() : fileName.ToUpperInvariant();

                            AppIcons.Insert(insertIndex, new AppIconItem
                            {
                                Name = shortLabel,
                                FullName = fileName,
                                ExecutablePath = filePath
                            });
                            insertIndex++;
                            changed = true;
                        }

                        if (changed) SaveAppHubState();
                        e.Handled = true;
                    }
                }

                private void AppIconButton_Click(object sender, RoutedEventArgs e)
                {
                    if (sender is FrameworkElement element && element.DataContext is AppIconItem item)
                    {
                        bool forceNewInstance = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                        if (!forceNewInstance && TryBringProcessToFront(item.ExecutablePath))
                            return;

                        try
                        {
                            StartAppItem(item);
                            UpdateRunningAppsState();
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show($"App '{item.Name}' konnte nicht gestartet werden: {ex.Message}",
                                "NWOS App-Hub", MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                    }
                }

        private async Task InitializeAsync()
        {
            NwosUpdateService.EnsureLocalVersionFiles();
            try
            {
                await LoadIconsAsync();
                await LoadBoxesAsync();
                await LoadWidgetsAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Initialisierungsfehler: {ex.Message}", "NWOS Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            UpdateConnectionState();
            UpdateClock();

            if (_widgets.Count > 0) _widgetRefreshTimer.Start();

            await RebuildSearchIndexAsync();

            var updateError = NwosUpdateService.ConsumePendingErrorMessage();
            if (!string.IsNullOrWhiteSpace(updateError))
            {
                MessageBox.Show(
                    this,
                    $"{updateError}\n\nProtokoll: {Path.Combine(NwosUpdateService.DataDirectory, "update.log")}",
                    "NWOS Update",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private async Task RefreshWidgetsAsync()
        {
            if (_refreshingWidgets) return;
            _refreshingWidgets = true;
            try
            {
                foreach (var vm in _widgets.ToList())
                {
                    await RefreshWidgetAsync(vm);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Fehler beim Aktualisieren der Widgets: {ex.Message}");
            }
            finally
            {
                _refreshingWidgets = false;
            }
        }

        private async Task RefreshWidgetAsync(WidgetViewModel viewModel)
        {
            using var response = await _cardinal.CallAsync(
                WidgetsId,
                "widget.render",
                new { instanceId = viewModel.InstanceId },
                PermissionScope.FileSystemRead);
            if (response is null)
            {
                viewModel.SetUnavailable(_cardinal.LastError ?? "Cardinal antwortet nicht.");
                return;
            }

            var root = response.RootElement;
            if (root.ValueKind == JsonValueKind.Null)
            {
                viewModel.ApplyValues(null);
                return;
            }

            if (!root.TryGetProperty("values", out var values)
                || values.ValueKind != JsonValueKind.Object)
            {
                viewModel.SetUnavailable("Ungültige Widget-Antwort.");
                return;
            }

            var renderedValues = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var value in values.EnumerateObject())
            {
                renderedValues[value.Name] = value.Value.ValueKind == JsonValueKind.String
                    ? value.Value.GetString() ?? string.Empty
                    : value.Value.ToString();
            }
            viewModel.ApplyValues(renderedValues);
        }

        private Task RebuildSearchIndexAsync()
        {
            _cachedStartMenuApps = LoadStartMenuShortcuts();
            _lastIndexCount = _cachedStartMenuApps.Count;
            Debug.WriteLine($"Suchindex aktualisiert: {_lastIndexCount} Startmenü-Einträge.");
            return Task.CompletedTask;
        }

        private void UpdateClock()
        {
            DateTime now = DateTime.Now;
            TimeTextBlock.Text = now.ToString("HH:mm");
            DateTextBlock.Text = now.ToString("dd.MM.yyyy");
            DateTextBlock.Tag = now.ToString("dddd, dd. MMMM yyyy");
            PopupClockTextBlock.Text = now.ToString("HH:mm:ss");
            PopupFullDateTextBlock.Text = now.ToString("dddd, dd. MMMM yyyy");
        }

        private void ClockPopup_Opened(object? sender, EventArgs e)
        {
            UpdateClock();
            if (TaskbarCalendar.SelectedDate == null)
            {
                TaskbarCalendar.SelectedDate = DateTime.Today;
                TaskbarCalendar.DisplayDate = DateTime.Today;
            }
        }

        private void JumpToToday_Click(object sender, RoutedEventArgs e)
        {
            DateTime today = DateTime.Today;
            TaskbarCalendar.SelectedDate = today;
            TaskbarCalendar.DisplayDate = today;
        }
    }
}