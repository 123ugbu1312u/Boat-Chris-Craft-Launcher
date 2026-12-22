using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BCCL.Core.IO.Net;

namespace BCCL;

internal sealed class NewsTranslator(string locale) : IDisposable
{
    private readonly HttpClient client = NetworkService.GetClient();
    private readonly SemaphoreSlim slots = new(6);
    private readonly string cache = Path.Combine(ModBase.pathTemp, "Cache", "News", locale);
    internal bool HasFailures { get; private set; }
    internal static bool Required(string language) => language is "zh-CN" or "zh-TW" or "ja-JP" or "es-ES" or "fr-FR";

    // A translated "75 折" can stand for either "75% off" or "save 25%".
    private static string FixDiscounts(string source, string translated) =>
        Regex.Replace(translated, @"(?<![\d.])([1-9]\d)\s*折", match =>
        {
            var number = int.Parse(match.Groups[1].Value);
            if (source.Contains($"{number}% off", StringComparison.OrdinalIgnoreCase) ||
                source.Contains($"save {number}%", StringComparison.OrdinalIgnoreCase)) number = 100 - number;
            else if (!source.Contains($"save {100 - number}%", StringComparison.OrdinalIgnoreCase)) return match.Value;
            return (number / 10m).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " 折";
        });

    private const string Separator = "<br/>";
    private const int Limit = 500;

    internal async Task TranslateAsync(IEnumerable<string> texts, Action<string, string> apply, CancellationToken token)
    {
        var unique = texts.Distinct().ToArray();
        var cached = await Task.Run(() => unique.ToDictionary(text => text, ReadLocal), token);
        var pending = new Dictionary<string, string[]>();
        foreach (var (text, value) in cached)
        {
            if (token.IsCancellationRequested) return;
            if (value == null) pending[text] = Split(text).ToArray();
            else if (value != text) apply(text, value);
        }

        // Queue in reading order. Multiple fragments can share one request or one cached translation.
        var requests = new Dictionary<string, Task<string>>();
        var batch = new List<string>();
        var size = 0;
        void Flush()
        {
            if (batch.Count == 0) return;
            var parts = batch.ToArray();
            var response = TranslateBatchAsync(parts, token);
            for (var i = 0; i < parts.Length; i++) requests[parts[i]] = PartAsync(response, i);
            batch.Clear();
            size = 0;
        }
        foreach (var part in pending.Values.SelectMany(parts => parts).Distinct())
        {
            var bytes = Encoding.UTF8.GetByteCount(part);
            if (size + bytes > Limit) Flush();
            batch.Add(part);
            size += bytes + Separator.Length;
        }
        Flush();

        await Task.WhenAll(pending.Select(async pair =>
        {
            var parts = await Task.WhenAll(pair.Value.Select(part => requests[part]));
            if (token.IsCancellationRequested || parts.Any(string.IsNullOrWhiteSpace)) return;
            var value = string.Join(locale is "fr-FR" or "es-ES" ? " " : "", parts);
            if (locale is "zh-CN" or "zh-TW") value = FixDiscounts(pair.Key, value);
            apply(pair.Key, value);
            try
            {
                Directory.CreateDirectory(cache);
                await File.WriteAllTextAsync(CachePath(pair.Key), value).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ModBase.Log(ex, "[News] 无法缓存新闻译文", ModBase.LogLevel.Debug);
            }
        }));
    }

    private static async Task<string> PartAsync(Task<string[]> response, int index) =>
        (await response.ConfigureAwait(false))[index];

    private string CachePath(string text) => Path.Combine(cache, ModBase.GetStringMD5(text) + ".txt");

    private string? ReadLocal(string text)
    {
        if (!Regex.IsMatch(text, "[a-zA-Z]") || Regex.IsMatch(text, @"[\u3400-\u9fff]")) return text;
        if (locale is "zh-CN" or "zh-TW" && Regex.IsMatch(text, @"^Minecraft(: Java Edition)? [\d.]+( (Release Candidate|Pre-Release) \d+)?$"))
            return text.Replace(": Java Edition", " Java 版")
                .Replace("Release Candidate", locale == "zh-TW" ? "候選版" : "候选版")
                .Replace("Pre-Release", locale == "zh-TW" ? "預發布版" : "预发布版");
        try
        {
            var path = CachePath(text);
            if (File.Exists(path))
            {
                var saved = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(saved)) return locale is "zh-CN" or "zh-TW" ? FixDiscounts(text, saved) : saved;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ModBase.Log(ex, "[News] 无法读取新闻译文", ModBase.LogLevel.Debug);
        }
        return null;
    }

    private static IEnumerable<string> Split(string text)
    {
        text = text.Trim();
        while (Encoding.UTF8.GetByteCount(text) > Limit)
        {
            Encoding.UTF8.GetEncoder().Convert(text.AsSpan(), new byte[Limit], true, out var count, out _, out _);
            var prefix = text[..count];
            var cut = prefix.LastIndexOf(". ", StringComparison.Ordinal);
            if (cut < 0) cut = prefix.LastIndexOf(' ');
            if (cut >= 0) count = cut + 1;
            yield return text[..count].TrimEnd();
            text = text[count..].TrimStart();
        }
        if (text.Length > 0) yield return text;
    }

    private async Task<string[]> TranslateBatchAsync(string[] parts, CancellationToken token)
    {
        try
        {
            await slots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var url = $"https://api.mymemory.translated.net/get?langpair=en%7C{locale}&q=" +
                          Uri.EscapeDataString(string.Join(Separator, parts));
                using var json = JsonDocument.Parse(await client.GetStringAsync(url, timeout.Token).ConfigureAwait(false));
                var root = json.RootElement;
                if (root.GetProperty("responseStatus").GetInt32() != 200)
                    throw new InvalidDataException("新闻翻译服务暂不可用。");
                var value = WebUtility.HtmlDecode(root.GetProperty("responseData").GetProperty("translatedText").GetString());
                if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("新闻译文为空。");
                if (parts.Length == 1) return [value.Trim()];
                var result = Regex.Split(value, @"<br\s*/?>", RegexOptions.IgnoreCase).Select(x => x.Trim()).ToArray();
                if (result.Length == parts.Length && result.All(x => x.Length > 0)) return result;
            }
            finally { slots.Release(); }

            // A provider may rewrite the separators. Never assign a translation to the wrong link.
            return await Task.WhenAll(parts.Select(part => PartAsync(TranslateBatchAsync([part], token), 0))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            HasFailures = true;
            if (!token.IsCancellationRequested) ModBase.Log(ex, "[News] 翻译失败，保留原文", ModBase.LogLevel.Debug);
            return new string[parts.Length];
        }
    }

    public void Dispose()
    {
        slots.Dispose();
        client.Dispose();
    }
}
