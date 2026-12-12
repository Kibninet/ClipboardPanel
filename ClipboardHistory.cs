using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipboardPanel;

internal sealed class Clip
{
    public string Id { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Text { get; init; } = "";
    public string? Html { get; set; }
    public int Width { get; init; }
    public int Height { get; init; }
    public long Bytes { get; set; }
    public DateTimeOffset Copied { get; set; }
    public DateTimeOffset? LastUsed { get; set; }
    [JsonInclude] public List<DateTimeOffset> Uses { get; private set; } = [];
    public bool AutoSaved { get; set; }
    public bool? ManualSaved { get; set; }
    [JsonIgnore] public bool Saved => ManualSaved ?? AutoSaved;
    public Clip Snapshot()
    {
        var copy = (Clip)MemberwiseClone();
        copy.Uses = [.. Uses];
        return copy;
    }
}

internal sealed class ClipboardHistory
{
    public const int MaxText = 512_000;
    private const int MaxImage = 24 * 1024 * 1024;
    private const long MaxBytes = 128 * 1024 * 1024;
    private const int MaxRecords = 500;
    private readonly string index;
    public string ImageDirectory { get; }
    public List<Clip> Records { get; private set; }

    public ClipboardHistory(string root)
    {
        index = Path.Combine(root, "history.json");
        ImageDirectory = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
        var primary = ReadIndex(index);
        bool clean = primary is not null;
        Records = primary ?? ReadIndex(index+".bak") ?? [];
        Records.RemoveAll(x => x is null || x.Id is not {Length:64} || !x.Id.All(Uri.IsHexDigit) || x.Text is null || x.Uses is null);
        Records.RemoveAll(x => x.Kind == "IMG" && !File.Exists(ImagePath(x.Id)));
        var ids = Records.Where(x => x.Kind == "IMG").Select(x => ImagePath(x.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (clean && !Directory.EnumerateFiles(root, "history.json.*.invalid").Any())
            foreach (var file in Directory.EnumerateFiles(ImageDirectory, "*.png"))
                if (!ids.Contains(file)) TryDelete(file);
    }

    private static List<Clip>? ReadIndex(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var input = File.OpenRead(path);
            return JsonSerializer.Deserialize<List<Clip>>(input);
        }
        catch (JsonException)
        {
            File.Move(path, path + "." + DateTime.UtcNow.Ticks + ".invalid");
            return null;
        }
    }

    private Task writer = Task.CompletedTask;
    private long generation;
    public long Revision => Interlocked.Read(ref generation);
    private static readonly SemaphoreSlim Reader = new(1);
    public record Capture(Clip Item, string? ImageTemp = null) : IDisposable
    {
        public void Dispose() { if (ImageTemp is not null) TryDelete(ImageTemp); }
    }

    public async Task<Capture?> ReadOnSta(uint sequence)
    {
        await Reader.WaitAsync();
        try
        {
            if (sequence != DesktopKeys.GetClipboardSequenceNumber()) return null;
            var result = new TaskCompletionSource<Capture?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    for (int i = 0; ; i++)
                    {
                        if (sequence != DesktopKeys.GetClipboardSequenceNumber()) { result.SetResult(null); break; }
                        try { result.SetResult(ReadClipboard()); break; }
                        catch (ExternalException) when (i < 5) { Thread.Sleep(15); }
                    }
                }
                catch (Exception ex) { result.SetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return await result.Task;
        }
        finally { Reader.Release(); }
    }

    private Capture? ReadClipboard()
    {
        var data = Clipboard.GetDataObject();
        if (data is null || data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false)) return null;
        if (data.GetDataPresent("CanIncludeInClipboardHistory", false))
        {
            var flag = data.GetData("CanIncludeInClipboardHistory", false);
            bool allowed = flag switch
            {
                int number => number != 0,
                MemoryStream bytes => bytes.ToArray() is [1,0,0,0,..],
                byte[] bytes => bytes is [1,0,0,0,..],
                _ => false
            };
            if (!allowed) return null;
        }
        if (data.GetDataPresent("PNG",false) && data.GetData("PNG",false) is MemoryStream png && png.Length is > 0 and <= MaxImage)
        {
            try
            {
                png.Position=0;
                using var decoded = Image.FromStream(png);
                if (decoded.RawFormat.Guid == ImageFormat.Png.Guid && (long)decoded.Width*decoded.Height <= 24_000_000)
                    return CapturePng(png.ToArray(),decoded.Width,decoded.Height);
            }
            catch (ArgumentException) { /* Try the bitmap representation below. */ }
        }
        using var image = Clipboard.GetImage();
        if (image is not null)
        {
            if ((long)image.Width * image.Height > 24_000_000) return null;
            using var stream = new MemoryStream();
            image.Save(stream, ImageFormat.Png);
            if (stream.Length > MaxImage) return null;
            return CapturePng(stream.ToArray(),image.Width,image.Height);
        }
        string text = data.GetData(DataFormats.UnicodeText) as string ?? "";
        if (text.Length == 0 || text.Length > MaxText) return null;
        string? html = data.GetData(DataFormats.Html, false) as string;
        return new(TextClip(text, html is { Length: <= MaxText } ? html : null));
    }

    private Capture CapturePng(byte[] bytes,int width,int height)
    {
        var path = Path.Combine(ImageDirectory,Guid.NewGuid()+".tmp");
        File.WriteAllBytes(path,bytes);
        return new(new Clip { Id=Hash(bytes),Kind="IMG",Width=width,Height=height,Bytes=bytes.Length },path);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public Clip? Accept(Capture? capture)
    {
        if (capture is null) return null;
        if (capture.ImageTemp is not null && !File.Exists(ImagePath(capture.Item.Id)))
            File.Move(capture.ImageTemp, ImagePath(capture.Item.Id));
        return Record(capture.Item);
    }

    public Clip? Get(string? id) => Records.Find(x => x.Id == id);

    private Clip? Record(Clip incoming)
    {
        var clip = Get(incoming.Id) ?? incoming;
        if (ReferenceEquals(incoming, clip) && !Records.Contains(clip)) Records.Add(clip);
        clip.Html = incoming.Html;
        clip.Bytes = incoming.Bytes;
        clip.Copied = DateTimeOffset.Now;
        Commit();
        return Get(clip.Id);
    }

    public void ToggleBookmark(Clip clip)
    {
        clip.ManualSaved = !clip.Saved;
        Commit();
    }

    public void RecordPaste(Clip clip)
    {
        var now = DateTimeOffset.Now;
        var entry = Get(clip.Id);
        if (entry is null)
        {
            entry = clip;
            entry.Copied = now;
            Records.Add(entry);
        }
        entry.LastUsed = now;
        entry.Uses.RemoveAll(x => x < now.AddDays(-7));
        entry.Uses.Add(now);
        if (entry.Uses.Count > 128) entry.Uses.RemoveAt(0);
        var stats = Stats(entry);
        if (stats.Count >= 3 && stats.Days >= 2) entry.AutoSaved = true;
        Commit();
    }

    public static (int Count, int Days) Stats(Clip clip)
    {
        var recent = clip.Uses.Where(x => x >= DateTimeOffset.Now.AddDays(-7)).ToArray();
        return (recent.Length, recent.Select(x => x.LocalDateTime.Date).Distinct().Count());
    }

    public static Clip TextClip(string text, string? html = null)
    {
        var id = Hash(Encoding.UTF8.GetBytes("text\0" + text));
        bool link = Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
        return new Clip { Id = id, Kind = link ? "URL" : "TXT", Text = text, Html = html,
            Bytes = Encoding.UTF8.GetByteCount(text) + (html is null ? 0 : Encoding.UTF8.GetByteCount(html)) };
    }

    public void WriteClipboard(Clip clip)
    {
        var data = new DataObject();
        using var image = clip.Kind == "IMG" ? new Bitmap(ImagePath(clip.Id)) : null;
        using var png = image is null ? null : new MemoryStream(File.ReadAllBytes(ImagePath(clip.Id)));
        if (image is not null)
        {
            data.SetImage(image);
            data.SetData("PNG",false,png!);
        }
        else
        {
            data.SetText(clip.Text);
            if (clip.Html is not null) data.SetData(DataFormats.Html, clip.Html);
        }
        Clipboard.SetDataObject(data, true, 5, 25);
    }

    public void ClearUnbookmarked()
    {
        var removed = Records.Where(x => !x.Saved).ToList();
        Records.RemoveAll(x => !x.Saved);
        Commit(removed);
    }

    private void Commit(List<Clip>? removed = null)
    {
        removed ??= [];
        long bytes = Records.Sum(x => x.Bytes);
        foreach (var clip in Records.Where(x => !x.Saved).OrderBy(x => x.Copied).ToArray())
        {
            if (Records.Count <= MaxRecords && bytes <= MaxBytes) break;
            Records.Remove(clip);
            removed.Add(clip);
            bytes -= clip.Bytes;
        }
        var snapshot = Records.Select(x => x.Snapshot()).ToArray();
        long revision = Interlocked.Increment(ref generation);
        writer = writer.ContinueWith(previous =>
        {
            _ = previous.Exception;
            if (revision != Interlocked.Read(ref generation)) return;
            string temp = index + ".tmp";
            using (var output = File.Create(temp)) JsonSerializer.Serialize(output, snapshot);
            File.Move(temp,index,true);
            // Mirror the committed snapshot so clearing history also clears the fallback.
            File.Copy(index,temp,true);
            File.Move(temp,index+".bak",true);
        }, TaskScheduler.Default);
        foreach (var clip in removed.Where(x => x.Kind == "IMG")) TryDelete(ImagePath(clip.Id));
    }
    public void Flush() => writer.GetAwaiter().GetResult();

    private string ImagePath(string id) => Path.Combine(ImageDirectory, id + ".png");
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
