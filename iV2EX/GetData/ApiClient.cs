using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using iV2EX.Model;
using System.Text.Json;
using System.Text.Json.Serialization;
using Windows.Storage;

namespace iV2EX.GetData
{
    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(List<NodeModel>))]
    internal partial class ApiClientJsonContext : JsonSerializerContext
    {
    }

    internal static class ApiClient
    {
        public const string Host = "https://www.v2ex.com";
        private const string NodesCacheFileName = "nodes_cache.json";
        private static readonly TimeSpan NodesCacheTtl = TimeSpan.FromHours(24);

        private static readonly SemaphoreSlim MainPageGate = new(1, 1);
        private static string _cachedMainPageHtml;
        private static DateTimeOffset _cachedMainPageAt = DateTimeOffset.MinValue;

        private static readonly SemaphoreSlim NodesGate = new(1, 1);
        private static List<NodeModel> _cachedNodes;

        public static HttpClientHandler Handler { get; } = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        };

        public static void ClearCookies()
        {
            _cachedMainPageHtml = null;
            _cachedMainPageAt = DateTimeOffset.MinValue;
            ApplicationData.Current.LocalSettings.Values.Remove("Cookies");
            foreach (var uri in new[] { new Uri(Host), new Uri("https://v2ex.com") })
            {
                var cookies = Handler.CookieContainer.GetCookies(uri);
                foreach (Cookie cookie in cookies)
                {
                    cookie.Expired = true;
                }
            }
        }

        public static HttpClient Client { get; } = new HttpClient(Handler)
        {
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            DefaultRequestHeaders =
            {
                { "Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8" },
                { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0" }
            },
            Timeout = TimeSpan.FromSeconds(30)
        };

        private static readonly HttpClient ImageClient = new HttpClient(new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            DefaultRequestHeaders =
            {
                { "Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8" },
                { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0" }
            },
            Timeout = TimeSpan.FromSeconds(20)
        };

        public static async Task<string> GetCheckInInformation() => await Client.GetStringAsync($"{Host}/mission/daily");

        public static async Task<string> CheckIn(string url, string referer)
        {
            using var request = new HttpRequestMessage
            {
                Headers = { { "Referer", referer } },
                Method = HttpMethod.Get,
                RequestUri = new Uri(url)
            };
            using var response = await Client.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }

        public static async Task<string> SignIn(FormUrlEncodedContent content)
        {
            using var request = new HttpRequestMessage
            {
                Headers = { { "Referer", $"{Host}/signin" } },
                Method = HttpMethod.Post,
                RequestUri = new Uri($"{Host}/signin"),
                Content = content
            };
            using var response = await Client.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }

        public static async Task<string> GetSignInInformation() => await Client.GetStringAsync($"{Host}/signin");

        public static async Task<string> GetMainPage(CancellationToken cancellationToken = default)
        {
            var html = await Client.GetStringAsync(Host, cancellationToken);
            _cachedMainPageHtml = html;
            _cachedMainPageAt = DateTimeOffset.UtcNow;
            return html;
        }

        public static async Task<string> GetMainPageCachedAsync(TimeSpan maxAge, CancellationToken cancellationToken = default)
        {
            if (!string.IsNullOrEmpty(_cachedMainPageHtml) &&
                DateTimeOffset.UtcNow - _cachedMainPageAt <= maxAge)
            {
                return _cachedMainPageHtml;
            }

            await MainPageGate.WaitAsync(cancellationToken);
            try
            {
                if (!string.IsNullOrEmpty(_cachedMainPageHtml) &&
                    DateTimeOffset.UtcNow - _cachedMainPageAt <= maxAge)
                {
                    return _cachedMainPageHtml;
                }

                return await GetMainPage(cancellationToken);
            }
            finally
            {
                MainPageGate.Release();
            }
        }

        public static async Task<string> GetTopicInformation(int id) => await Client.GetStringAsync($"{Host}/t/{id}");

        public static async Task<string> ReplyTopic(string referer, FormUrlEncodedContent content, int id)
        {
            using var request = new HttpRequestMessage
            {
                Headers = { { "Referer", $"{Host}/t/{id}" } },
                Method = HttpMethod.Post,
                RequestUri = new Uri($"{Host}/t/{id}"),
                Content = content
            };
            using var response = await Client.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }

        public static async Task<string> GetNodeInformation(string nodeName) => await Client.GetStringAsync($"{Host}/go/{nodeName}");

        public static async Task<string> OnlyGet(string url) => await Client.GetStringAsync(url);

        public static async Task<string> NewTopic(string referer, FormUrlEncodedContent content, string nodeName)
        {
            using var request = new HttpRequestMessage
            {
                Headers = { { "Referer", $"{Host}/new/{nodeName}" } },
                Method = HttpMethod.Post,
                RequestUri = new Uri($"{Host}/new/{nodeName}"),
                Content = content
            };
            using var response = await Client.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }

        public static async Task<List<NodeModel>> GetNodes(CancellationToken cancellationToken = default)
        {
            var json = await Client.GetStringAsync($"{Host}/api/nodes/all.json", cancellationToken);
            return JsonSerializer.Deserialize(json, ApiClientJsonContext.Default.ListNodeModel);
        }

        public static async Task<List<NodeModel>> GetNodesCachedAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
        {
            if (!forceRefresh && _cachedNodes is { Count: > 0 })
                return _cachedNodes;

            await NodesGate.WaitAsync(cancellationToken);
            try
            {
                if (!forceRefresh && _cachedNodes is { Count: > 0 })
                    return _cachedNodes;

                if (!forceRefresh)
                {
                    var diskNodes = await TryReadNodesDiskCacheAsync();
                    if (diskNodes is { Count: > 0 })
                    {
                        _cachedNodes = diskNodes;
                        return _cachedNodes;
                    }
                }

                var json = await Client.GetStringAsync($"{Host}/api/nodes/all.json", cancellationToken);
                var nodes = JsonSerializer.Deserialize(json, ApiClientJsonContext.Default.ListNodeModel);
                if (nodes is { Count: > 0 })
                {
                    _cachedNodes = nodes;
                    _ = TryWriteNodesDiskCacheAsync(json);
                }
                return _cachedNodes ?? nodes ?? new List<NodeModel>();
            }
            finally
            {
                NodesGate.Release();
            }
        }

        private static async Task<List<NodeModel>> TryReadNodesDiskCacheAsync()
        {
            try
            {
                var item = await ApplicationData.Current.LocalCacheFolder.TryGetItemAsync(NodesCacheFileName);
                if (item is not StorageFile file) return null;
                var props = await file.GetBasicPropertiesAsync();
                if (DateTimeOffset.UtcNow - props.DateModified > NodesCacheTtl) return null;
                var json = await FileIO.ReadTextAsync(file);
                if (string.IsNullOrWhiteSpace(json)) return null;
                return JsonSerializer.Deserialize(json, ApiClientJsonContext.Default.ListNodeModel);
            }
            catch
            {
                return null;
            }
        }

        private static async Task TryWriteNodesDiskCacheAsync(string json)
        {
            try
            {
                var file = await ApplicationData.Current.LocalCacheFolder.CreateFileAsync(
                    NodesCacheFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, json);
            }
            catch
            {
            }
        }

        public static async Task<string> GetTopicsWithPageN(string nodeName, int p) => await Client.GetStringAsync($"{Host}/go/{nodeName}?p={p}");

        public static async Task<string> GetTopicsWithTab(string tab, CancellationToken cancellationToken = default) =>
            await Client.GetStringAsync($"{Host}?tab={tab}", cancellationToken);

        public static async Task<string> GetFavoriteNodes() => await Client.GetStringAsync($"{Host}/my/nodes");

        public static async Task<string> GetFavoriteTopics(int p) => await Client.GetStringAsync($"{Host}/my/topics?p={p}");

        public static async Task<string> GetFollowerTopics(int p) => await Client.GetStringAsync($"{Host}/my/following?p={p}");

        public static async Task<string> GetNotifications(int p) => await Client.GetStringAsync($"{Host}/notifications?p={p}");

        public static async Task<string> GetRepliesAndTopicContent(int id, int p, CancellationToken cancellationToken = default) =>
            await Client.GetStringAsync($"{Host}/t/{id}?p={p}", cancellationToken);

        public static async Task<string> GetTopicsByUsername(string username, int p) => await Client.GetStringAsync($"{Host}/member/{username}/topics?p={p}");

        public static async Task<string> GetRepliesByUsername(string username, int p) => await Client.GetStringAsync($"{Host}/member/{username}/replies?p={p}");

        public static async Task<string> GetMemberInformation(string username) => await Client.GetStringAsync($"{Host}/member/{username}");

        public static async Task<string> GetMoneyDetail(int p) => await Client.GetStringAsync($"{Host}/balance?p={p}");

        public static async Task<Stream> GetStream(string url, CancellationToken cancellationToken = default) =>
            await Client.GetStreamAsync(url, cancellationToken);

        public static async Task<byte[]> GetBytesAsync(string url, CancellationToken cancellationToken = default)
        {
            using var response = await ImageClient.GetAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrEmpty(mediaType) &&
                mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException($"Unexpected content type '{mediaType}' for image '{url}'.");
            }
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        public static async Task<string> ThankReply(int replyId, string once)
        {
            using var request = new HttpRequestMessage
            {
                Method = HttpMethod.Post,
                RequestUri = new Uri($"{Host}/thank/reply/{replyId}?once={once}")
            };
            using var response = await Client.SendAsync(request);
            var json = await response.Content.ReadAsStringAsync();
            if (json.Contains("\"success\": true") || json.Contains("\"success\":true"))
                return null;
            var match = Regex.Match(json, "\"message\"\\s*:\\s*\"([^\"]*)\"");
            return match.Success ? match.Groups[1].Value : "未知错误";
        }
    }
}