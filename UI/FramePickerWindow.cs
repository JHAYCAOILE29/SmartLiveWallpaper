using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SmartLiveWallpaper.Services;

namespace SmartLiveWallpaper.UI;

/// <summary>
/// Dark-mode dialog allowing the user to scrub an MP4 and capture a specific frame as the static wallpaper.
/// </summary>
public sealed class FramePickerWindow : Window
{
    private readonly string _videoPath;
    private readonly MediaElement _media;
    private readonly Slider _slider;
    private readonly TextBlock _timeText;
    private readonly Button _playPauseBtn;
    private readonly Button _captureBtn;
    private readonly DispatcherTimer _positionTimer;
    private bool _isPlaying;
    private bool _isDragging;

    public string? CapturedImagePath { get; private set; }

    public FramePickerWindow(string videoPath, Window? owner)
    {
        _videoPath = videoPath;
        Owner = owner;
        Title = "Select Static Wallpaper Frame";
        Width = 820;
        Height = 540;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = UiTheme.Brush("#0F1218");
        Foreground = UiTheme.Brush("#E8EDF4");

        SourceInitialized += (_, _) => NativeMethods.EnableDarkTitleBar(new WindowInteropHelper(this).Handle);

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var videoBorder = new Border
        {
            Background = Brushes.Black,
            BorderBrush = UiTheme.Brush("#262E3D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true
        };

        _media = new MediaElement
        {
            Source = new Uri(videoPath),
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            ScrubbingEnabled = true,
            IsMuted = true,
            Stretch = Stretch.Uniform
        };
        videoBorder.Child = _media;
        Grid.SetRow(videoBorder, 0);
        root.Children.Add(videoBorder);

        var controlsCard = new Border
        {
            Background = UiTheme.Brush("#171C26"),
            BorderBrush = UiTheme.Brush("#262E3D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 12, 0, 0)
        };

        var controlsGrid = new Grid();
        controlsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controlsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var scrubRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        scrubRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scrubRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scrubRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _playPauseBtn = UiTheme.CreateButton("Play", primary: false);
        _playPauseBtn.MinWidth = 72;
        _playPauseBtn.Click += (_, _) => TogglePlayback();
        Grid.SetColumn(_playPauseBtn, 0);
        scrubRow.Children.Add(_playPauseBtn);

        _slider = new Slider
        {
            Minimum = 0,
            Maximum = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 12, 0)
        };
        _slider.PreviewMouseLeftButtonDown += (_, _) => _isDragging = true;
        _slider.PreviewMouseLeftButtonUp += (_, _) =>
        {
            _isDragging = false;
            SeekToSlider();
        };
        _slider.ValueChanged += (_, _) =>
        {
            if (!_isPlaying || _isDragging)
                SeekToSlider();
        };
        Grid.SetColumn(_slider, 1);
        scrubRow.Children.Add(_slider);

        _timeText = new TextBlock
        {
            Text = "00:00 / 00:00",
            Foreground = UiTheme.Brush("#9AA6B8"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12
        };
        Grid.SetColumn(_timeText, 2);
        scrubRow.Children.Add(_timeText);

        Grid.SetRow(scrubRow, 0);
        controlsGrid.Children.Add(scrubRow);

        var actionRow = new DockPanel();
        var hint = new TextBlock
        {
            Text = "Scrub to any moment and capture a crisp static frame for gaming and battery mode.",
            Foreground = UiTheme.Brush("#9AA6B8"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        actionRow.Children.Add(hint);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(btns, Dock.Right);

        var cancelBtn = UiTheme.CreateButton("Cancel", primary: false);
        cancelBtn.Margin = new Thickness(8, 0, 8, 0);
        cancelBtn.Click += (_, _) => { DialogResult = false; Close(); };

        _captureBtn = UiTheme.CreateButton("Use This Frame", primary: true);
        _captureBtn.IsEnabled = false;
        _captureBtn.Click += async (_, _) => await CaptureCurrentFrameAsync();

        btns.Children.Add(cancelBtn);
        btns.Children.Add(_captureBtn);
        actionRow.Children.Add(btns);

        Grid.SetRow(actionRow, 1);
        controlsGrid.Children.Add(actionRow);

        controlsCard.Child = controlsGrid;
        Grid.SetRow(controlsCard, 1);
        root.Children.Add(controlsCard);

        Content = root;

        _positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _positionTimer.Tick += (_, _) => UpdatePositionUi();

        _media.MediaOpened += async (_, _) =>
        {
            if (_media.NaturalDuration.HasTimeSpan)
            {
                var total = _media.NaturalDuration.TimeSpan;
                _slider.Maximum = Math.Max(0.1, total.TotalSeconds);
                var initial = Math.Min(1.0, total.TotalSeconds * 0.1);
                _media.Position = TimeSpan.FromSeconds(initial);
                _slider.Value = initial;
            }
            await Task.Delay(180);
            _media.Pause();
            _isPlaying = false;
            _playPauseBtn.Content = "Play";
            _captureBtn.IsEnabled = true;
            UpdatePositionUi();
        };

        _media.MediaFailed += (_, e) =>
        {
            MessageBox.Show(this, $"Could not load video for frame selection: {e.ErrorException?.Message}", "SmartLiveWallpaper", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        Loaded += (_, _) =>
        {
            _media.Play();
            _positionTimer.Start();
        };

        Closed += (_, _) =>
        {
            _positionTimer.Stop();
            _media.Stop();
            _media.Close();
        };
    }

    private void TogglePlayback()
    {
        if (_isPlaying)
        {
            _media.Pause();
            _isPlaying = false;
            _playPauseBtn.Content = "Play";
        }
        else
        {
            _media.Play();
            _isPlaying = true;
            _playPauseBtn.Content = "Pause";
        }
    }

    private void SeekToSlider()
    {
        _media.Position = TimeSpan.FromSeconds(_slider.Value);
        UpdatePositionUi();
    }

    private void UpdatePositionUi()
    {
        if (!_isDragging && _isPlaying)
        {
            _slider.Value = _media.Position.TotalSeconds;
        }
        var cur = _media.Position;
        var tot = _media.NaturalDuration.HasTimeSpan ? _media.NaturalDuration.TimeSpan : TimeSpan.Zero;
        _timeText.Text = $"{cur:mm\\:ss} / {tot:mm\\:ss}";
    }

    private async Task CaptureCurrentFrameAsync()
    {
        try
        {
            _captureBtn.IsEnabled = false;
            if (_isPlaying)
            {
                _media.Pause();
                _isPlaying = false;
                _playPauseBtn.Content = "Play";
            }

            await Task.Delay(120);

            int width = _media.NaturalVideoWidth;
            int height = _media.NaturalVideoHeight;
            if (width <= 0 || height <= 0)
            {
                MessageBox.Show(this, "Video frame dimensions are not ready yet. Try playing briefly and pausing.", "SmartLiveWallpaper");
                _captureBtn.IsEnabled = true;
                return;
            }

            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(_media) { Stretch = Stretch.Uniform }, null, new Rect(0, 0, width, height));
            }
            rtb.Render(visual);

            Directory.CreateDirectory(SettingsStore.MediaRoot);
            string dest = Path.Combine(SettingsStore.MediaRoot, $"frame-{Guid.NewGuid():N}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(dest))
            {
                encoder.Save(fs);
            }

            CapturedImagePath = dest;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to capture frame: {ex.Message}", "SmartLiveWallpaper", MessageBoxButton.OK, MessageBoxImage.Error);
            _captureBtn.IsEnabled = true;
        }
    }
}
