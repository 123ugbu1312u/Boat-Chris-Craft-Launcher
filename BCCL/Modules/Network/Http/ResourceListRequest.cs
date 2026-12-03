using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using BCCL.Core.App;
using BCCL.Core.IO.Net.Http;
using BCCL.Core.Logging;

namespace BCCL.Network;

/// <summary>Bounded reads for public resource listings, with a short-lived search cache.</summary>
internal static class ResourceListRequest
{
    private static readonly ConcurrentDictionary<string, (long Expires, string Json)> Cache = new();
    private static int _generation;

    public static void ClearCache()
    {
        Interlocked.Increment(ref _generation);
        Cache.Clear();
    }

    public static async Task<JsonObject> GetAsync(string url, bool useCache = true)
    {
        var generation = Volatile.Read(ref _generation);
        if (useCache && Cache.TryGetValue(url, out var cached) && cached.Expires > Environment.TickCount64)
        {
            LogWrapper.Info("[Comp] 列表缓存命中：" + url);
            return JsonNode.Parse(cached.Json)!.AsObject();
        }
        var result = await ReadAsync(url, async (address, token) =>
        {
            var json = await Requester.FetchStringAsync(address, new RequestParam
            {
                Timeout = 12000, Retries = 1, UseBrowserUserAgent = true, CancellationToken = token
            }).ConfigureAwait(false);
            // Reject HTML/error JSON before it can win the race or enter the cache.
            var parsed = JsonNode.Parse(json)!.AsObject();
            if (parsed["hits"] is not JsonArray && (parsed["data"] is not JsonArray || parsed["pagination"] is null))
                throw new InvalidDataException("Invalid resource search response.");
            return json;
        }).ConfigureAwait(false);
        if (useCache)
        {
            if (Cache.Count >= 128)
                foreach (var key in Cache.OrderBy(p => p.Value.Expires).Take(32).Select(p => p.Key))
                    Cache.TryRemove(key, out _);
            if (generation == Volatile.Read(ref _generation))
                Cache[url] = (Environment.TickCount64 + 120000, result);
        }
        return JsonNode.Parse(result)!.AsObject();
    }

    public static Task<JsonArray> GetModrinthVersionsAsync(string projectId, CancellationToken cancellationToken)
    {
        var url = $"https://api.modrinth.com/v2/project/{projectId}/version?include_changelog=false";
        return ReadAsync(url, async (address, token) =>
            (await FetchJsonAsync(address, token).ConfigureAwait(false)).AsArray(), cancellationToken);
    }

    internal sealed record CurseForgeVersionPage(List<JsonNode?> Files, int End);

    public static Task<CurseForgeVersionPage> GetCurseForgeVersionPageAsync(string projectId, int index, int count,
        CancellationToken cancellationToken)
    {
        const int officialPageSize = 50;
        const int maximumFiles = 10000;
        var url = $"https://api.curseforge.com/v1/mods/{projectId}/files";
        var address = string.IsNullOrWhiteSpace(Secrets.CurseForgeAPIKey) ? ModDownload.DlSourceModGet(url) : url;
        return ReadAsync(address, async (endpoint, token) =>
        {
            var files = new List<JsonNode?>(count);
            var end = maximumFiles;
            while (index + files.Count < Math.Min(index + count, end))
            {
                var offset = index + files.Count;
                var pageSize = Math.Min(index + count, end) - offset;
                if (endpoint == url) pageSize = Math.Min(pageSize, officialPageSize);
                var query = offset > 0 ? $"?index={offset}&pageSize={pageSize}" : $"?pageSize={pageSize}";
                var page = await FetchJsonAsync(endpoint + query, token)
                    .ConfigureAwait(false);
                var data = page["data"]?.AsArray() ?? throw new InvalidDataException("Missing CurseForge file data.");
                var pagination = page["pagination"];
                if (pagination?["index"]?.GetValue<int>() is int returnedIndex && returnedIndex != offset)
                    throw new InvalidDataException("CurseForge returned the wrong file page.");
                if (data.Count > pageSize)
                    throw new InvalidDataException("CurseForge returned too many files for the requested page.");
                var total = pagination?["totalCount"]?.GetValue<int>();
                if (total is null && data.Count == pageSize)
                    throw new InvalidDataException("Missing CurseForge file page total.");
                end = Math.Clamp(total ?? offset + data.Count, 0, maximumFiles);
                if (data.Count == 0 && offset < end)
                    throw new InvalidDataException("Incomplete CurseForge file page.");
                files.AddRange(data);
            }
            return new CurseForgeVersionPage(files, end);
        }, cancellationToken);
    }

    public static async Task<JsonArray> GetDependencyProjectsAsync(string[] ids, bool fromCurseForge)
    {
        if (!fromCurseForge)
            return (await GetModrinthProjectsAsync(ids).ConfigureAwait(false)).Projects;

        return await ReadAsync("https://api.curseforge.com/v1/mods", async (address, token) =>
        {
            var json = await Requester.FetchAsync(address, new FetchParam
            {
                Method = "POST", Content = "{\"modIds\":[" + string.Join(",", ids) + "]}",
                ContentType = "application/json", Timeout = 12000, CancellationToken = token
            }).ConfigureAwait(false);
            return JsonNode.Parse(json)!["data"]!.AsArray();
        }).ConfigureAwait(false);
    }

    public static Task<(JsonArray Projects, bool FromMirror)> GetModrinthProjectsAsync(string[] ids)
    {
        var url = $"https://api.modrinth.com/v2/projects?ids={Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(ids))}";
        return ReadAsync(url, async (address, token) =>
            ((await FetchJsonAsync(address, token).ConfigureAwait(false)).AsArray(), address != url));
    }

    private static Task<JsonNode> FetchJsonAsync(string url, CancellationToken token) =>
        Requester.FetchJsonAsync(url, new RequestParam
        {
            Timeout = 12000, UseBrowserUserAgent = true, CancellationToken = token
        });

    private static async Task<T> ReadAsync<T>(string url, Func<string, CancellationToken, Task<T>> read,
        CancellationToken cancellationToken = default)
    {
        var mirror = ModDownload.DlSourceModGet(url);
        var preferMirror = BCCL.Core.App.Config.Download.Comp.CompSourceSolution == 0;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        var timer = Stopwatch.StartNew();
        async Task<T> FetchAsync(string address, CancellationToken token)
        {
            var result = await read(address, token).ConfigureAwait(false);
            LogWrapper.Info($"[Comp] 列表响应 {timer.ElapsedMilliseconds} ms：{address}");
            return result;
        }

        if (mirror == url)
            return await FetchAsync(url, budget.Token).ConfigureAwait(false);

        return await HedgedResourceRequest.FetchAsync(
            token => FetchAsync(preferMirror ? mirror : url, token),
            token => FetchAsync(preferMirror ? url : mirror, token),
            TimeSpan.FromMilliseconds(350), budget.Token).ConfigureAwait(false);
    }
}
