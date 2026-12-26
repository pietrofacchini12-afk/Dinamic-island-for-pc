using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace DynamicIsland.Services
{
    public class MediaInfo
    {
        public string Title { get; set; } = "Nada tocando";
        public string Artist { get; set; } = "Dê play em qualquer app para controlar daqui";
        public BitmapSource? AlbumArt { get; set; }
        public bool IsPlaying { get; set; }
        public bool HasMedia { get; set; }
        public bool IsSpotify { get; set; }
        public TimeSpan Position { get; set; } = TimeSpan.Zero;
        public TimeSpan EndTime { get; set; } = TimeSpan.Zero;

        /// <summary>Moment at which <see cref="Position"/> was valid.</summary>
        public DateTimeOffset PositionTimestamp { get; set; } = DateTimeOffset.Now;

        public double ProgressPercent => EndTime.TotalSeconds > 0 ? Math.Clamp(Position.TotalSeconds / EndTime.TotalSeconds * 100.0, 0, 100) : 0;

        /// <summary>
        /// The media session only reports its timeline every few seconds (or only on seek/track change),
        /// so the progress bar used to stay frozen. Interpolate using the time elapsed since the report.
        /// </summary>
        public TimeSpan GetEstimatedPosition()
        {
            if (!IsPlaying) return Position;
            TimeSpan elapsed = DateTimeOffset.Now - PositionTimestamp;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            TimeSpan estimated = Position + elapsed;
            if (EndTime > TimeSpan.Zero && estimated > EndTime) estimated = EndTime;
            return estimated;
        }
    }

    public class MediaService : IDisposable
    {
        public event Action<MediaInfo>? OnMediaInfoChanged;

        private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
        private GlobalSystemMediaTransportControlsSession? _currentSession;
        private readonly object _sessionLock = new();
        private bool _isPlaying = false;
        private int _refreshVersion = 0;
        private bool _disposed = false;

        // Cache the album art so we don't decode the thumbnail (and recompute colors) on every
        // play/pause/timeline event.
        private string _lastArtKey = string.Empty;
        private BitmapSource? _lastArt;

        public bool IsPlaying() => _isPlaying;

        public async Task InitializeAsync()
        {
            try
            {
                _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                if (_sessionManager != null)
                {
                    _sessionManager.CurrentSessionChanged += SessionManager_CurrentSessionChanged;
                    _sessionManager.SessionsChanged += SessionManager_SessionsChanged;
                    UpdateCurrentSession();
                }
            }
            catch { }
        }

        private void SessionManager_CurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
        {
            UpdateCurrentSession();
        }

        private void SessionManager_SessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
        {
            UpdateCurrentSession();
        }

        private void UpdateCurrentSession()
        {
            if (_sessionManager == null || _disposed) return;

            lock (_sessionLock)
            {
                GlobalSystemMediaTransportControlsSession? newSession = null;
                try { newSession = _sessionManager.GetCurrentSession(); } catch { }

                if (_currentSession != null && newSession != null &&
                    _currentSession.SourceAppUserModelId == newSession.SourceAppUserModelId &&
                    ReferenceEquals(_currentSession, newSession))
                {
                    // Same session - nothing to rewire
                }
                else
                {
                    DetachCurrentSession();
                    _currentSession = newSession;

                    if (_currentSession != null)
                    {
                        _currentSession.MediaPropertiesChanged += CurrentSession_MediaPropertiesChanged;
                        _currentSession.PlaybackInfoChanged += CurrentSession_PlaybackInfoChanged;
                        _currentSession.TimelinePropertiesChanged += CurrentSession_TimelinePropertiesChanged;
                    }
                }
            }

            _ = RefreshMediaInfoAsync();
        }

        private void DetachCurrentSession()
        {
            if (_currentSession == null) return;
            try
            {
                _currentSession.MediaPropertiesChanged -= CurrentSession_MediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged -= CurrentSession_PlaybackInfoChanged;
                _currentSession.TimelinePropertiesChanged -= CurrentSession_TimelinePropertiesChanged;
            }
            catch { }
        }

        private void CurrentSession_TimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        {
            _ = RefreshMediaInfoAsync();
        }

        private void CurrentSession_PlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        {
            _ = RefreshMediaInfoAsync();
        }

        private void CurrentSession_MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        {
            _ = RefreshMediaInfoAsync();
        }

        public async Task RefreshMediaInfoAsync()
        {
            if (_disposed) return;

            // Events arrive on several threads at once; make sure an older (slower) refresh can never
            // overwrite the result of a newer one (e.g. showing the previous song's title).
            int version = Interlocked.Increment(ref _refreshVersion);

            var info = new MediaInfo();
            GlobalSystemMediaTransportControlsSession? session;
            lock (_sessionLock) session = _currentSession;

            if (session != null)
            {
                try
                {
                    string appId = session.SourceAppUserModelId ?? "";
                    info.IsSpotify = appId.ToLowerInvariant().Contains("spotify");

                    var mediaProps = await session.TryGetMediaPropertiesAsync();
                    var playbackInfo = session.GetPlaybackInfo();
                    var timelineProps = session.GetTimelineProperties();

                    if (mediaProps != null)
                    {
                        info.Title = string.IsNullOrWhiteSpace(mediaProps.Title) ? "Faixa desconhecida" : mediaProps.Title;
                        info.Artist = string.IsNullOrWhiteSpace(mediaProps.Artist) ? "" : mediaProps.Artist;
                        info.HasMedia = true;

                        if (mediaProps.Thumbnail != null)
                        {
                            string artKey = $"{appId}|{mediaProps.Title}|{mediaProps.Artist}|{mediaProps.AlbumTitle}";
                            if (artKey == _lastArtKey && _lastArt != null)
                            {
                                info.AlbumArt = _lastArt;
                            }
                            else
                            {
                                info.AlbumArt = await LoadThumbnailAsync(mediaProps.Thumbnail);
                                if (info.AlbumArt != null)
                                {
                                    _lastArtKey = artKey;
                                    _lastArt = info.AlbumArt;
                                }
                            }
                        }
                    }

                    if (playbackInfo != null)
                    {
                        info.IsPlaying = (playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
                        _isPlaying = info.IsPlaying;
                    }

                    if (timelineProps != null)
                    {
                        info.Position = timelineProps.Position;
                        info.EndTime = timelineProps.EndTime - timelineProps.StartTime;
                        if (info.EndTime < TimeSpan.Zero) info.EndTime = TimeSpan.Zero;

                        // LastUpdatedTime is when Position was sampled; fall back to "now" if the app
                        // reports nonsense (some apps leave it at year 1601).
                        var stamp = timelineProps.LastUpdatedTime;
                        info.PositionTimestamp = (stamp.Year > 2000 && stamp <= DateTimeOffset.Now.AddSeconds(5))
                            ? stamp
                            : DateTimeOffset.Now;
                    }
                }
                catch { }
            }
            else
            {
                _isPlaying = false;
            }

            if (version != Volatile.Read(ref _refreshVersion) || _disposed) return;
            OnMediaInfoChanged?.Invoke(info);
        }

        private static async Task<BitmapSource?> LoadThumbnailAsync(IRandomAccessStreamReference thumbnail)
        {
            try
            {
                using IRandomAccessStreamWithContentType stream = await thumbnail.OpenReadAsync();
                using var netStream = stream.AsStreamForRead();
                // Copy into memory first: BitmapImage needs a seekable stream
                using var memory = new MemoryStream();
                await netStream.CopyToAsync(memory);
                if (memory.Length == 0) return null;
                memory.Position = 0;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = memory;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private GlobalSystemMediaTransportControlsSession? CurrentSession
        {
            get { lock (_sessionLock) return _currentSession; }
        }

        public async Task TogglePlayPauseAsync()
        {
            var session = CurrentSession;
            if (session != null)
            {
                try { await session.TryTogglePlayPauseAsync(); } catch { }
            }
        }

        public async Task<bool> SeekAsync(TimeSpan position)
        {
            var session = CurrentSession;
            if (session == null) return false;
            try { return await session.TryChangePlaybackPositionAsync(position.Ticks); } catch { return false; }
        }

        public async Task SkipNextAsync()
        {
            var session = CurrentSession;
            if (session != null)
            {
                try { await session.TrySkipNextAsync(); } catch { }
            }
        }

        public async Task SkipPreviousAsync()
        {
            var session = CurrentSession;
            if (session != null)
            {
                try { await session.TrySkipPreviousAsync(); } catch { }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_sessionManager != null)
                {
                    _sessionManager.CurrentSessionChanged -= SessionManager_CurrentSessionChanged;
                    _sessionManager.SessionsChanged -= SessionManager_SessionsChanged;
                }
                lock (_sessionLock)
                {
                    DetachCurrentSession();
                    _currentSession = null;
                }
            }
            catch { }
        }
    }
}
