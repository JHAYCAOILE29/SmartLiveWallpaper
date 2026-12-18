using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SmartLiveWallpaper.Models;
using SmartLiveWallpaper.Services;

namespace SmartLiveWallpaper.UI;

internal static class UiTheme
{
    public static SolidColorBrush Brush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public static Button CreateButton(string text, bool primary = false)
    {
        var bg = primary ? Brush("#3B82F6") : Brush("#242B38");
        var hover = primary ? Brush("#2563EB") : Brush("#313A4C");

        var btn = new Button
        {
            Content = text,
            Background = bg,
            Foreground = Brushes.White,
            BorderBrush = primary ? Brush("#60A5FA") : Brush("#333D50"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 8, 13, 8),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var template = new ControlTemplate(typeof(Button));
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.Name = "bd";
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(presenter);
        template.VisualTree = borderFactory;

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hover, "bd"));
        template.Triggers.Add(hoverTrigger);

        var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
        template.Triggers.Add(disabledTrigger);

        btn.Template = template;
        return btn;
    }

    public static Border CreateCard() => new()
    {
        Background = Brush("#171C26"),
        BorderBrush = Brush("#262E3D"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(16),
        Margin = new Thickness(0, 0, 0, 12)
    };

    public static TextBlock CreateSectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 11.5,
        FontWeight = FontWeights.Bold,
        Foreground = Brush("#7FA8FF"),
        Margin = new Thickness(0, 0, 0, 10)
    };
}

/// <summary>
/// Clean dark-mode configuration window. Lives in the Windows system tray / hidden icons
/// without adding a taskbar button.
/// </summary>
public sealed class SettingsWindow : Window
{
    public sealed record ApplyChangesResult(bool Succeeded, bool AwaitingPlayback, string? Error);

    private AppSettings _settings;
    private AppSettings _appliedSettings;
    private readonly Func<AppSettings, bool, ApplyChangesResult> _onApplyChanges;

    private readonly Border _statusBadge;
    private readonly TextBlock _statusText;
    private readonly TextBlock _changesIndicator;
    private readonly Button _applyChangesButton;
    private readonly Button _cancelChangesButton;
    private readonly MediaElement _previewMedia;
    private readonly Image _previewImage;
    private readonly TextBlock _previewEmptyText;
    private readonly TextBlock _videoLabel;
    private readonly TextBlock _staticLabel;
    private readonly Image _staticThumb;
    private readonly ComboBox _scaleCombo;
    private readonly CheckBox _audioCheck;
    private readonly Slider _volumeSlider;
    private readonly TextBlock _volumeLabel;
    private readonly CheckBox _enabledCheck;
    private readonly CheckBox _gamingCheck;
    private readonly CheckBox _batteryCheck;
    private readonly CheckBox _startupCheck;
    private readonly ListBox _gamesList;
    private readonly TextBox _newGameBox;

    private readonly HashSet<string> _pendingMediaFiles = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressEvents;
    private bool _previewActive;
    private bool _isPausedOrGaming;
    private bool _restoreOriginalOnApply;
    private bool _awaitingApply;
    private string _loadedPreviewVideo = string.Empty;

    public SettingsWindow(
        AppSettings settings,
        ImageSource? windowIcon,
        Func<AppSettings, bool, ApplyChangesResult> onApplyChanges)
    {
        _appliedSettings = settings.Clone();
        _settings = _appliedSettings.Clone();
        _onApplyChanges = onApplyChanges;

        Title = "SmartLiveWallpaper";
        Width = 920;
        Height = 690;
        MinWidth = 780;
        MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = UiTheme.Brush("#0F1218");
        Foreground = UiTheme.Brush("#E8EDF4");
        if (windowIcon != null)
            Icon = windowIcon;

        SourceInitialized += (_, _) => NativeMethods.EnableDarkTitleBar(new WindowInteropHelper(this).Handle);

        // Hide to hidden tray icons on minimize instead of showing a minimized window.
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                Hide();
                WindowState = WindowState.Normal;
            }
        };

        var outer = new Grid { Margin = new Thickness(22, 18, 22, 18) };
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = "SmartLiveWallpaper",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.Brush("#F3F6FB")
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "Hardware-friendly live desktop with zero-overhead gaming mode",
            FontSize = 12.5,
            Foreground = UiTheme.Brush("#9AA6B8"),
            Margin = new Thickness(0, 2, 0, 0)
        });
        header.Children.Add(titleStack);

        _statusBadge = new Border
        {
            Background = UiTheme.Brush("#142D28"),
            BorderBrush = UiTheme.Brush("#245C4E"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 6, 12, 6),
            VerticalAlignment = VerticalAlignment.Center
        };
        _statusText = new TextBlock
        {
            Text = "Initializing...",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.Brush("#6EE7B7")
        };
        _statusBadge.Child = _statusText;
        DockPanel.SetDock(_statusBadge, Dock.Right);
        header.Children.Add(_statusBadge);

        Grid.SetRow(header, 0);
        outer.Children.Add(header);

        // Main two-column scrollable body
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

        // LEFT COLUMN: Live preview + Video + Static + Scaling
        var leftCol = new StackPanel();

        var liveCard = UiTheme.CreateCard();
        var liveStack = new StackPanel();
        liveStack.Children.Add(UiTheme.CreateSectionTitle("LIVE WALLPAPER & PREVIEW"));

        var previewHost = new Border
        {
            Height = 200,
            Background = Brushes.Black,
            BorderBrush = UiTheme.Brush("#262E3D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 10)
        };
        var previewGrid = new Grid();
        _previewImage = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        _previewMedia = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            IsMuted = true,
            Stretch = Stretch.UniformToFill,
            Visibility = Visibility.Collapsed
        };
        _previewMedia.MediaEnded += (_, _) =>
        {
            if (_previewActive)
            {
                _previewMedia.Position = TimeSpan.Zero;
                _previewMedia.Play();
            }
        };
        _previewEmptyText = new TextBlock
        {
            Text = "Select an MP4 video to preview live wallpaper",
            Foreground = UiTheme.Brush("#6B778C"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5
        };
        previewGrid.Children.Add(_previewImage);
        previewGrid.Children.Add(_previewMedia);
        previewGrid.Children.Add(_previewEmptyText);
        previewHost.Child = previewGrid;
        liveStack.Children.Add(previewHost);

        _videoLabel = new TextBlock
        {
            Foreground = UiTheme.Brush("#C7D0DE"),
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 0, 8)
        };
        liveStack.Children.Add(_videoLabel);

        var videoBtnRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var chooseVideoBtn = UiTheme.CreateButton("Choose MP4 Video…", primary: true);
        chooseVideoBtn.Margin = new Thickness(0, 0, 8, 6);
        chooseVideoBtn.Click += (_, _) => ChooseVideo();
        videoBtnRow.Children.Add(chooseVideoBtn);

        var scalePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        scalePanel.Children.Add(new TextBlock
        {
            Text = "Scaling:",
            Foreground = UiTheme.Brush("#9AA6B8"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 8, 0),
            FontSize = 12.5
        });
        _scaleCombo = new ComboBox
        {
            Width = 110,
            VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = Enum.GetValues<WallpaperScaleMode>()
        };
        _scaleCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            if (_scaleCombo.SelectedItem is WallpaperScaleMode mode)
            {
                _settings.ScaleMode = mode;
                RefreshSettingsControls();
            }
        };
        scalePanel.Children.Add(_scaleCombo);
        videoBtnRow.Children.Add(scalePanel);
        liveStack.Children.Add(videoBtnRow);

        liveCard.Child = liveStack;
        leftCol.Children.Add(liveCard);

        // Static Wallpaper Card
        var staticCard = UiTheme.CreateCard();
        var staticStack = new StackPanel();
        staticStack.Children.Add(UiTheme.CreateSectionTitle("STATIC WALLPAPER (GAMING & BATTERY FALLBACK)"));

        var staticInfoGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        staticInfoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        staticInfoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var thumbBorder = new Border
        {
            Width = 80,
            Height = 48,
            Background = Brushes.Black,
            BorderBrush = UiTheme.Brush("#2B3446"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        _staticThumb = new Image { Stretch = Stretch.UniformToFill };
        thumbBorder.Child = _staticThumb;
        Grid.SetColumn(thumbBorder, 0);
        staticInfoGrid.Children.Add(thumbBorder);

        _staticLabel = new TextBlock
        {
            Foreground = UiTheme.Brush("#C7D0DE"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_staticLabel, 1);
        staticInfoGrid.Children.Add(_staticLabel);
        staticStack.Children.Add(staticInfoGrid);

        var staticBtns = new WrapPanel();
        var chooseImgBtn = UiTheme.CreateButton("Choose JPG / PNG…");
        chooseImgBtn.Margin = new Thickness(0, 0, 8, 4);
        chooseImgBtn.Click += (_, _) => ChooseStaticImage();

        var pickFrameBtn = UiTheme.CreateButton("Pick Video Frame…");
        pickFrameBtn.Margin = new Thickness(0, 0, 8, 4);
        pickFrameBtn.Click += (_, _) => OpenFramePicker();

        staticBtns.Children.Add(chooseImgBtn);
        staticBtns.Children.Add(pickFrameBtn);
        staticStack.Children.Add(staticBtns);

        staticCard.Child = staticStack;
        leftCol.Children.Add(staticCard);

        Grid.SetColumn(leftCol, 0);
        columns.Children.Add(leftCol);

        // RIGHT COLUMN: Audio + Automation + Games
        var rightCol = new StackPanel();

        // Audio Card
        var audioCard = UiTheme.CreateCard();
        var audioStack = new StackPanel();
        audioStack.Children.Add(UiTheme.CreateSectionTitle("AUDIO"));

        _audioCheck = CreateCheckBox("Enable live wallpaper sound", v =>
        {
            _settings.AudioEnabled = v;
            UpdatePendingChanges();
        });
        audioStack.Children.Add(_audioCheck);

        _volumeLabel = new TextBlock
        {
            Foreground = UiTheme.Brush("#9AA6B8"),
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 4)
        };
        audioStack.Children.Add(_volumeLabel);

        _volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            TickFrequency = 1,
            IsSnapToTickEnabled = true
        };
        _volumeSlider.ValueChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.Volume = (int)_volumeSlider.Value;
            _volumeLabel.Text = $"Volume: {_settings.Volume}%";
            UpdatePendingChanges();
        };
        audioStack.Children.Add(_volumeSlider);

        audioCard.Child = audioStack;
        rightCol.Children.Add(audioCard);

        // Automation Card
        var autoCard = UiTheme.CreateCard();
        var autoStack = new StackPanel();
        autoStack.Children.Add(UiTheme.CreateSectionTitle("AUTOMATION & STARTUP"));

        _enabledCheck = CreateCheckBox("Enable live wallpaper", v =>
        {
            _settings.Enabled = v;
            UpdatePendingChanges();
        });
        _gamingCheck = CreateCheckBox("Gaming mode (kill video worker & switch to static)", v =>
        {
            _settings.GamingModeEnabled = v;
            UpdatePendingChanges();
        });
        _batteryCheck = CreateCheckBox("Battery saver (switch to static when unplugged)", v =>
        {
            _settings.BatterySaverEnabled = v;
            UpdatePendingChanges();
        });
        _startupCheck = CreateCheckBox("Start silently in hidden tray when signing into Windows", v =>
        {
            if (v)
            {
                var confirm = MessageBox.Show(
                    this,
                    $"Enable SmartLiveWallpaper to start silently in your hidden tray icons when signing into Windows?\n\nExecutable: {SettingsStore.GetTargetStartupExePath()}",
                    "Confirm Automatic Startup",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (confirm != MessageBoxResult.Yes)
                {
                    _suppressEvents = true;
                    _startupCheck!.IsChecked = false;
                    _suppressEvents = false;
                    return;
                }
            }

            _settings.RunAtStartup = v;
            UpdatePendingChanges();
        });

        autoStack.Children.Add(_enabledCheck);
        autoStack.Children.Add(_gamingCheck);
        autoStack.Children.Add(_batteryCheck);
        autoStack.Children.Add(_startupCheck);

        autoCard.Child = autoStack;
        rightCol.Children.Add(autoCard);

        // Games Card
        var gamesCard = UiTheme.CreateCard();
        var gamesStack = new StackPanel();
        gamesStack.Children.Add(UiTheme.CreateSectionTitle("REGISTERED GAME EXECUTABLES"));

        _gamesList = new ListBox
        {
            Height = 118,
            Background = UiTheme.Brush("#10141C"),
            Foreground = UiTheme.Brush("#DCE4F0"),
            BorderBrush = UiTheme.Brush("#2B3446"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8)
        };
        gamesStack.Children.Add(_gamesList);

        var addRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _newGameBox = new TextBox
        {
            Background = UiTheme.Brush("#10141C"),
            Foreground = UiTheme.Brush("#E8EDF4"),
            CaretBrush = Brushes.White,
            BorderBrush = UiTheme.Brush("#2B3446"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_newGameBox, 0);
        addRow.Children.Add(_newGameBox);

        var addBtn = UiTheme.CreateButton("Add");
        addBtn.Margin = new Thickness(6, 0, 0, 0);
        addBtn.Click += (_, _) => AddGameFromText();
        Grid.SetColumn(addBtn, 1);
        addRow.Children.Add(addBtn);

        var browseExeBtn = UiTheme.CreateButton("Browse…");
        browseExeBtn.Margin = new Thickness(6, 0, 0, 0);
        browseExeBtn.Click += (_, _) => BrowseGameExe();
        Grid.SetColumn(browseExeBtn, 2);
        addRow.Children.Add(browseExeBtn);
        gamesStack.Children.Add(addRow);

        var gameActions = new WrapPanel();
        var removeGameBtn = UiTheme.CreateButton("Remove Selected");
        removeGameBtn.Margin = new Thickness(0, 0, 8, 0);
        removeGameBtn.Click += (_, _) => RemoveSelectedGame();

        var resetGamesBtn = UiTheme.CreateButton("Reset Defaults");
        resetGamesBtn.Click += (_, _) => ResetDefaultGames();

        gameActions.Children.Add(removeGameBtn);
        gameActions.Children.Add(resetGamesBtn);
        gamesStack.Children.Add(gameActions);

        gamesCard.Child = gamesStack;
        rightCol.Children.Add(gamesCard);

        Grid.SetColumn(rightCol, 2);
        columns.Children.Add(rightCol);

        scroll.Content = columns;
        Grid.SetRow(scroll, 1);
        outer.Children.Add(scroll);

        // Footer
        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        var restoreBtn = UiTheme.CreateButton("Restore Original Wallpaper");
        restoreBtn.Click += (_, _) =>
        {
            _settings.Enabled = false;
            _restoreOriginalOnApply = true;
            RefreshSettingsControls();
        };
        footer.Children.Add(restoreBtn);

        var trayHint = new TextBlock
        {
            Text = "Runs silently in Windows hidden tray icons (not on taskbar).",
            Width = 165,
            TextWrapping = TextWrapping.Wrap,
            Foreground = UiTheme.Brush("#7F8CA1"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 12, 0)
        };
        footer.Children.Add(trayHint);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _changesIndicator = new TextBlock
        {
            Text = "All changes applied",
            Foreground = UiTheme.Brush("#7F8CA1"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        actions.Children.Add(_changesIndicator);

        _cancelChangesButton = UiTheme.CreateButton("Cancel Changes");
        _cancelChangesButton.Margin = new Thickness(0, 0, 8, 0);
        _cancelChangesButton.Click += (_, _) => CancelPendingChanges();
        actions.Children.Add(_cancelChangesButton);

        _applyChangesButton = UiTheme.CreateButton("Apply Changes", primary: true);
        _applyChangesButton.Click += (_, _) => ApplyPendingChanges();
        actions.Children.Add(_applyChangesButton);

        var hideBtn = UiTheme.CreateButton("Hide to Tray");
        hideBtn.Margin = new Thickness(8, 0, 0, 0);
        hideBtn.Click += (_, _) => Hide();
        actions.Children.Add(hideBtn);

        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);

        Grid.SetRow(footer, 2);
        outer.Children.Add(footer);

        Content = outer;

        Activated += (_, _) => ResumePreviewIfVisible();
        Deactivated += (_, _) => { /* Keep preview active while visible unless hidden */ };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RefreshSettingsControls();
            }
            else
            {
                StopPreview();
            }
        };
        Closed += (_, _) =>
        {
            StopPreview();
            if (!_awaitingApply)
                DiscardPendingMediaFiles(_appliedSettings);
        };

        RefreshSettingsControls();
    }

    private CheckBox CreateCheckBox(string text, Action<bool> onChanged)
    {
        var cb = new CheckBox
        {
            Content = text,
            Foreground = UiTheme.Brush("#DCE4F0"),
            FontSize = 12.5,
            Margin = new Thickness(0, 4, 0, 4)
        };
        cb.Checked += (_, _) => { if (!_suppressEvents) onChanged(true); };
        cb.Unchecked += (_, _) => { if (!_suppressEvents) onChanged(false); };
        return cb;
    }

    public void UpdateStatus(string statusText, bool isLiveActive, bool isPausedOrGaming)
    {
        _statusText.Text = statusText;
        if (isLiveActive)
        {
            _statusBadge.Background = UiTheme.Brush("#142D28");
            _statusBadge.BorderBrush = UiTheme.Brush("#245C4E");
            _statusText.Foreground = UiTheme.Brush("#6EE7B7");
        }
        else if (isPausedOrGaming)
        {
            _statusBadge.Background = UiTheme.Brush("#2F2515");
            _statusBadge.BorderBrush = UiTheme.Brush("#6B4E1B");
            _statusText.Foreground = UiTheme.Brush("#FCD34D");
        }
        else
        {
            _statusBadge.Background = UiTheme.Brush("#1E2533");
            _statusBadge.BorderBrush = UiTheme.Brush("#344057");
            _statusText.Foreground = UiTheme.Brush("#9AA6B8");
        }

        _isPausedOrGaming = isPausedOrGaming;
        if (IsVisible)
        {
            if (_isPausedOrGaming)
                StopPreview();
            else
                RefreshPreview();
        }
    }

    public void SyncFromSettings(AppSettings? appliedSettings = null)
    {
        if (appliedSettings != null)
        {
            StopPreview();
            DiscardPendingMediaFiles(appliedSettings);
            _appliedSettings = appliedSettings.Clone();
            _settings = _appliedSettings.Clone();
            _restoreOriginalOnApply = false;
            _awaitingApply = false;
        }

        RefreshSettingsControls();
    }

    public void ConfirmAppliedChanges()
    {
        if (!_awaitingApply)
            return;

        _awaitingApply = false;
        CompletePendingMediaFiles();
        UpdatePendingChanges();
    }

    public void ReportApplyFailure(string message)
    {
        MessageBox.Show(this, message, "SmartLiveWallpaper", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void RefreshSettingsControls()
    {
        _suppressEvents = true;
        try
        {
            _videoLabel.Text = File.Exists(_settings.VideoPath)
                ? $"Selected: {Path.GetFileName(_settings.VideoPath)}"
                : "No MP4 video selected";

            string staticDesc = File.Exists(_settings.StaticImagePath)
                ? $"{Path.GetFileName(_settings.StaticImagePath)}\nSource: {_settings.StaticSource}"
                : "No static wallpaper selected yet";
            _staticLabel.Text = staticDesc;

            LoadStaticThumbnail();

            _scaleCombo.SelectedItem = _settings.ScaleMode;
            _audioCheck.IsChecked = _settings.AudioEnabled;
            _volumeSlider.Value = Math.Clamp(_settings.Volume, 0, 100);
            _volumeLabel.Text = $"Volume: {_settings.Volume}%";

            _enabledCheck.IsChecked = _settings.Enabled;
            _gamingCheck.IsChecked = _settings.GamingModeEnabled;
            _batteryCheck.IsChecked = _settings.BatterySaverEnabled;
            _startupCheck.IsChecked = _settings.RunAtStartup;

            _gamesList.ItemsSource = null;
            _gamesList.ItemsSource = _settings.GameExecutables.ToList();
        }
        finally
        {
            _suppressEvents = false;
        }

        RefreshPreview();
        UpdatePendingChanges();
    }

    private void ApplyPendingChanges()
    {
        if (_awaitingApply || !HasPendingChanges())
            return;

        _applyChangesButton.IsEnabled = false;
        ApplyChangesResult result;
        try
        {
            result = _onApplyChanges(_settings.Clone(), _restoreOriginalOnApply);
        }
        catch (Exception ex)
        {
            result = new ApplyChangesResult(false, false, ex.Message);
        }

        if (!result.Succeeded)
        {
            MessageBox.Show(
                this,
                $"Could not apply changes. Your previous configuration is still active.\n\n{result.Error}",
                "SmartLiveWallpaper",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            UpdatePendingChanges();
            return;
        }

        _appliedSettings = _settings.Clone();
        _restoreOriginalOnApply = false;
        _awaitingApply = result.AwaitingPlayback;
        if (!_awaitingApply)
            CompletePendingMediaFiles();
        UpdatePendingChanges();
    }

    private void CancelPendingChanges()
    {
        if (_awaitingApply)
            return;

        StopPreview();
        DiscardPendingMediaFiles(_appliedSettings);
        _settings = _appliedSettings.Clone();
        _restoreOriginalOnApply = false;
        RefreshSettingsControls();
    }

    private void UpdatePendingChanges()
    {
        bool pending = HasPendingChanges();
        _changesIndicator.Text = _awaitingApply
            ? "Applying changes…"
            : pending ? "Unapplied changes" : "All changes applied";
        _changesIndicator.Foreground = _awaitingApply || pending
            ? UiTheme.Brush("#FCD34D")
            : UiTheme.Brush("#7F8CA1");
        _cancelChangesButton.IsEnabled = pending && !_awaitingApply;
        _applyChangesButton.IsEnabled = pending && !_awaitingApply;
    }

    private bool HasPendingChanges() =>
        _restoreOriginalOnApply ||
        _settings.Enabled != _appliedSettings.Enabled ||
        !string.Equals(_settings.VideoPath, _appliedSettings.VideoPath, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(_settings.StaticImagePath, _appliedSettings.StaticImagePath, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(_settings.StaticSource, _appliedSettings.StaticSource, StringComparison.OrdinalIgnoreCase) ||
        _settings.ScaleMode != _appliedSettings.ScaleMode ||
        _settings.AudioEnabled != _appliedSettings.AudioEnabled ||
        _settings.Volume != _appliedSettings.Volume ||
        _settings.GamingModeEnabled != _appliedSettings.GamingModeEnabled ||
        _settings.BatterySaverEnabled != _appliedSettings.BatterySaverEnabled ||
        _settings.RunAtStartup != _appliedSettings.RunAtStartup ||
        !_settings.GameExecutables.SequenceEqual(_appliedSettings.GameExecutables, StringComparer.OrdinalIgnoreCase);

    private void CompletePendingMediaFiles()
    {
        foreach (string path in _pendingMediaFiles)
        {
            if (!IsUsedBySettings(path, _settings))
                SettingsStore.CleanupSupersededFile(path);
        }
        _pendingMediaFiles.Clear();
    }

    private void DiscardPendingMediaFiles(AppSettings keep)
    {
        foreach (string path in _pendingMediaFiles)
        {
            if (!IsUsedBySettings(path, keep))
                SettingsStore.CleanupSupersededFile(path);
        }
        _pendingMediaFiles.Clear();
    }

    private static bool IsUsedBySettings(string path, AppSettings settings) =>
        string.Equals(path, settings.VideoPath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(path, settings.StaticImagePath, StringComparison.OrdinalIgnoreCase);

    private void UpdateDraftAfterEdit()
    {
        RefreshSettingsControls();
    }

    private void LoadStaticThumbnail()
    {
        try
        {
            if (File.Exists(_settings.StaticImagePath))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 320;
                bmp.UriSource = new Uri(_settings.StaticImagePath);
                bmp.EndInit();
                bmp.Freeze();
                _staticThumb.Source = bmp;
                return;
            }
        }
        catch { }
        _staticThumb.Source = null;
    }

    private void RefreshPreview()
    {
        if (!IsVisible)
        {
            StopPreview();
            return;
        }

        var stretch = WallpaperManager.ToWpfStretch(_settings.ScaleMode);
        _previewMedia.Stretch = stretch;
        _previewImage.Stretch = stretch;

        if (_settings.Enabled && !_isPausedOrGaming && File.Exists(_settings.VideoPath))
        {
            _previewImage.Visibility = Visibility.Collapsed;
            _previewEmptyText.Visibility = Visibility.Collapsed;
            _previewMedia.Visibility = Visibility.Visible;

            if (!string.Equals(_loadedPreviewVideo, _settings.VideoPath, StringComparison.OrdinalIgnoreCase))
            {
                _previewMedia.Stop();
                _previewMedia.Source = new Uri(_settings.VideoPath);
                _loadedPreviewVideo = _settings.VideoPath;
            }

            if (!_previewActive)
            {
                _previewActive = true;
                _previewMedia.Play();
            }
            return;
        }

        StopPreview();

        if (File.Exists(_settings.StaticImagePath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 640;
                bmp.UriSource = new Uri(_settings.StaticImagePath);
                bmp.EndInit();
                bmp.Freeze();
                _previewImage.Source = bmp;
                _previewImage.Visibility = Visibility.Visible;
                _previewEmptyText.Visibility = Visibility.Collapsed;
                return;
            }
            catch { }
        }

        _previewImage.Visibility = Visibility.Collapsed;
        _previewEmptyText.Visibility = Visibility.Visible;
    }

    private void ResumePreviewIfVisible()
    {
        if (IsVisible)
            RefreshPreview();
    }

    private void StopPreview()
    {
        _previewActive = false;
        try
        {
            _previewMedia.Stop();
            _previewMedia.Close();
        }
        catch { }
        _loadedPreviewVideo = string.Empty;
        _previewMedia.Visibility = Visibility.Collapsed;
    }

    private void ChooseVideo()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose MP4 Live Wallpaper",
            Filter = "MP4 Video (*.mp4)|*.mp4"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        StopPreview();
        _settings.VideoPath = SettingsStore.ImportMedia(dlg.FileName, "video");
        _pendingMediaFiles.Add(_settings.VideoPath);
        _settings.Enabled = true;

        // Automatically extract static fallback image if none is set or previous static was auto-extracted.
        if (string.IsNullOrEmpty(_settings.StaticImagePath) ||
            !File.Exists(_settings.StaticImagePath) ||
            string.Equals(_settings.StaticSource, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var extracted = WallpaperManager.ExtractAutomaticFrame(_settings.VideoPath);
            if (!string.IsNullOrEmpty(extracted))
            {
                _settings.StaticImagePath = extracted;
                _settings.StaticSource = "auto";
                _pendingMediaFiles.Add(extracted);
            }
        }

        UpdateDraftAfterEdit();
    }

    private void ChooseStaticImage()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose Static Wallpaper",
            Filter = "Images (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        _settings.StaticImagePath = SettingsStore.ImportMedia(dlg.FileName, "static");
        _pendingMediaFiles.Add(_settings.StaticImagePath);
        _settings.StaticSource = "custom";
        UpdateDraftAfterEdit();
    }

    private void OpenFramePicker()
    {
        if (!File.Exists(_settings.VideoPath))
        {
            MessageBox.Show(this, "Please select an MP4 live wallpaper video first.", "SmartLiveWallpaper", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        StopPreview();
        var picker = new FramePickerWindow(_settings.VideoPath, this);
        if (picker.ShowDialog() == true && !string.IsNullOrEmpty(picker.CapturedImagePath))
        {
            _settings.StaticImagePath = picker.CapturedImagePath;
            _settings.StaticSource = "frame";
            _pendingMediaFiles.Add(picker.CapturedImagePath);
            UpdateDraftAfterEdit();
        }
        else
        {
            RefreshPreview();
        }
    }

    private void AddGameFromText()
    {
        var normalized = AppSettings.NormalizeExeName(_newGameBox.Text);
        if (string.IsNullOrWhiteSpace(normalized))
            return;

        if (!_settings.GameExecutables.Any(g => string.Equals(g, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.GameExecutables.Add(normalized);
            UpdateDraftAfterEdit();
        }
        _newGameBox.Clear();
    }

    private void BrowseGameExe()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Game Executable",
            Filter = "Executable (*.exe)|*.exe"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        var normalized = AppSettings.NormalizeExeName(dlg.FileName);
        if (!string.IsNullOrWhiteSpace(normalized) &&
            !_settings.GameExecutables.Any(g => string.Equals(g, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.GameExecutables.Add(normalized);
            UpdateDraftAfterEdit();
        }
    }

    private void RemoveSelectedGame()
    {
        if (_gamesList.SelectedItem is not string selected)
            return;

        _settings.GameExecutables.RemoveAll(g => string.Equals(g, selected, StringComparison.OrdinalIgnoreCase));
        UpdateDraftAfterEdit();
    }

    private void ResetDefaultGames()
    {
        _settings.GameExecutables = new(AppSettings.DefaultGames);
        UpdateDraftAfterEdit();
    }
}
