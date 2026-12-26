using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using IDataObject = System.Windows.IDataObject;

namespace DynamicIsland.Services
{
    public class ClipItem
    {
        public string? Text { get; init; }
        public string[]? Files { get; init; }
        public byte[]? Png { get; init; }
        public BitmapSource? Thumb { get; init; }
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public string Glyph => Files != null ? "\uE8B7" : Png != null ? "\uEB9F" : "\uE8D2";

        public bool SameAs(ClipItem other) =>
            Text != null ? Text == other.Text
            : Files != null ? other.Files != null && Files.SequenceEqual(other.Files)
            : other.Png != null && Png!.AsSpan().SequenceEqual(other.Png);
    }

    /// <summary>
    /// What was copied while the app is open. Lives only in memory: nothing is written to disk or sent anywhere,
    /// and copies that password managers mark as private are ignored.
    /// </summary>
    public class ClipboardHistory
    {
        private const int MaxItems = 30, MaxImages = 8, MaxText = 500_000;
        private uint _ownSequence;

        public ObservableCollection<ClipItem> Items { get; } = new();

        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

        /// <summary>Call on WM_CLIPBOARDUPDATE.</summary>
        public async Task ReadClipboardAsync()
        {
            if (GetClipboardSequenceNumber() == _ownSequence) return; // our own copy
            for (int attempt = 0; attempt < 5; attempt++)
            {
                uint sequence = GetClipboardSequenceNumber();
                try
                {
                    var data = Clipboard.GetDataObject();
                    if (data != null) await AddAsync(data);
                    return;
                }
                catch (Exception ex) when (ex is ExternalException or OutOfMemoryException or NotSupportedException or ArgumentException)
                {
                    await Task.Delay(60 * (attempt + 1)); // the program that copied is still holding the clipboard
                    if (GetClipboardSequenceNumber() != sequence) return; // something newer arrived and has its own call
                }
            }
        }

        public async Task AddAsync(IDataObject data)
        {
            if (IsPrivate(data)) return;
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            {
                Insert(new ClipItem
                {
                    Files = files,
                    Title = files.Length == 1 ? Path.GetFileName(files[0].TrimEnd('\\')) : $"{files.Length} arquivos",
                    Detail = files.Length == 1 ? Path.GetDirectoryName(files[0]) ?? "" : string.Join(", ", files.Take(4).Select(Path.GetFileName))
                });
            }
            else if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text)
            {
                if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText) return;
                string line = string.Join(" ", text.Substring(0, Math.Min(text.Length, 400)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                Insert(new ClipItem { Text = text, Title = line, Detail = Uri.IsWellFormedUriString(text.Trim(), UriKind.Absolute) ? "Link" : text.Length == 1 ? "1 caractere" : $"{text.Length:N0} caracteres" });
            }
            else if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource image)
            {
                // Without the alpha channel: many programs leave it zeroed and the picture would come out invisible
                var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
                opaque.Freeze();
                var item = await Task.Run(() =>
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(opaque));
                    using var stream = new MemoryStream();
                    encoder.Save(stream);
                    double ratio = Math.Min(1, 96.0 / Math.Max(opaque.PixelWidth, opaque.PixelHeight));
                    var thumb = new WriteableBitmap(new TransformedBitmap(opaque, new ScaleTransform(ratio, ratio))); // a copy, so the big one can go
                    thumb.Freeze();
                    return new ClipItem { Png = stream.ToArray(), Thumb = thumb, Title = "Imagem", Detail = $"{opaque.PixelWidth} x {opaque.PixelHeight}" };
                });
                Insert(item);
            }
        }

        /// <summary>Marks used by password managers and by Windows itself (Win+V respects the same ones).</summary>
        private static bool IsPrivate(IDataObject data)
        {
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false) || data.GetDataPresent("Clipboard Viewer Ignore", false)) return true;
            if (!data.GetDataPresent("CanIncludeInClipboardHistory", false)) return false;
            return data.GetData("CanIncludeInClipboardHistory", false) is not MemoryStream { Length: >= 4 } flag || BitConverter.ToInt32(flag.ToArray(), 0) == 0;
        }

        private void Insert(ClipItem item)
        {
            var same = Items.FirstOrDefault(i => i.SameAs(item));
            if (same != null) Items.Remove(same);
            Items.Insert(0, item);
            var images = Items.Where(i => i.Png != null).Skip(MaxImages).ToList();
            foreach (var old in images) Items.Remove(old);
            while (Items.Count > MaxItems) Items.RemoveAt(Items.Count - 1);
        }

        public static DataObject ToDataObject(ClipItem item)
        {
            var data = new DataObject();
            if (item.Text != null) data.SetText(item.Text);
            else if (item.Files != null) data.SetData(DataFormats.FileDrop, item.Files);
            else
            {
                data.SetImage(BitmapFrame.Create(new MemoryStream(item.Png!), BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
                data.SetData("PNG", new MemoryStream(item.Png!));
            }
            return data;
        }

        /// <summary>Puts the item back on the clipboard. False when another program is holding it.</summary>
        public bool Copy(ClipItem item)
        {
            try { Clipboard.SetDataObject(ToDataObject(item), true); }
            catch (ExternalException) { return false; }
            _ownSequence = GetClipboardSequenceNumber();
            int index = Items.IndexOf(item);
            if (index > 0) Items.Move(index, 0);
            return true;
        }
    }
}
