using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BCCL;
using BCCL.Core.App.Localization;
using BCCL.Core.Utils;
using BCCL.Network;

namespace BCCL
{
    public static class ModAssets
    {
        // 获取索引
        /// <summary>
        ///     获取某实例资源文件索引的对应 Json 项，详见实例 Json 中的 assetIndex 项。失败会抛出异常。
        /// </summary>
        public static JsonNode McAssetsGetIndex(McInstance mcInstance, bool returnLegacyOnError = false,
            bool checkURLEmpty = false)
        {
            string assetsName;
            try
            {
                while (true)
                {
                    var index = mcInstance.JsonObject["assetIndex"];
                    if (index is not null && index["id"] is not null)
                        return index;
                    if (mcInstance.JsonObject["assets"] is not null)
                        assetsName = mcInstance.JsonObject["assets"].ToString();
                    if (checkURLEmpty && index["url"] is not null)
                        return index;
                    // 下一个实例
                    if (string.IsNullOrEmpty(mcInstance.InheritInstanceName))
                        break;
                    mcInstance = new McInstance(Path.Combine(ModFolder.mcFolderSelected, "versions", mcInstance.InheritInstanceName));
                }
            }
            catch
            {
            }

            // 无法获取到下载地址
            if (returnLegacyOnError)
            {
                // 返回 assets 文件名会由于没有下载地址导致全局失败
                // If AssetsName IsNot Nothing AndAlso AssetsName <> "legacy" Then
                // Log("[Minecraft] 无法获取资源文件索引下载地址，使用 assets 项提供的资源文件名：" & AssetsName)
                // Return GetJson("{""id"": """ & AssetsName & """}")
                // Else
                ModBase.Log("[Minecraft] 无法获取资源文件索引下载地址，使用默认的 legacy 下载地址");
                return (JsonNode)ModBase.GetJson(@"{
                    ""id"": ""legacy"",
                    ""sha1"": ""c0fd82e8ce9fbc93119e40d96d5a4e62cfa3f729"",
                    ""size"": 134284,
                    ""url"": ""https://launchermeta.mojang.com/mc-staging/assets/legacy/c0fd82e8ce9fbc93119e40d96d5a4e62cfa3f729/legacy.json"",
                    ""totalSize"": 111220701
                }");
            }
            // End If

            throw new Exception(Lang.Text("Minecraft.Error.NoAssetIndexInfo"));
        }

        /// <summary>
        ///     获取某实例资源文件索引名，优先使用 assetIndex，其次使用 assets。失败会返回 legacy。
        /// </summary>
        public static string McAssetsGetIndexName(McInstance mcInstance)
        {
            try
            {
                while (true)
                {
                    if (mcInstance.JsonObject["assetIndex"] is not null &&
                        mcInstance.JsonObject["assetIndex"]["id"] is not null)
                        return mcInstance.JsonObject["assetIndex"]["id"].ToString();
                    if (mcInstance.JsonObject["assets"] is not null) return mcInstance.JsonObject["assets"].ToString();
                    if (string.IsNullOrEmpty(mcInstance.InheritInstanceName))
                        break;
                    mcInstance = new McInstance(Path.Combine(ModFolder.mcFolderSelected, "versions", mcInstance.InheritInstanceName));
                }
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "获取资源文件索引名失败");
            }

            return "legacy";
        }

        // 获取列表
        public struct McAssetsToken
        {
            /// <summary>
            ///     文件的完整本地路径。
            /// </summary>
            public string localPath;

            /// <summary>
            ///     Json 中书写的源路径。例如 minecraft/sounds/mob/stray/death2.ogg 。
            /// </summary>
            public string sourcePath;

            /// <summary>
            ///     文件大小。若无有效数据即为 0。
            /// </summary>
            public long size;

            /// <summary>
            ///     文件的 Hash 校验码。
            /// </summary>
            public string hash;

            public override string ToString()
            {
                return ModBase.GetString(size) + " | " + localPath;
            }
        }

        internal static string McAssetsHashPrefix(string hash)
        {
            return hash[..2];
        }

        internal static string McAssetsUrl(string hash)
        {
            return $"https://resources.download.minecraft.net/{McAssetsHashPrefix(hash)}/{hash}";
        }

        private sealed class AssetIndex
        {
            public required Dictionary<string, AssetEntry> Objects { get; init; }
            [JsonPropertyName("map_to_resources")] public bool? MapToResources { get; init; }
            public bool? Virtual { get; init; }
        }

        private readonly record struct AssetEntry
        {
            public required string Hash { get; init; }
            public required long Size { get; init; }
        }

        /// <summary>
        ///     获取 Minecraft 的资源文件列表。失败会抛出异常。
        /// </summary>
        internal static List<McAssetsToken> McAssetsListGet(McInstance mcInstance)
        {
            var indexName = McAssetsGetIndexName(mcInstance);
            try
            {
                // 初始化
                var assetsPath = Path.Combine(ModFolder.mcFolderSelected, "assets");
                var indexPath = Path.Combine(assetsPath, "indexes", indexName + ".json");
                if (!File.Exists(indexPath))
                    throw new FileNotFoundException(Lang.Text("Minecraft.Error.AssetIndexNotFound"), indexPath);
                AssetIndex? index;
                try
                {
                    using var stream = File.OpenRead(indexPath);
                    index = JsonSerializer.Deserialize<AssetIndex>(stream, JsonCompat.SerializerOptions);
                }
                catch (JsonException)
                {
                    // 保留旧整合包中非 UTF-8 索引的文本解码兼容性。
                    index = JsonSerializer.Deserialize<AssetIndex>(ModBase.ReadFile(indexPath), JsonCompat.SerializerOptions);
                }
                if (index?.Objects is null) throw new InvalidDataException(indexPath);
                var mapped = index.MapToResources == true;
                var root = mapped ? Path.Combine(mcInstance.PathIndie, "resources")
                    : index.Virtual == true ? Path.Combine(assetsPath, "virtual", "legacy")
                    : Path.Combine(assetsPath, "objects");
                var result = new List<McAssetsToken>(index.Objects.Count);

                // 读取列表
                foreach (var (name, file) in index.Objects)
                {
                    result.Add(new McAssetsToken
                    {
                        localPath = mapped || index.Virtual == true
                            ? Path.Combine(root, name.Replace('/', '\\'))
                            : Path.Combine(root, McAssetsHashPrefix(file.Hash), file.Hash),
                        sourcePath = name,
                        hash = file.Hash,
                        size = file.Size
                    });
                }

                return result;
            }

            catch (Exception ex)
            {
                ModBase.Log(ex, "获取资源文件列表失败：" + indexName);
                throw;
            }
        }

        // 目录枚举已返回文件大小。仅在本轮检查中复用，避免逐个打开数千个资源的文件属性。
        internal static IEnumerable<McAssetsToken> MissingAssets(List<McAssetsToken> assets, bool requireNonEmpty,
            ModLoader.LoaderBase? progress = null)
        {
            var checkedCount = 0;
            foreach (var group in assets.GroupBy(a => Path.GetDirectoryName(a.localPath)!))
            {
                Dictionary<string, long>? sizes = null;
                if (group.Count() > 1)
                {
                    try
                    {
                        var files = new FileSystemEnumerable<(string Name, long Size)>(group.Key,
                            static (ref FileSystemEntry entry) => (entry.FileName.ToString(), entry.Length))
                        {
                            ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory
                        };
                        sizes = new Dictionary<string, long>(group.Count(), StringComparer.Ordinal);
                        foreach (var file in files) sizes[file.Name] = file.Size;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        sizes = null; // 无法枚举时仍可按路径检查
                    }
                }

                foreach (var asset in group)
                {
                    var name = Path.GetFileName(asset.localPath.AsSpan());
                    if (sizes is null || !sizes.TryGetValue(name.SequenceEqual(asset.hash) ? asset.hash : name.ToString(), out var length))
                    {
                        var file = new FileInfo(asset.localPath);
                        length = file.Exists ? file.Length : -1;
                    }
                    if (length < 0 || (requireNonEmpty && length == 0) || (asset.size != 0 && asset.size != length))
                        yield return asset;
                }
                checkedCount += group.Count();
                if (progress is not null) progress.Progress = 0.05d + 0.94d * checkedCount / assets.Count;
            }
        }

        // 获取缺失列表
        /// <summary>
        ///     获取实例缺失的资源文件所对应的 NetTaskFile。
        /// </summary>
        public static List<DownloadFile> McAssetsFixList(McInstance mcInstance, bool checkHash,
            [Optional] ref ModLoader.LoaderBase progressFeed)
        {
            // 如果需要检查 Hash，则留到下载时处理，以借助多线程加快检查速度
            if (checkHash)
                return McAssetsListGet(mcInstance).Select(token =>
                {
                    var hash = token.hash;
                    return new DownloadFile(
                        ModDownload.DlSourceAssetsGet(McAssetsUrl(hash)),
                        token.localPath,
                        new ModBase.FileChecker(actualSize: token.size == 0L ? -1 : token.size, hash: hash));
                }).ToList();
            // 如果不检查 Hash，则立即处理
            var result = new List<DownloadFile>();

            try
            {
                var assetsList = McAssetsListGet(mcInstance);
                if (progressFeed is not null)
                    progressFeed.Progress = 0.04d;
                foreach (var token in MissingAssets(assetsList, false, progressFeed))
                {
                    // 文件不存在，添加下载
                    var hash = token.hash;
                    result.Add(new DownloadFile(
                        ModDownload.DlSourceAssetsGet(McAssetsUrl(hash)),
                        token.localPath,
                        new ModBase.FileChecker(actualSize: token.size == 0L ? -1 : token.size, hash: hash)));
                }
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "获取实例缺失的资源文件下载列表失败");
            }

            if (progressFeed is not null)
                progressFeed.Progress = 0.99d;
            return result;
        }
    }
}
