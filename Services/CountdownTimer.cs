using System;

namespace DynamicIsland.Services
{
    /// <summary>Countdown that follows the clock, so it stays right after the PC sleeps. Time comes in as a parameter to be testable.</summary>
    public class CountdownTimer
    {
        private DateTime _end;
        private TimeSpan _left;

        public TimeSpan Total { get; private set; }
        public bool IsActive { get; private set; }
        public bool IsPaused { get; private set; }

        public void Start(TimeSpan length, DateTime now)
        {
            Total = length;
            _end = now + length;
            IsActive = true;
            IsPaused = false;
        }

        public TimeSpan Remaining(DateTime now)
        {
            if (!IsActive) return TimeSpan.Zero;
            var left = IsPaused ? _left : _end - now;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        public void TogglePause(DateTime now)
        {
            if (!IsActive) return;
            if (IsPaused) _end = now + _left;
            else _left = Remaining(now);
            IsPaused = !IsPaused;
        }

        public void Add(TimeSpan extra)
        {
            if (!IsActive) return;
            Total += extra;
            if (IsPaused) _left += extra; else _end += extra;
        }

        public void Cancel() => IsActive = IsPaused = false;

        /// <summary>True once, when the time is over.</summary>
        public bool CheckFinished(DateTime now)
        {
            if (!IsActive || IsPaused || now < _end) return false;
            Cancel();
            return true;
        }

        /// <summary>"90", "1:30" (minutes:seconds) or "1h30". Null when it makes no sense or passes 24 h.</summary>
        public static TimeSpan? Parse(string text)
        {
            var m = System.Text.RegularExpressions.Regex.Match(text.Trim().ToLowerInvariant(),
                @"^(?:(?<h>\d{1,2})\s*h\s*(?<hm>\d{1,2})?\s*(?:m|min)?|(?<m>\d{1,4})\s*(?:m|min|minutos?)?|(?<m>\d{1,4}):(?<s>\d{2}))$");
            if (!m.Success) return null;
            int Get(string g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value) : 0;
            var t = new TimeSpan(Get("h"), Get("hm") + Get("m"), Get("s"));
            return t > TimeSpan.Zero && t <= TimeSpan.FromHours(24) ? t : null;
        }
    }
}
