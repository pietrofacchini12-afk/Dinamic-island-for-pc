using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicIsland.Native
{
    public class SearchResultItem : System.ComponentModel.INotifyPropertyChanged
    {
        public string Name { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public bool IsDirectory { get; set; }
        public bool IsApp { get; set; }
        /// <summary>Second line in the results list.</summary>
        public string Detail => IsApp ? "Aplicativo" : System.IO.Path.GetDirectoryName(FullPath) ?? FullPath;
        public string Glyph => IsApp ? "\uECAA" : IsDirectory ? "\uE8B7" : "\uE8A5";

        private System.Windows.Media.Imaging.BitmapSource? _icon;
        public System.Windows.Media.Imaging.BitmapSource? Icon
        {
            get => _icon;
            set { _icon = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Icon))); }
        }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// Fast in-memory index: installed apps (Microsoft Store ones included) + the user's folders.
    /// The index is rebuilt in the background periodically so files created after the app started
    /// can be found (previously it was built once and never refreshed).
    /// </summary>
    public class UsnJournalSearch
    {
        private const int MaxEntries = 60000;
        private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

        // Immutable snapshot swapped atomically: searching never blocks on indexing
        private static volatile SearchResultItem[] _index = Array.Empty<SearchResultItem>();
        private static int _isIndexing = 0;
        private static DateTime _lastIndexed = DateTime.MinValue;

        public static bool IsReady => _index.Length > 0;

        public static void InitializeFastIndex()
        {
            if (DateTime.UtcNow - _lastIndexed < RefreshInterval) return;
            if (Interlocked.Exchange(ref _isIndexing, 1) == 1) return;

            Task.Run(async () =>
            {
                try
                {
                    var apps = await ShellApps.RunSta(ShellApps.Enumerate);
                    if (_index.Length == 0) _index = BuildIndex(apps, appsOnly: true); // apps can be found right away
                    _index = BuildIndex(apps, appsOnly: false);
                }
                catch (Exception ex) { App.LogException(ex); }
                finally
                {
                    _lastIndexed = DateTime.UtcNow;
                    Interlocked.Exchange(ref _isIndexing, 0);
                }
            });
        }

        private static SearchResultItem[] BuildIndex(List<(string Name, string Path)> apps, bool appsOnly)
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var roots = new List<(string path, int depth)>
            {
                (Environment.GetFolderPath(Environment.SpecialFolder.Desktop), 5),
                (Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), 2),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), 5),
                (Path.Combine(userProfile, "Downloads"), 5),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), 5),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), 5),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), 5),
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<SearchResultItem>(8192);

            // Apps first so they are always there, even when the user folders are huge. The Start Menu
            // folders only have shortcuts of classic apps: Spotify, Calculator etc. were never found.
            foreach (var (name, id) in apps)
                if (seen.Add(id)) results.Add(new SearchResultItem { Name = name, FullPath = id, IsApp = true });
            if (appsOnly) return results.ToArray();

            foreach (var (path, depth) in roots)
            {
                if (results.Count >= MaxEntries) break;
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;

                try
                {
                    var options = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        MaxRecursionDepth = depth,
                        AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
                    };

                    // FileSystemInfo already knows if an entry is a directory - the old code called
                    // Directory.Exists() for every single file, which made indexing very slow.
                    foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
                    {
                        if (!seen.Add(info.FullName)) continue;

                        // Skip noise from dev folders
                        if (info.FullName.Contains("\\node_modules\\", StringComparison.OrdinalIgnoreCase) ||
                            info.FullName.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        results.Add(new SearchResultItem
                        {
                            Name = info.Name,
                            FullPath = info.FullName,
                            IsDirectory = (info.Attributes & FileAttributes.Directory) != 0
                        });

                        if (results.Count >= MaxEntries) break;
                    }
                }
                catch { }
            }

            return results.ToArray();
        }

        public static List<SearchResultItem> Search(string query, int maxResults = 8)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<SearchResultItem>();

            InitializeFastIndex();
            string q = query.Trim();
            var snapshot = _index;

            // Rank: exact name > name starts with query > a word starts with query > contains.
            return snapshot
                .Select(x => (item: x, score: Score(x, q)))
                .Where(t => t.score > 0)
                .OrderByDescending(t => t.score)
                .ThenBy(t => t.item.Name.Length)
                .Take(maxResults)
                .Select(t => t.item)
                .ToList();
        }

        private static int Score(SearchResultItem item, string q)
        {
            string name = item.Name;
            string nameNoExt = item.IsDirectory || item.IsApp ? name : Path.GetFileNameWithoutExtension(name);

            int idx = CultureInfo.InvariantCulture.CompareInfo.IndexOf(name, q, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
            if (idx < 0) return 0;

            int score;
            if (string.Compare(nameNoExt, q, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0) score = 100;
            else if (idx == 0) score = 70;
            else if (!char.IsLetterOrDigit(name[idx - 1])) score = 50;
            else score = 20;

            if (item.IsApp) score += 35; // apps are what people usually want
            return score;
        }
    }
}
