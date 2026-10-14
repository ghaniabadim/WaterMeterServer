namespace WaterMeterServer.Infrastructure.Buffering;

internal sealed class DurableSpoolFileIndex
{
    private static readonly IComparer<(DateTime CreatedUtc, string Path)> EntryComparer =
        Comparer<(DateTime CreatedUtc, string Path)>.Create(static (left, right) =>
        {
            var byTime = left.CreatedUtc.CompareTo(right.CreatedUtc);
            return byTime != 0 ? byTime : StringComparer.Ordinal.Compare(left.Path, right.Path);
        });

    private readonly object _sync = new();
    private readonly SortedSet<(DateTime CreatedUtc, string Path)> _ordered = new(EntryComparer);
    private readonly Dictionary<string, (long Length, DateTime CreatedUtc)> _files = new(StringComparer.Ordinal);
    private long _usedBytes;

    public DurableSpoolFileIndex(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var info = new FileInfo(path);
            Add(path, info.Length, info.CreationTimeUtc);
        }
    }

    public long Count
    {
        get { lock (_sync) return _files.Count; }
    }

    public long UsedBytes
    {
        get { lock (_sync) return _usedBytes; }
    }

    public bool Contains(string path)
    {
        lock (_sync) return _files.ContainsKey(path);
    }

    public double OldestAgeSeconds(DateTime utcNow)
    {
        lock (_sync)
        {
            if (_ordered.Count == 0) return 0;
            return Math.Max(0, (utcNow - _ordered.Min.CreatedUtc).TotalSeconds);
        }
    }

    public string[] GetOldestPaths(int maxCount)
    {
        lock (_sync)
            return _ordered.Take(maxCount).Select(entry => entry.Path).ToArray();
    }

    public void Add(string path, long length, DateTime createdUtc)
    {
        lock (_sync)
        {
            if (_files.ContainsKey(path)) return;
            var normalizedTime = DateTime.SpecifyKind(createdUtc, DateTimeKind.Utc);
            _files.Add(path, (length, normalizedTime));
            _ordered.Add((normalizedTime, path));
            _usedBytes += length;
        }
    }

    public bool TryRemove(string path, out long length)
    {
        lock (_sync)
        {
            if (!_files.Remove(path, out var entry))
            {
                length = 0;
                return false;
            }

            _ordered.Remove((entry.CreatedUtc, path));
            _usedBytes -= entry.Length;
            length = entry.Length;
            return true;
        }
    }
}
