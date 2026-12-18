using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SmartLiveWallpaper.Models;
using SmartLiveWallpaper.Services;
using static SmartLiveWallpaper.Services.NativeMethods;

namespace SmartLiveWallpaper.Worker;

[ComVisible(true), Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMediaEngineNotify { void EventNotify(int id, IntPtr detail, int error); }

// Use Windows' Media Engine for HEVC: WPF's legacy player can advance its
// clock while presenting the video track far behind the audio.
internal sealed class HevcPlayback : IDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Action<string> _fail;
    private readonly Action _opened;
    private long _playingAt, _endedAt;
    private IEngine? _engine;
    private IntPtr _target;
    private bool _started;
    private int _cycles;
    private WallpaperScaleMode _scale;
    private int _width, _height;

    public HevcPlayback(Action opened, Action<string> fail)
    {
        _opened = opened;
        _fail = fail;
    }

    public static bool IsHevc(string path)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic file = shell.NameSpace(Path.GetDirectoryName(path)).ParseName(Path.GetFileName(path));
            string? codec = file.ExtendedProperty("System.Video.Compression");
            return string.Equals(codec, "{43564548-0000-0010-8000-00AA00389B71}", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; } // Unknown metadata: retain normal WPF playback.
    }

    public TimeSpan Position => TimeSpan.FromSeconds(_engine?.GetCurrentTime() ?? 0);

    public void Start(IntPtr parent, string path, WallpaperScaleMode scale, bool sound, int volume)
    {
        _target = CreateWindowEx(0, "Static", "", WS_VISIBLE | WS_CHILD | SS_BLACKRECT,
            0, 0, 1, 1, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_target == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        Resize(parent, scale);
        MFStartup(0x20070, 0);
        _started = true;
        MFCreateAttributes(out var attributes, 2);
        try
        {
            attributes.SetUnknown(new Guid("c60381b8-83a4-41f8-a3d0-de05076849a9"), new Notify(OnEvent));
            attributes.SetUInt64(new Guid("d988879b-67c9-4d92-baa7-6eadd446039d"), _target.ToInt64());
            var type = Type.GetTypeFromCLSID(new Guid("b44392da-499b-446b-a4cb-005fead0e6d5"), true)!;
            var factory = (IFactory)Activator.CreateInstance(type)!;
            factory.CreateInstance(0, attributes, out var engine);
            _engine = (IEngine)engine;
        }
        finally { Marshal.ReleaseComObject(attributes); }
        SetAudio(sound, volume);
        _engine.SetSource(new Uri(path).AbsoluteUri);
        _engine.SetPlaybackRate(1.0);
        _engine.Play();
    }

    public void SetAudio(bool sound, int volume)
    {
        _engine?.SetMuted(!sound);
        _engine?.SetVolume(volume / 100.0);
    }

    public void Resize(IntPtr parent, WallpaperScaleMode scale)
    {
        _scale = scale;
        if (_target == IntPtr.Zero || !GetClientRect(parent, out var rect)) return;
        _width = rect.Right;
        _height = rect.Bottom;
        MoveWindow(_target, 0, 0, _width, _height, true);
        UpdateVideo();
    }

    private void UpdateVideo()
    {
        if (_engine == null || !_engine.HasVideo() || _width <= 0 || _height <= 0) return;
        _engine.GetVideoAspectRatio(out int w, out int h);
        if (w <= 0 || h <= 0) return;
        var source = new NormalizedRect { Right = 1, Bottom = 1 };
        var dest = new RECT { Right = _width, Bottom = _height };
        double ratio = (double)w * _height / (h * (double)_width);
        if (_scale == WallpaperScaleMode.Fill)
        {
            source.Left = (float)Math.Max(0, (1 - 1 / ratio) / 2);
            source.Top = (float)Math.Max(0, (1 - ratio) / 2);
            source.Right -= source.Left;
            source.Bottom -= source.Top;
        }
        else if (_scale == WallpaperScaleMode.Fit)
        {
            dest.Left = (int)Math.Max(0, _width * (1 - ratio) / 2);
            dest.Top = (int)Math.Max(0, _height * (1 - 1 / ratio) / 2);
            dest.Right -= dest.Left;
            dest.Bottom -= dest.Top;
        }
        _engine.UpdateVideoStream(source, dest, 0xff000000);
    }

    private void OnEvent(int id, IntPtr detail, int error)
    {
        if (id is not (5 or 10 or 13 or 19) || _dispatcher.HasShutdownStarted) return;
        long timestamp = Stopwatch.GetTimestamp();
        _dispatcher.BeginInvoke(() =>
        {
            if (_engine == null) return;
            try
            {
                switch (id)
                {
                    case 5: // ERROR
                        _fail($"Media Engine error {detail}, HRESULT 0x{error:X8}.");
                        break;
                    case 10: // LOADEDMETADATA
                        if (!_engine.HasVideo()) { _fail("Missing video track."); return; }
                        UpdateVideo();
                        _opened();
                        break;
                    case 13: // PLAYING
                        if (_playingAt == 0) _playingAt = timestamp;
                        break;
                    case 19: // ENDED
                        // Only measure initial cycles. Never use the clock to trigger a seek.
                        if (_cycles < 3 && _playingAt != 0)
                        {
                            double elapsed = Stopwatch.GetElapsedTime(_playingAt, timestamp).TotalSeconds;
                            string gap = _endedAt == 0 ? "initial" :
                                $"{Stopwatch.GetElapsedTime(_endedAt, _playingAt).TotalMilliseconds:F1}ms";
                            int rendered = _engine.GetStatistics(0, out var frames);
                            int dropped = _engine.GetStatistics(1, out var drops);
                            SettingsStore.Log($"HEVC cycle {++_cycles}: source={_engine.GetDuration():F3}s, " +
                                $"elapsed={elapsed:F3}s, preceding gap={gap}, rate={_engine.GetPlaybackRate()}, " +
                                $"rendered={(rendered == 0 ? frames.Value : -1)}, dropped={(dropped == 0 ? drops.Value : -1)}.");
                        }
                        _endedAt = timestamp;
                        _playingAt = 0;
                        _engine.SetCurrentTime(0);
                        _engine.Play();
                        break;
                }
            }
            catch (Exception ex) { _fail(ex.Message); }
        });
    }

    public void Dispose()
    {
        if (_engine != null)
        {
            _engine.Shutdown();
            Marshal.ReleaseComObject(_engine);
            _engine = null;
        }
        if (_started) MFShutdown();
        if (_target != IntPtr.Zero && IsWindow(_target)) DestroyWindow(_target);
        _target = IntPtr.Zero;
        _started = false;
    }

    [DllImport("mfplat.dll", PreserveSig = false)]
    private static extern void MFStartup(int version, int flags);
    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();
    [DllImport("mfplat.dll", PreserveSig = false)]
    private static extern void MFCreateAttributes(out IAttributes attributes, int count);

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Notify(Action<int, IntPtr, int> callback) : IMediaEngineNotify
    {
        public void EventNotify(int id, IntPtr detail, int error) => callback(id, detail, error);
    }

    // Partial COM projections from mfobjects.h and mfmediaengine.h.
    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAttributes
    {
        void _VtblGap1_19();
        void SetUInt64(in Guid key, long value);
        void _VtblGap2_4();
        void SetUnknown(in Guid key, [MarshalAs(UnmanagedType.IUnknown)] object value);
    }

    [ComImport, Guid("4d645ace-26aa-4688-9be1-df3516990b93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFactory
    {
        void CreateInstance(int flags, IAttributes attributes, [MarshalAs(UnmanagedType.IUnknown)] out object engine);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NormalizedRect { public float Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Statistic { [FieldOffset(8)] public int Value; }

    [ComImport, Guid("83015ead-b1e6-40d0-a98a-37145ffe1ad1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEngine
    {
        void _VtblGap1_3();
        void SetSource([MarshalAs(UnmanagedType.BStr)] string url);
        void _VtblGap2_9();
        [PreserveSig] double GetCurrentTime();
        void SetCurrentTime(double time);
        void _VtblGap3_1();
        [PreserveSig] double GetDuration();
        void _VtblGap4_3();
        [PreserveSig] double GetPlaybackRate();
        void SetPlaybackRate(double rate);
        void _VtblGap5_7();
        void Play();
        void _VtblGap6_2();
        void SetMuted(bool muted);
        void _VtblGap7_1();
        void SetVolume(double volume);
        [PreserveSig] bool HasVideo();
        void _VtblGap8_2();
        void GetVideoAspectRatio(out int width, out int height);
        [PreserveSig] int Shutdown();
        void _VtblGap9_3();
        [PreserveSig] int GetStatistics(int id, out Statistic value);
        void UpdateVideoStream(in NormalizedRect source, in RECT destination, in uint border);
    }
}
