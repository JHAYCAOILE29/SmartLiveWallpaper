using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SmartLiveWallpaper.Models;
using SmartLiveWallpaper.Services;
using SmartLiveWallpaper.UI;
using SmartLiveWallpaper.Worker;
using Forms = System.Windows.Forms;

namespace SmartLiveWallpaper;

public static class Program
{
    private static AppSettings _settings = new();
    private static Process? _worker;
    private static string _activeVideo = string.Empty;
    private static Forms.NotifyIcon? _tray;
    private static Forms.ToolStripMenuItem? _statusMenuItem;
    private static Forms.ToolStripMenuItem? _toggleMenuItem;
    private static Forms.ToolStripMenuItem? _audioMenuItem;
    private static SettingsWindow? _settingsWindow;
    private static GameMonitor? _gameMonitor;
    private static TaskbarWatchWindow? _taskbarWatcher;

    private static bool _staticApplied;
    private static bool _sessionLocked;
    private static bool _workerReady;
    private static string _workerStartupStatus = "Starting playback worker…";
    private static string? _lastDetectedGame;
    private static AppSettings? _pendingApplyRollback;
    private static DateTime _workerRetryAt = DateTime.MinValue;
    private static Mutex? _singleInstanceMutex;
    private static Icon? _trayIcon;
    private static BitmapFrame? _wpfIcon;

    [STAThread]
    public static void Main(string[] args)
    {
        // This WPF entry point does not call WinForms' generated ApplicationConfiguration.Initialize.
        if (!Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2))
            SettingsStore.Log($"DPI mode already set: {Forms.Application.HighDpiMode}.");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        if (args.Length >= 2 && string.Equals(args[0], "--worker", StringComparison.OrdinalIgnoreCase))
        {
            Environment.ExitCode = VideoWorker.Run(args, app);
            return;
        }

        _singleInstanceMutex = new Mutex(true, @"Local\SmartLiveWallpaper.Controller", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            WorkerIpc.SignalExistingControllerToOpenSettings();
            return;
        }

        LoadIcons();
        _settings = SettingsStore.Load();
        SettingsStore.Log($"Controller started. Args=[{string.Join(" ", args)}], ProcessPath={Environment.ProcessPath}");

        using var cts = new CancellationTokenSource();
        WorkerIpc.StartControllerWakeServer(cts.Token,
            () => app.Dispatcher.BeginInvoke(ShowSettings),
            () => app.Dispatcher.BeginInvoke(() => app.Shutdown()));
        WorkerIpc.StartWorkerStatusServer(Environment.ProcessId, cts.Token, message =>
            app.Dispatcher.BeginInvoke(() => HandleWorkerStatus(message)));

        SetupTray(app);

        _gameMonitor = new GameMonitor(app.Dispatcher);
        _gameMonitor.UpdateTargets(_settings.GameExecutables);
        _gameMonitor.StateMayHaveChanged += () => Evaluate();
        _gameMonitor.Start();

        _taskbarWatcher = new TaskbarWatchWindow(() =>
        {
            app.Dispatcher.BeginInvoke(() =>
            {
                SettingsStore.Log("Explorer TaskbarCreated detected; refreshing tray and wallpaper.");
                if (_tray != null)
                {
                    _tray.Visible = false;
                    _tray.Visible = true;
                }
                StopWorker();
                _workerRetryAt = DateTime.MinValue;
                Evaluate();
            });
        });

        SystemEvents.SessionSwitch += (_, e) => app.Dispatcher.BeginInvoke(() =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _sessionLocked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) _sessionLocked = false;
            Evaluate();
        });

        SystemEvents.PowerModeChanged += (_, e) => app.Dispatcher.BeginInvoke(() =>
        {
            if (e.Mode == PowerModes.Suspend)
            {
                StopWorker();
            }
            else if (e.Mode == PowerModes.Resume)
            {
                _workerRetryAt = DateTime.UtcNow.AddSeconds(1.5);
                var resumeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                resumeTimer.Tick += (_, _) =>
                {
                    resumeTimer.Stop();
                    Evaluate();
                };
                resumeTimer.Start();
            }
            else
            {
                Evaluate();
            }
        });

        SystemEvents.DisplaySettingsChanged += (_, _) => app.Dispatcher.BeginInvoke(() =>
        {
            if (_worker != null && !_worker.HasExited)
                WorkerIpc.SendWorkerCommand(_worker.Id, "RESIZE");
        });

        app.Exit += (_, _) =>
        {
            cts.Cancel();
            _gameMonitor?.Dispose();
            _taskbarWatcher?.Dispose();
            StopWorker();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
            _trayIcon?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        };

        bool silent = args.Contains("--silent", StringComparer.OrdinalIgnoreCase);
        if (!silent)
        {
            ShowSettings();
        }

        Evaluate();
        app.Run();
    }

    private static void LoadIcons()
    {
        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (streamInfo?.Stream != null)
            {
                using var ms = new MemoryStream();
                streamInfo.Stream.CopyTo(ms);
                ms.Position = 0;
                _trayIcon = new Icon(ms);
                ms.Position = 0;
                _wpfIcon = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                return;
            }
        }
        catch (Exception ex)
        {
            SettingsStore.Log($"Icon load warning: {ex.Message}");
        }

        _trayIcon = SystemIcons.Application;
    }

    private static void SetupTray(Application app)
    {
        var menu = new Forms.ContextMenuStrip();
        _statusMenuItem = new Forms.ToolStripMenuItem("SmartLiveWallpaper") { Enabled = false };
        var openItem = new Forms.ToolStripMenuItem("Open Settings", null, (_, _) => ShowSettings())
        {
            Font = new Font(menu.Font, System.Drawing.FontStyle.Bold)
        };
        _toggleMenuItem = new Forms.ToolStripMenuItem("Pause Live Wallpaper", null, (_, _) =>
        {
            _pendingApplyRollback = null;
            _settings.Enabled = !_settings.Enabled;
            SettingsStore.Save(_settings);
            _settingsWindow?.SyncFromSettings(_settings);
            Evaluate();
        });
        _audioMenuItem = new Forms.ToolStripMenuItem("Enable Audio", null, (_, _) =>
        {
            _pendingApplyRollback = null;
            _settings.AudioEnabled = !_settings.AudioEnabled;
            SettingsStore.Save(_settings);
            _settingsWindow?.SyncFromSettings(_settings);
            PushAudioUpdateToWorker();
            UpdateTrayLabels();
        });
        var restoreItem = new Forms.ToolStripMenuItem("Restore Original Wallpaper", null, (_, _) => RestoreOriginalAndPause());
        var exitItem = new Forms.ToolStripMenuItem("Exit", null, (_, _) =>
        {
            StopWorker();
            WallpaperManager.RestoreOriginalWallpaper(_settings);
            if (_tray != null) _tray.Visible = false;
            app.Shutdown();
        });

        menu.Items.Add(_statusMenuItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(openItem);
        menu.Items.Add(_toggleMenuItem);
        menu.Items.Add(_audioMenuItem);
        menu.Items.Add(restoreItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _tray = new Forms.NotifyIcon
        {
            Icon = _trayIcon ?? SystemIcons.Application,
            Text = "SmartLiveWallpaper",
            ContextMenuStrip = menu,
            Visible = true
        };

        _tray.DoubleClick += (_, _) => ShowSettings();
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                ShowSettings();
        };
    }

    private static void ShowSettings()
    {
        if (_settingsWindow != null)
        {
            if (!_settingsWindow.IsVisible)
                _settingsWindow.Show();
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            _settingsWindow.Topmost = true;
            _settingsWindow.Topmost = false;
            _settingsWindow.Focus();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, _wpfIcon, ApplySettings);

        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
        Evaluate();
    }

    private static void RestoreOriginalAndPause()
    {
        _pendingApplyRollback = null;
        _settings.Enabled = false;
        SettingsStore.Save(_settings);
        StopWorker();
        _staticApplied = false;
        WallpaperManager.RestoreOriginalWallpaper(_settings);
        _settingsWindow?.SyncFromSettings(_settings);
        Evaluate();
    }

    private static void PushAudioUpdateToWorker()
    {
        if (_worker != null && !_worker.HasExited)
        {
            string mode = _settings.AudioEnabled ? "sound" : "mute";
            WorkerIpc.SendWorkerCommand(_worker.Id, $"AUDIO|{mode}|{Math.Clamp(_settings.Volume, 0, 100)}");
        }
    }

    private static void PushScaleUpdateToWorker()
    {
        if (_worker != null && !_worker.HasExited)
        {
            WorkerIpc.SendWorkerCommand(_worker.Id, $"SCALE|{_settings.ScaleMode}");
        }
    }

    private static void StopWorker()
    {
        _workerReady = false;
        if (_worker == null) return;
        try
        {
            if (!_worker.HasExited)
            {
                WorkerIpc.SendWorkerCommand(_worker.Id, "STOP");
                if (!_worker.WaitForExit(1200))
                {
                    SettingsStore.Log($"Worker {_worker.Id} did not respond to STOP; terminating.");
                    _worker.Kill(entireProcessTree: true);
                    _worker.WaitForExit(1500);
                }
            }
        }
        catch (Exception ex) { SettingsStore.Log($"Worker shutdown failed: {ex.Message}"); }
        finally
        {
            _worker.Dispose();
            _worker = null;
            _activeVideo = string.Empty;
        }
    }

    private static void HandleWorkerStatus(string message)
    {
        string[] parts = message.Split('|', 3);
        if (parts.Length < 2 || !int.TryParse(parts[0], out int workerPid) ||
            _worker == null || _worker.Id != workerPid)
        {
            SettingsStore.Log($"Ignoring stale or invalid worker status: {message}");
            return;
        }

        string detail = parts.Length == 3 ? parts[2] : string.Empty;
        switch (parts[1])
        {
            case "ATTACHED":
                _workerStartupStatus = "Loading live wallpaper…";
                SettingsStore.Log($"Playback worker {workerPid} attached to the desktop.");
                break;
            case "PLAYING":
                _workerReady = true;
                _staticApplied = false;
                _workerStartupStatus = "Live wallpaper active";
                SettingsStore.Log($"Playback worker {workerPid} reports playback started.");
                if (_pendingApplyRollback != null)
                {
                    SettingsStore.CleanupSupersededFile(_pendingApplyRollback.VideoPath, _settings.VideoPath);
                    SettingsStore.CleanupSupersededFile(_pendingApplyRollback.StaticImagePath, _settings.StaticImagePath);
                    _pendingApplyRollback = null;
                    _settingsWindow?.ConfirmAppliedChanges();
                }
                break;
            case "ERROR":
                _workerReady = false;
                _workerStartupStatus = string.IsNullOrWhiteSpace(detail) ? "Playback error" : $"Playback error: {detail}";
                SettingsStore.Log($"Playback worker {workerPid} error: {detail}");
                if (_pendingApplyRollback != null)
                {
                    RollbackFailedApply(_workerStartupStatus);
                    return;
                }
                ApplyFallback();
                break;
            default:
                SettingsStore.Log($"Unknown worker status from {workerPid}: {message}");
                return;
        }

        string status = _workerStartupStatus;
        UpdateTrayLabels(status);
        _settingsWindow?.UpdateStatus(status, _workerReady, false);
    }

    private static SettingsWindow.ApplyChangesResult ApplySettings(AppSettings requested, bool restoreOriginal)
    {
        AppSettings previous = _settings.Clone();
        AppSettings candidate = requested.Clone();
        candidate.MigrateLegacyIfNeeded();

        if (!string.IsNullOrWhiteSpace(candidate.VideoPath) && !File.Exists(candidate.VideoPath))
            return new(false, false, "The selected live wallpaper video no longer exists.");
        if (!string.IsNullOrWhiteSpace(candidate.StaticImagePath) && !File.Exists(candidate.StaticImagePath))
            return new(false, false, "The selected static wallpaper image no longer exists.");

        try
        {
            if (candidate.RunAtStartup != previous.RunAtStartup)
                SettingsStore.SetStartupEnabled(candidate, candidate.RunAtStartup);
            else
                SettingsStore.Save(candidate);
        }
        catch (Exception ex)
        {
            RestoreStartupAndPreferences(previous, candidate);
            return new(false, false, $"Could not save preferences: {ex.Message}");
        }

        _settings = candidate;
        _gameMonitor?.UpdateTargets(_settings.GameExecutables);
        bool needsPlayback = ShouldRunPlayback(_settings);
        bool replacingWorker = needsPlayback &&
                               (!_workerReady || _worker == null ||
                                !string.Equals(_activeVideo, _settings.VideoPath, StringComparison.OrdinalIgnoreCase));
        _pendingApplyRollback = replacingWorker ? previous : null;
        _staticApplied = false;
        _workerRetryAt = DateTime.MinValue;

        try
        {
            if (restoreOriginal)
            {
                StopWorker();
                WallpaperManager.RestoreOriginalWallpaper(_settings);
            }

            Evaluate();
            PushAudioUpdateToWorker();
            PushScaleUpdateToWorker();

            if (_workerReady)
                _pendingApplyRollback = null;

            bool awaitingPlayback = _pendingApplyRollback != null;
            if (!awaitingPlayback)
            {
                SettingsStore.CleanupSupersededFile(previous.VideoPath, _settings.VideoPath);
                SettingsStore.CleanupSupersededFile(previous.StaticImagePath, _settings.StaticImagePath);
            }
            return new(true, awaitingPlayback, null);
        }
        catch (Exception ex)
        {
            _pendingApplyRollback = previous;
            RollbackFailedApply($"Could not apply settings: {ex.Message}");
            return new(false, false, $"Could not apply settings: {ex.Message}");
        }
    }

    private static bool ShouldRunPlayback(AppSettings settings)
    {
        if (!settings.Enabled || _sessionLocked || !File.Exists(settings.VideoPath))
            return false;
        if (settings.GamingModeEnabled && _gameMonitor?.FindRunningGame() != null)
            return false;
        return !settings.BatterySaverEnabled ||
               Forms.SystemInformation.PowerStatus.PowerLineStatus != Forms.PowerLineStatus.Offline;
    }

    private static void RollbackFailedApply(string reason)
    {
        if (_pendingApplyRollback == null)
            return;

        AppSettings previous = _pendingApplyRollback;
        AppSettings failed = _settings;
        _pendingApplyRollback = null;
        StopWorker();
        _settings = previous;
        RestoreStartupAndPreferences(previous, failed);
        _gameMonitor?.UpdateTargets(_settings.GameExecutables);
        _staticApplied = false;
        _workerRetryAt = DateTime.MinValue;
        Evaluate();
        _settingsWindow?.SyncFromSettings(_settings);
        _settingsWindow?.ReportApplyFailure($"The new configuration could not start ({reason}). The previous settings were restored.");
        SettingsStore.Log($"Apply failed; restored previous settings. Reason: {reason}");
    }

    private static void RestoreStartupAndPreferences(AppSettings previous, AppSettings failed)
    {
        try
        {
            if (previous.RunAtStartup != failed.RunAtStartup)
                SettingsStore.SetStartupEnabled(previous, previous.RunAtStartup);
            else
                SettingsStore.Save(previous);
        }
        catch (Exception ex)
        {
            SettingsStore.Log($"Could not restore saved settings after apply failure: {ex.Message}");
            try
            {
                SettingsStore.Save(previous);
            }
            catch (Exception saveException)
            {
                SettingsStore.Log($"Could not save previous settings after apply failure: {saveException.Message}");
            }
        }
    }

    private static void ApplyFallback()
    {
        if (_staticApplied || !_settings.Enabled) return;
        if (File.Exists(_settings.StaticImagePath))
            _staticApplied = WallpaperManager.ApplyStaticWallpaper(_settings.StaticImagePath, _settings.ScaleMode);
        if (!_staticApplied && File.Exists(_settings.OriginalWallpaperPath))
        {
            _staticApplied = WallpaperManager.RestoreOriginalWallpaper(_settings);
        }
        SettingsStore.Log($"Static wallpaper fallback applied={_staticApplied}.");
    }

    private static void Evaluate()
    {
        try
        {
            string? runningGame = _settings.GamingModeEnabled ? _gameMonitor?.FindRunningGame() : null;
            if (!string.Equals(runningGame, _lastDetectedGame, StringComparison.OrdinalIgnoreCase))
            {
                SettingsStore.Log(string.IsNullOrEmpty(runningGame)
                    ? "Gaming mode detection: no configured game is running."
                    : $"Gaming mode detection: {runningGame} is running.");
                _lastDetectedGame = runningGame;
            }
            bool onBattery = _settings.BatterySaverEnabled &&
                             Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline;

            string status;
            bool isLiveActive = false;
            bool isPausedOrGaming = false;

            if (!_settings.Enabled)
            {
                status = "Live wallpaper paused";
                isPausedOrGaming = true;
            }
            else if (_sessionLocked)
            {
                status = "Session locked";
                isPausedOrGaming = true;
            }
            else if (!string.IsNullOrEmpty(runningGame))
            {
                status = $"Gaming mode ({runningGame})";
                isPausedOrGaming = true;
            }
            else if (onBattery)
            {
                status = "Battery saver mode";
                isPausedOrGaming = true;
            }
            else if (!File.Exists(_settings.VideoPath))
            {
                status = "Choose an MP4 video";
            }
            else
            {
                status = "Live wallpaper active";
                isLiveActive = true;
            }

            if (!isLiveActive)
            {
                StopWorker();
                ApplyFallback();
            }
            else
            {
                if (_worker != null && !_workerReady && !_worker.HasExited &&
                    DateTime.UtcNow - _worker.StartTime.ToUniversalTime() > TimeSpan.FromSeconds(15))
                {
                    if (_pendingApplyRollback != null)
                    {
                        RollbackFailedApply("Playback startup timed out.");
                        return;
                    }
                    SettingsStore.Log("No playback acknowledgement within 15 seconds.");
                    StopWorker();
                    _workerRetryAt = DateTime.UtcNow.AddSeconds(5);
                    _workerStartupStatus = "Playback timed out; retrying…";
                }

                if (_worker != null && (_worker.HasExited || !string.Equals(_activeVideo, _settings.VideoPath, StringComparison.OrdinalIgnoreCase)))
                {
                    bool exitedUnexpectedly = _worker.HasExited;
                    if (exitedUnexpectedly && _pendingApplyRollback != null)
                    {
                        RollbackFailedApply("Playback worker exited before confirming playback.");
                        return;
                    }
                    StopWorker();
                    if (exitedUnexpectedly)
                    {
                        _workerRetryAt = DateTime.UtcNow.AddSeconds(5);
                        _workerStartupStatus = "Playback worker stopped; retrying…";
                    }
                }

                if (_worker == null && DateTime.UtcNow >= _workerRetryAt)
                {
                    var exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                    {
                        SettingsStore.Log($"Starting playback worker for {Path.GetFileName(_settings.VideoPath)}.");
                        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                        psi.ArgumentList.Add("--worker");
                        psi.ArgumentList.Add(_settings.VideoPath);
                        psi.ArgumentList.Add(Environment.ProcessId.ToString());
                        psi.ArgumentList.Add(_settings.AudioEnabled ? "sound" : "mute");
                        psi.ArgumentList.Add(Math.Clamp(_settings.Volume, 0, 100).ToString());
                        psi.ArgumentList.Add(_settings.ScaleMode.ToString());

                        _worker = Process.Start(psi) ?? throw new InvalidOperationException("Could not launch playback worker.");
                        _activeVideo = _settings.VideoPath;
                        _workerReady = false;
                        _workerStartupStatus = "Starting playback worker…";
                    }
                }

                if (_worker == null)
                {
                    ApplyFallback();
                    status = _workerStartupStatus;
                    isLiveActive = false;
                }
                else if (_workerReady)
                {
                    status = "Live wallpaper active";
                    isLiveActive = true;
                }
                else
                {
                    status = _workerStartupStatus;
                    isLiveActive = false;
                }
            }

            UpdateTrayLabels(status);
            _settingsWindow?.UpdateStatus(status, isLiveActive, isPausedOrGaming);
        }
        catch (Exception ex)
        {
            SettingsStore.Log($"Evaluate error: {ex.Message}");
            _settingsWindow?.UpdateStatus($"Error: {ex.Message}", false, false);
            if (_pendingApplyRollback != null)
                RollbackFailedApply($"Could not apply settings: {ex.Message}");
            else if (_worker == null)
            {
                _workerRetryAt = DateTime.UtcNow.AddSeconds(5);
                ApplyFallback();
            }
        }
    }

    private static void UpdateTrayLabels(string? status = null)
    {
        if (_statusMenuItem != null && status != null)
            _statusMenuItem.Text = status;
        if (_toggleMenuItem != null)
            _toggleMenuItem.Text = _settings.Enabled ? "Pause Live Wallpaper" : "Resume Live Wallpaper";
        if (_audioMenuItem != null)
            _audioMenuItem.Text = _settings.AudioEnabled ? $"Mute Audio ({_settings.Volume}%)" : "Enable Audio";
        if (_tray != null && status != null)
        {
            string full = $"SmartLiveWallpaper • {status}";
            _tray.Text = full.Length > 63 ? full[..63] : full;
        }
    }

    private sealed class TaskbarWatchWindow : Forms.NativeWindow, IDisposable
    {
        private readonly uint _taskbarCreatedMsg;
        private readonly Action _onTaskbarCreated;

        public TaskbarWatchWindow(Action onTaskbarCreated)
        {
            _onTaskbarCreated = onTaskbarCreated;
            _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");
            CreateHandle(new Forms.CreateParams { Caption = "SmartLiveWallpaper.TaskbarWatcher" });
        }

        protected override void WndProc(ref Forms.Message m)
        {
            if (_taskbarCreatedMsg != 0 && m.Msg == _taskbarCreatedMsg)
            {
                _onTaskbarCreated();
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            DestroyHandle();
        }
    }
}
