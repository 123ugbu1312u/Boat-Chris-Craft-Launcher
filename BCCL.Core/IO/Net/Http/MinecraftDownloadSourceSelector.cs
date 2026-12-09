using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BCCL.Core.IO.Net.Http;

/// <summary>Coalesced, short lived source selection for public game files and community resources.</summary>
public sealed class MinecraftDownloadSourceSelector(Func<string, CancellationToken, Task> probe)
{
    private sealed class Entry(Func<Task<string?>> select)
    {
        public long Expires = Environment.TickCount64 + 180000;
        public readonly Lazy<Task<string?>> Selected = new(select, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public async Task<IReadOnlyList<string>> OrderAsync(IReadOnlyList<string> urls, CancellationToken cancellationToken,
        bool useVanilla = true, bool useCommunity = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var communityGroup = useCommunity ? GetCommunityGroup(urls) : null;
        var key = communityGroup ?? (useVanilla ? GetVanillaGroup(urls) : null);
        if (key is null) return urls;
        if (_entries.TryGetValue(key, out var expired) && expired.Expires <= Environment.TickCount64)
            _entries.TryRemove(new KeyValuePair<string, Entry>(key, expired));
        var entry = _entries.GetOrAdd(key, _ => new Entry(() => SelectAsync(urls, communityGroup is not null)));
        var selected = await entry.Selected.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (selected is null) entry.Expires = Environment.TickCount64 + 5000;
        return urls.OrderBy(url => Identity(url) == selected ? 0 : 1).ToArray();
    }

    public void ReportFailure(IReadOnlyList<string> urls, string failedUrl)
    {
        var key = GetCommunityGroup(urls) ?? GetVanillaGroup(urls);
        if (key is null || !_entries.TryGetValue(key, out var entry)) return;
        if (entry.Selected.IsValueCreated && entry.Selected.Value.IsCompletedSuccessfully &&
            entry.Selected.Value.Result == Identity(failedUrl))
            _entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
    }

    private async Task<string?> SelectAsync(IReadOnlyList<string> urls, bool community)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(community ? 4 : 8));
        async Task<string?> TryAsync(string url)
        {
            try
            {
                // Preserve the official-source preference when performance is similar.
                if (community && Identity(url) == "mod.mcimirror.top")
                    await Task.Delay(250, budget.Token).ConfigureAwait(false);
                await probe(url, budget.Token).ConfigureAwait(false);
                return Identity(url);
            }
            catch { return null; }
        }
        // Each attempt catches its own error, including cancellation after another source wins.
        var attempts = urls.Select(TryAsync).ToList();
        try
        {
            while (attempts.Count > 0)
            {
                var completed = await Task.WhenAny(attempts).ConfigureAwait(false);
                attempts.Remove(completed);
                var result = await completed.ConfigureAwait(false);
                if (result is not null) return result;
            }
            return null;
        }
        finally { budget.Cancel(); }
    }

    private static string Identity(string url)
    {
        var uri = new Uri(url);
        return uri.Host.Equals("bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase)
            ? uri.Host + "/" + uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
            : uri.Host;
    }

    private static string? GetCommunityGroup(IReadOnlyList<string> urls)
    {
        if (urls.Count != 2 || !Uri.TryCreate(urls[0], UriKind.Absolute, out var first) ||
            !Uri.TryCreate(urls[1], UriKind.Absolute, out var second) ||
            first.Scheme != "https" || second.Scheme != "https" || !first.IsDefaultPort || !second.IsDefaultPort ||
            first.UserInfo.Length != 0 || second.UserInfo.Length != 0 || first.AbsolutePath != second.AbsolutePath)
            return null;

        var (official, mirror) = first.IdnHost == "mod.mcimirror.top" ? (second, first) : (first, second);
        if (mirror.IdnHost != "mod.mcimirror.top") return null;
        return official.IdnHost switch
        {
            "cdn.modrinth.com" or "edge.forgecdn.net" => "community|" + official.IdnHost,
            _ => null
        };
    }

    private static string? GetVanillaGroup(IReadOnlyList<string> urls)
    {
        if (urls.Count < 2) return null;
        string? category = null;
        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") return null;
            var current = uri.IdnHost.ToLowerInvariant() switch
            {
                "resources.download.minecraft.net" => "assets",
                "libraries.minecraft.net" => "libraries",
                "piston-data.mojang.com" or "launcher.mojang.com" =>
                    uri.AbsolutePath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? "client" : "metadata",
                "piston-meta.mojang.com" or "launchermeta.mojang.com" => "metadata",
                "bmclapi2.bangbang93.com" => null,
                _ => "unsupported"
            };
            if (current == "unsupported") return null;
            if (current is not null) category = current;
        }
        return category is null ? null : category + "|" + string.Join("|", urls.Select(Identity).Distinct().Order());
    }
}
