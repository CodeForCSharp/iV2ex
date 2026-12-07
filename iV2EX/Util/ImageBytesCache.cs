using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using iV2EX.GetData;

namespace iV2EX.Util
{
    /// <summary>
    /// Three-level image cache: L1 memory LRU -> L2 local disk -> L3 HTTP/2 network.
    /// </summary>
    internal static class ImageBytesCache
    {
        private const int MaxMemoryEntries = 300;
        private const long MaxMemoryBytes = 32 * 1024 * 1024;
        private const int MaxSingleEntryBytes = 4 * 1024 * 1024;

        private const int MaxDiskEntries = 2000;
        private const long MaxDiskBytes = 100 * 1024 * 1024;
        private static readonly TimeSpan DiskCacheTtl = TimeSpan.FromDays(7);

        private static readonly object CacheLock = new();
        private static readonly Dictionary<string, LinkedListNode<(string Key, byte[] Value)>> Map = new(StringComparer.Ordinal);
        private static readonly LinkedList<(string Key, byte[] Value)> Lru = new();
        private static long _totalMemoryBytes;

        private static readonly ConcurrentDictionary<string, Task<byte[]>> InFlightLoads = new(StringComparer.Ordinal);
        private static readonly Lazy<string> DiskCacheDir = new(InitDiskCacheDirectory);
        private static int _diskWriteCounter;
        private static int _diskCleanupRunning;

        private static string InitDiskCacheDirectory()
        {
            var dir = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "image_cache");
            Directory.CreateDirectory(dir);
            TriggerDiskCleanupIfNeeded(force: true);
            return dir;
        }

        private static string GetDiskPath(string url)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
            return Path.Combine(DiskCacheDir.Value, Convert.ToHexString(hash));
        }

        public static bool TryGet(string url, out byte[] bytes)
        {
            lock (CacheLock)
            {
                if (Map.TryGetValue(url, out var node))
                {
                    Lru.Remove(node);
                    Lru.AddFirst(node);
                    bytes = node.Value.Value;
                    return true;
                }
            }

            bytes = null;
            return false;
        }

        public static void Put(string url, byte[] bytes)
        {
            if (string.IsNullOrEmpty(url) || bytes == null || bytes.Length == 0 || bytes.Length > MaxSingleEntryBytes)
                return;

            lock (CacheLock)
            {
                if (Map.TryGetValue(url, out var existing))
                {
                    _totalMemoryBytes -= existing.Value.Value.Length;
                    Lru.Remove(existing);
                    Map.Remove(url);
                }

                var node = new LinkedListNode<(string, byte[])>((url, bytes));
                Lru.AddFirst(node);
                Map[url] = node;
                _totalMemoryBytes += bytes.Length;

                while (Map.Count > MaxMemoryEntries || _totalMemoryBytes > MaxMemoryBytes)
                {
                    var last = Lru.Last;
                    if (last == null) break;
                    Lru.RemoveLast();
                    Map.Remove(last.Value.Key);
                    _totalMemoryBytes -= last.Value.Value.Length;
                }
            }
        }

        public static void Remove(string url)
        {
            if (string.IsNullOrEmpty(url)) return;

            lock (CacheLock)
            {
                if (Map.TryGetValue(url, out var existing))
                {
                    _totalMemoryBytes -= existing.Value.Value.Length;
                    Lru.Remove(existing);
                    Map.Remove(url);
                }
            }

            try
            {
                var path = GetDiskPath(url);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }

        public static async Task<byte[]> GetOrDownloadAsync(string url, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(url)) return null;

            // L1: memory LRU
            if (TryGet(url, out var cached)) return cached;

            var loadTask = InFlightLoads.GetOrAdd(url, LoadFromDiskOrNetworkAsync);
            if (!cancellationToken.CanBeCanceled)
                return await loadTask;

            return await loadTask.WaitAsync(cancellationToken);

            static async Task<byte[]> LoadFromDiskOrNetworkAsync(string targetUrl)
            {
                try
                {
                    // L2: local disk cache
                    var diskBytes = await TryReadDiskAsync(targetUrl);
                    if (diskBytes is { Length: > 0 })
                    {
                        Put(targetUrl, diskBytes);
                        return diskBytes;
                    }

                    // L3: network (with automatic retry for transient errors)
                    var netBytes = await AsyncHelper.RetryAsync(
                        () => ApiClient.GetBytesAsync(targetUrl),
                        maxRetries: 3,
                        initialDelay: TimeSpan.FromMilliseconds(400));
                    if (netBytes is { Length: > 0 })
                    {
                        Put(targetUrl, netBytes);
                        if (netBytes.Length <= MaxSingleEntryBytes)
                            _ = TryWriteDiskAsync(targetUrl, netBytes);
                        return netBytes;
                    }
                    return null;
                }
                catch
                {
                    return null;
                }
                finally
                {
                    InFlightLoads.TryRemove(targetUrl, out _);
                }
            }
        }

        private static async Task<byte[]> TryReadDiskAsync(string url)
        {
            try
            {
                var path = GetDiskPath(url);
                if (!File.Exists(path)) return null;

                var info = new FileInfo(path);
                if (DateTime.UtcNow - info.LastWriteTimeUtc > DiskCacheTtl)
                {
                    try { File.Delete(path); } catch { }
                    return null;
                }

                return await File.ReadAllBytesAsync(path);
            }
            catch
            {
                return null;
            }
        }

        private static async Task TryWriteDiskAsync(string url, byte[] bytes)
        {
            try
            {
                var path = GetDiskPath(url);
                var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
                await File.WriteAllBytesAsync(tempPath, bytes);
                File.Move(tempPath, path, overwrite: true);

                if (Interlocked.Increment(ref _diskWriteCounter) % 50 == 0)
                    TriggerDiskCleanupIfNeeded(force: false);
            }
            catch
            {
            }
        }

        private static void TriggerDiskCleanupIfNeeded(bool force)
        {
            if (Interlocked.CompareExchange(ref _diskCleanupRunning, 1, 0) != 0)
                return;

            _ = Task.Run(() =>
            {
                try
                {
                    var dir = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "image_cache");
                    if (!Directory.Exists(dir)) return;

                    var now = DateTime.UtcNow;
                    var files = new DirectoryInfo(dir).GetFiles();
                    var remaining = new List<FileInfo>(files.Length);
                    long totalBytes = 0;

                    foreach (var file in files)
                    {
                        if (file.Extension == ".tmp" && now - file.LastWriteTimeUtc > TimeSpan.FromMinutes(10))
                        {
                            try { file.Delete(); } catch { }
                            continue;
                        }

                        if (now - file.LastWriteTimeUtc > DiskCacheTtl)
                        {
                            try { file.Delete(); } catch { }
                            continue;
                        }

                        remaining.Add(file);
                        totalBytes += file.Length;
                    }

                    if (remaining.Count > MaxDiskEntries || totalBytes > MaxDiskBytes)
                    {
                        remaining.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                        var index = 0;
                        while (index < remaining.Count &&
                               (remaining.Count - index > MaxDiskEntries || totalBytes > MaxDiskBytes))
                        {
                            var victim = remaining[index++];
                            totalBytes -= victim.Length;
                            try { victim.Delete(); } catch { }
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _diskCleanupRunning, 0);
                }
            });
        }
    }
}
