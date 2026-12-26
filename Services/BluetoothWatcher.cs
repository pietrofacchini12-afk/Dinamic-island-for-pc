using System;
using System.Collections.Generic;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace DynamicIsland.Services
{
    /// <summary>Tells when a Bluetooth device connects or disconnects. Only listens: it never pairs or changes anything.</summary>
    public class BluetoothWatcher
    {
        private readonly List<DeviceWatcher> _watchers = new();
        private readonly Dictionary<string, string> _names = new();
        private readonly Dictionary<string, DateTime> _lastEvent = new(); // some headphones show up twice (classic + low energy)

        /// <summary>Name, connected. Raised on a background thread.</summary>
        public event Action<string, bool>? Changed;
        public int ConnectedCount { get { lock (_names) return _names.Count; } }
        public bool IsReady { get; private set; }

        public void Start()
        {
            foreach (var selector in new[]
            {
                BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
                BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected)
            })
            {
                bool listed = false; // the first ones were already connected
                var watcher = DeviceInformation.CreateWatcher(selector);
                watcher.Added += (s, d) =>
                {
                    lock (_names) _names[d.Id] = d.Name;
                    if (listed) Raise(d.Name, true);
                };
                watcher.Removed += (s, d) =>
                {
                    string? name;
                    lock (_names) { if (!_names.Remove(d.Id, out name)) return; }
                    Raise(name, false);
                };
                watcher.Updated += (s, d) => { }; // without a handler here Windows does not send the Removed event
                watcher.EnumerationCompleted += (s, e) => { listed = true; IsReady = true; };
                watcher.Start();
                _watchers.Add(watcher);
            }
        }

        private void Raise(string name, bool connected)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string key = name + connected;
            lock (_names)
            {
                if (_lastEvent.TryGetValue(key, out var last) && (DateTime.Now - last).TotalSeconds < 5) return;
                _lastEvent[key] = DateTime.Now;
            }
            Changed?.Invoke(name, connected);
        }

        public void Stop()
        {
            foreach (var w in _watchers)
                if (w.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) w.Stop();
            _watchers.Clear();
        }
    }
}
