using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using iV2EX.GetData;

namespace iV2EX.Util
{
    internal static class ImageBytesCache
    {
        private const int MaxEntries = 300;
        private const long MaxTotalBytes = 32 * 1024 * 1024;
        private const int MaxSingleEntryBytes = 4 * 1024 * 1024;

        private static readonly object CacheLock = new();
        private static readonly Dictionary<string, LinkedListNode<(string Key, byte[] Value)>> Map = new(StringComparer.Ordinal);
        private static readonly LinkedList<(string Key, byte[] Value)> Lru = new();
        private static long _totalBytes;

        private static readonly ConcurrentDictionary<string, Task<byte[]>> InFlightDownloads = new(StringComparer.Ordinal);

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
                    _totalBytes -= existing.Value.Value.Length;
                    Lru.Remove(existing);
                    Map.Remove(url);
                }

                var node = new LinkedListNode<(string, byte[])>((url, bytes));
                Lru.AddFirst(node);
                Map[url] = node;
                _totalBytes += bytes.Length;

                while (Map.Count > MaxEntries || _totalBytes > MaxTotalBytes)
                {
                    var last = Lru.Last;
                    if (last == null) break;
                    Lru.RemoveLast();
                    Map.Remove(last.Value.Key);
                    _totalBytes -= last.Value.Value.Length;
                }
            }
        }

        public static async Task<byte[]> GetOrDownloadAsync(string url, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(url)) return null;
            if (TryGet(url, out var cached)) return cached;

            var downloadTask = InFlightDownloads.GetOrAdd(url, DownloadAsync);
            if (!cancellationToken.CanBeCanceled)
                return await downloadTask;

            return await downloadTask.WaitAsync(cancellationToken);

            static async Task<byte[]> DownloadAsync(string targetUrl)
            {
                try
                {
                    var bytes = await ApiClient.GetBytesAsync(targetUrl);
                    if (bytes is { Length: > 0 })
                    {
                        Put(targetUrl, bytes);
                        return bytes;
                    }
                    return null;
                }
                catch
                {
                    return null;
                }
                finally
                {
                    InFlightDownloads.TryRemove(targetUrl, out _);
                }
            }
        }
    }
}
