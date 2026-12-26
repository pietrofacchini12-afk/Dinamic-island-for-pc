using System;
using System.Runtime.InteropServices;

namespace DynamicIsland.Native
{
    public static class AudioDeviceManager
    {
        private const int eRender = 0;
        private const int eMultimedia = 1;
        private const int CLSCTX_ALL = 23;

        private static IAudioEndpointVolume? _volumeControl;
        private static string _currentDeviceId = string.Empty;
        private static Guid _eventContext = Guid.Empty;

        public static void Initialize()
        {
            try
            {
                var deviceEnumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();

                if (deviceEnumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out var device) != 0 || device == null)
                {
                    _volumeControl = null;
                    _currentDeviceId = string.Empty;
                    return;
                }

                device.GetId(out string id);

                var guid = typeof(IAudioEndpointVolume).GUID;
                if (device.Activate(ref guid, CLSCTX_ALL, IntPtr.Zero, out var volumeInterface) != 0)
                {
                    _volumeControl = null;
                    _currentDeviceId = string.Empty;
                    return;
                }

                _volumeControl = (IAudioEndpointVolume)volumeInterface;
                _currentDeviceId = id ?? string.Empty;
            }
            catch (Exception ex)
            {
                _volumeControl = null;
                _currentDeviceId = string.Empty;
                System.Diagnostics.Debug.WriteLine($"AudioDeviceManager Init Error: {ex.Message}");
            }
        }

        /// <summary>
        /// Re-binds to the default output device when the user switched it (headphones, HDMI, ...).
        /// Previously the app kept controlling the device that was default at startup.
        /// </summary>
        public static void RefreshIfDefaultDeviceChanged()
        {
            try
            {
                var deviceEnumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (deviceEnumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out var device) != 0 || device == null)
                {
                    _volumeControl = null;
                    _currentDeviceId = string.Empty;
                    return;
                }

                device.GetId(out string id);
                if (_volumeControl == null || !string.Equals(id, _currentDeviceId, StringComparison.Ordinal))
                {
                    Initialize();
                }
            }
            catch { }
        }

        public static float GetVolume()
        {
            if (_volumeControl == null) return 0;
            try
            {
                return _volumeControl.GetMasterVolumeLevelScalar(out float volume) == 0
                    ? Math.Clamp(volume, 0f, 1f)
                    : 0;
            }
            catch
            {
                _volumeControl = null;
                return 0;
            }
        }

        public static void SetVolume(float volume)
        {
            if (_volumeControl == null) return;
            try
            {
                _volumeControl.SetMasterVolumeLevelScalar(Math.Clamp(volume, 0f, 1f), ref _eventContext);
            }
            catch
            {
                _volumeControl = null;
            }
        }

        public static bool Muted
        {
            get
            {
                try { return _volumeControl != null && _volumeControl.GetMute(out bool muted) == 0 && muted; }
                catch { return false; }
            }
            set
            {
                try { _volumeControl?.SetMute(value, ref _eventContext); }
                catch { _volumeControl = null; }
            }
        }

        public static bool IsAvailable => _volumeControl != null;
    }
}
