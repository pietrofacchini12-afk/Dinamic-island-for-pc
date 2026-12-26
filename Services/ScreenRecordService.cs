using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using WinRT;

namespace DynamicIsland.Services
{
    /// <summary>
    /// Records one monitor to an H.264 MP4 using Windows.Graphics.Capture (video only, no sound).
    /// It used to just open the Snipping Tool and show "recording", whether or not anything was recorded.
    /// </summary>
    public sealed class ScreenRecordService
    {
        private const uint Fps = 30;
        private static readonly TimeSpan MinFrameGap = TimeSpan.FromSeconds(1.0 / (Fps + 4));
        private const int IdleRepeatMs = 200;

        /// <summary>A captured image that can be sent more than once; it is freed after the last use.</summary>
        private sealed class Shot
        {
            private readonly Direct3D11CaptureFrame _frame;
            private int _uses = 1;
            public Shot(Direct3D11CaptureFrame frame) => _frame = frame;
            public IDirect3DSurface Surface => _frame.Surface;
            public void Use() => Interlocked.Increment(ref _uses);
            public void Release() { if (Interlocked.Decrement(ref _uses) == 0) _frame.Dispose(); }
        }

        private IDirect3DDevice? _device;
        private Direct3D11CaptureFramePool? _pool;
        private GraphicsCaptureSession? _session;
        private Direct3D11CaptureFrame? _pending;
        private readonly object _frameLock = new();
        private readonly AutoResetEvent _frameReady = new(false);
        private readonly ManualResetEvent _stop = new(false);
        private Shot? _current;
        private TimeSpan _lastTimestamp = TimeSpan.MinValue;
        private bool _lastSent;
        private Task? _encoding;

        public bool IsRecording { get; private set; }
        public DateTime StartedAt { get; private set; }
        public string OutputPath { get; private set; } = string.Empty;

        /// <summary>Raised (on any thread) when recording starts, stops or fails. The string is an error or null.</summary>
        public event Action<bool, string?>? OnRecordingStateChanged;

        public async Task StartAsync(IntPtr monitor, string? folder = null)
        {
            if (IsRecording) return;
            try
            {
                if (!GraphicsCaptureSession.IsSupported())
                    throw new NotSupportedException("este Windows não permite capturar a tela");

                folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Dynamic Island");
                Directory.CreateDirectory(folder);
                OutputPath = Path.Combine(folder, $"Gravação {DateTime.Now:yyyy-MM-dd HH.mm.ss}.mp4");

                _stop.Reset();
                _frameReady.Reset();
                _lastTimestamp = TimeSpan.MinValue;
                _lastSent = false;

                var item = CaptureInterop.CreateItemForMonitor(monitor);
                _device = CaptureInterop.CreateDevice();
                _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 6, item.Size);
                _pool.FrameArrived += Pool_FrameArrived;
                _session = _pool.CreateCaptureSession(item);

                // H.264 needs even dimensions
                uint width = (uint)(item.Size.Width & ~1), height = (uint)(item.Size.Height & ~1);
                var props = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)item.Size.Width, (uint)item.Size.Height);
                var source = new MediaStreamSource(new VideoStreamDescriptor(props)) { BufferTime = TimeSpan.Zero };
                source.Starting += Source_Starting;
                source.SampleRequested += Source_SampleRequested;

                var profile = new MediaEncodingProfile { Container = new ContainerEncodingProperties { Subtype = MediaEncodingSubtypes.Mpeg4 } };
                profile.Video = VideoEncodingProperties.CreateH264();
                profile.Video.Width = width;
                profile.Video.Height = height;
                profile.Video.Bitrate = Math.Clamp(width * height * 4, 4_000_000, 24_000_000);
                profile.Video.FrameRate.Numerator = Fps;
                profile.Video.FrameRate.Denominator = 1;
                profile.Video.PixelAspectRatio.Numerator = 1;
                profile.Video.PixelAspectRatio.Denominator = 1;

                _session.StartCapture();

                var file = new FileStream(OutputPath, FileMode.Create, FileAccess.ReadWrite);
                PrepareTranscodeResult prepared;
                try
                {
                    prepared = await new MediaTranscoder { HardwareAccelerationEnabled = true }
                        .PrepareMediaStreamSourceTranscodeAsync(source, file.AsRandomAccessStream(), profile);
                    if (!prepared.CanTranscode)
                        throw new InvalidOperationException($"codificador de vídeo indisponível ({prepared.FailureReason})");
                }
                catch
                {
                    file.Dispose();
                    throw;
                }

                StartedAt = DateTime.Now;
                IsRecording = true;
                OnRecordingStateChanged?.Invoke(true, null);
                _encoding = Task.Run(() => EncodeAsync(prepared, file));
            }
            catch (Exception ex)
            {
                App.LogException(ex);
                Cleanup();
                DeleteOutput();
                IsRecording = false;
                OnRecordingStateChanged?.Invoke(false, ex.Message);
            }
        }

        private async Task EncodeAsync(PrepareTranscodeResult prepared, FileStream file)
        {
            string? error = null;
            try
            {
                await prepared.TranscodeAsync();
                await file.FlushAsync();
            }
            catch (Exception ex)
            {
                App.LogException(ex);
                error = ex.Message;
            }
            finally
            {
                file.Dispose();
                Cleanup();
                IsRecording = false;
            }
            if (error != null) DeleteOutput();
            OnRecordingStateChanged?.Invoke(false, error);
        }

        /// <summary>Stops and waits until the MP4 is completely written.</summary>
        public async Task StopAsync()
        {
            _stop.Set();
            if (_encoding != null) await _encoding;
        }

        private void Pool_FrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            try
            {
                var frame = sender.TryGetNextFrame();
                if (frame == null) return;
                lock (_frameLock)
                {
                    _pending?.Dispose(); // the encoder is behind: keep only the newest frame
                    _pending = frame;
                }
                _frameReady.Set();
            }
            catch (ObjectDisposedException) { }
        }

        // Same clock as the capture (QPC)
        private static TimeSpan Now => TimeSpan.FromSeconds(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);

        private bool TakePending()
        {
            Direct3D11CaptureFrame? frame;
            lock (_frameLock) { frame = _pending; _pending = null; }
            if (frame == null) return false;
            _current?.Release();
            _current = new Shot(frame);
            return true;
        }

        /// <summary>
        /// Waits for the next image. Windows only delivers one when something changes on the screen, so while it is
        /// still the last image is repeated; otherwise the video would lose every still part at its end.
        /// </summary>
        private Shot? NextShot()
        {
            while (true)
            {
                int signal = WaitHandle.WaitAny(new WaitHandle[] { _stop, _frameReady }, IdleRepeatMs);
                if (signal != 0 && _lastTimestamp != TimeSpan.MinValue)
                {
                    // 60-144 Hz screens deliver more images than we record: wait and use the newest one
                    var wait = MinFrameGap - (Now - _lastTimestamp);
                    if (wait > TimeSpan.Zero) _stop.WaitOne(wait);
                }
                TakePending();
                if (signal == 0)
                {
                    if (_lastSent || _current == null) return null;
                    _lastSent = true; // the last image marks the real end of the video
                    return _current;
                }
                if (_current != null) return _current;
            }
        }

        private void Source_Starting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
        {
            while (_current == null && WaitHandle.WaitAny(new WaitHandle[] { _stop, _frameReady }) == 1) TakePending();
            args.Request.SetActualStartPosition(Now);
            _frameReady.Set(); // the first sample is this same image
        }

        private void Source_SampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            try
            {
                var shot = NextShot();
                if (shot == null)
                {
                    args.Request.Sample = null; // end of the video
                    return;
                }
                _lastTimestamp = Now;
                var sample = MediaStreamSample.CreateFromDirect3D11Surface(shot.Surface, _lastTimestamp);
                shot.Use();
                sample.Processed += (s, e) => shot.Release(); // the surface must stay alive until encoded
                args.Request.Sample = sample;
            }
            catch (Exception ex)
            {
                App.LogException(ex);
                args.Request.Sample = null;
            }
        }

        private void Cleanup()
        {
            if (_pool != null) _pool.FrameArrived -= Pool_FrameArrived;
            _session?.Dispose();
            _pool?.Dispose();
            lock (_frameLock) { _pending?.Dispose(); _pending = null; }
            _current?.Release();
            _current = null;
            _device?.Dispose();
            _session = null;
            _pool = null;
            _device = null;
        }

        private void DeleteOutput()
        {
            try { if (File.Exists(OutputPath)) File.Delete(OutputPath); } catch { }
        }
    }

    internal static class CaptureInterop
    {
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            IntPtr CreateForWindow(IntPtr window, ref Guid iid);
            IntPtr CreateForMonitor(IntPtr monitor, ref Guid iid);
        }

        [DllImport("combase.dll", PreserveSig = false)]
        private static extern void RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
        [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void WindowsCreateString(string source, int length, out IntPtr hstring);
        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(IntPtr hstring);
        [DllImport("d3d11.dll", PreserveSig = false)]
        private static extern void D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels,
            uint levelCount, uint sdkVersion, out IntPtr device, IntPtr level, IntPtr context);
        [DllImport("d3d11.dll", PreserveSig = false)]
        private static extern void CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        public static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitor)
        {
            const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
            var interopId = typeof(IGraphicsCaptureItemInterop).GUID;
            var itemId = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); // IGraphicsCaptureItem
            WindowsCreateString(className, className.Length, out var name);
            try
            {
                RoGetActivationFactory(name, ref interopId, out var factory);
                try
                {
                    var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
                    IntPtr abi = interop.CreateForMonitor(monitor, ref itemId);
                    try { return GraphicsCaptureItem.FromAbi(abi); }
                    finally { Marshal.Release(abi); }
                }
                finally { Marshal.Release(factory); }
            }
            finally { WindowsDeleteString(name); }
        }

        public static IDirect3DDevice CreateDevice()
        {
            const uint bgraSupport = 0x20;
            IntPtr d3d;
            try { D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, bgraSupport, IntPtr.Zero, 0, 7, out d3d, IntPtr.Zero, IntPtr.Zero); }
            catch { D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, bgraSupport, IntPtr.Zero, 0, 7, out d3d, IntPtr.Zero, IntPtr.Zero); } // WARP
            try
            {
                var dxgiId = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C"); // IDXGIDevice
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, ref dxgiId, out var dxgi));
                try
                {
                    CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var abi);
                    try { return MarshalInterface<IDirect3DDevice>.FromAbi(abi); }
                    finally { Marshal.Release(abi); }
                }
                finally { Marshal.Release(dxgi); }
            }
            finally { Marshal.Release(d3d); }
        }
    }
}
