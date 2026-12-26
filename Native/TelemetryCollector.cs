using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicIsland.Native
{
    public class SystemTelemetryData
    {
        public int CpuUsagePercent { get; set; }
        public int MemoryUsagePercent { get; set; }
        public bool HasBattery { get; set; }
        public int BatteryPercent { get; set; }
        public bool IsCharging { get; set; }
    }

    public class TelemetryCollector
    {
        public event Action<SystemTelemetryData>? OnTelemetryUpdated;

        private PerformanceCounter? _cpuCounter;
        private CancellationTokenSource? _cts;
        private bool _isRunning = false;

        public void Start()
        {
            if (_isRunning) return;
            _isRunning = true;
            _cts = new CancellationTokenSource();

            Task.Run(() => InitAndPollLoop(_cts.Token));
        }

        public void Stop()
        {
            _cts?.Cancel();
            _isRunning = false;
        }

        private async Task InitAndPollLoop(CancellationToken token)
        {
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _cpuCounter.NextValue();
            }
            catch
            {
                _cpuCounter = null;
            }

            while (!token.IsCancellationRequested)
            {
                try
                {
                    var data = collectMetrics();
                    OnTelemetryUpdated?.Invoke(data);
                }
                catch { }

                try
                {
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            try { _cpuCounter?.Dispose(); } catch { }
            _cpuCounter = null;
        }

        private SystemTelemetryData collectMetrics()
        {
            var data = new SystemTelemetryData();

            if (_cpuCounter != null)
            {
                try { data.CpuUsagePercent = Math.Clamp((int)Math.Round(_cpuCounter.NextValue()), 0, 100); } catch { data.CpuUsagePercent = 0; }
            }
            else
            {
                data.CpuUsagePercent = 0;
            }

            if (GetSystemPowerStatus(out SYSTEM_POWER_STATUS powerStatus))
            {
                data.BatteryPercent = powerStatus.BatteryLifePercent != 255 ? powerStatus.BatteryLifePercent : 100;
                data.IsCharging = (powerStatus.ACLineStatus == 1);
                data.HasBattery = (powerStatus.BatteryFlag & 128) == 0 && powerStatus.BatteryLifePercent != 255;
            }
            else
            {
                data.BatteryPercent = 100;
                data.IsCharging = true;
            }

            var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref memory)) data.MemoryUsagePercent = (int)memory.dwMemoryLoad;

            return data;
        }

        #region Native Battery API
        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte Reserved1;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
        #endregion
    }
}
