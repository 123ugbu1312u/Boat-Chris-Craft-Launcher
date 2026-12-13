using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using BCCL.Core.App.Localization;
using BCCL.Core.Logging;
using BCCL.Core.UI;

namespace BCCL.Core.App.Configuration.Storage;

/// <summary>
/// 文件存取仓库。
/// </summary>
public class FileConfigStorage : ConfigStorage
{
    /// <summary>
    /// 键值文件实例。
    /// </summary>
    public IKeyValueFileProvider File => Volatile.Read(ref _file);
    private IKeyValueFileProvider _file;

    private readonly Channel<(string Key, Action<IKeyValueFileProvider> Apply)> _writeActionChannel;
    private readonly CancellationTokenSource _writeActionCts;
    private readonly ManualResetEventSlim _writeStopEvent = new(false);

    public FileConfigStorage(IKeyValueFileProvider file)
    {
        _file = file;
        _writeActionChannel = Channel.CreateUnbounded<(string, Action<IKeyValueFileProvider>)>();
        _writeActionCts = new CancellationTokenSource();
        Func<string, IKeyValueFileProvider>? reopen = file.GetType() == typeof(YamlFileProvider)
            ? path => new YamlFileProvider(path)
            : file.GetType() == typeof(JsonFileProvider) ? path => new JsonFileProvider(path) : null;
        var mutexName = reopen is null ? null : "Local\\BCCL.Config." + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file.FilePath).ToUpperInvariant())));
        Task.Run(async () =>
        {
            const int syncInterval = 10000;
            const int deniedRetryInterval = 60000;
            var nextSync = 0L;
            var reported = false;
            var cancelToken = _writeActionCts.Token;
            var reader = _writeActionChannel.Reader;
            var pending = new Dictionary<string, Action<IKeyValueFileProvider>>();
            try
            {
                while (!cancelToken.IsCancellationRequested)
                {
                    if (pending.Count == 0 && !await reader.WaitToReadAsync(cancelToken).ConfigureAwait(false)) break;
                    var delay = nextSync - Environment.TickCount64;
                    if (delay > 0) await Task.Delay((int)delay, cancelToken).ConfigureAwait(false);
                    SavePending(notify: true);
                }
            }
            catch (OperationCanceledException) { /* ignoring*/ }
            finally
            {
                try
                {
                    SavePending(notify: false);
                }
                finally { _writeStopEvent.Set(); }
            }

            void SavePending(bool notify)
            {
                while (reader.TryRead(out var item)) pending[item.Key] = item.Apply;
                if (pending.Count == 0) return;
                try
                {
                    using var mutex = mutexName is null ? null : new Mutex(false, mutexName);
                    if (mutex is not null)
                    {
                        try
                        {
                            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                                throw new IOException("等待其他 BCCL 窗口保存配置超时。");
                        }
                        catch (AbandonedMutexException) { }
                    }
                    try
                    {
                        var current = File;
                        // Apply only this window's edits to the latest saved snapshot.
                        var target = reopen is not null && System.IO.File.Exists(current.FilePath)
                            ? reopen(current.FilePath) : current;
                        foreach (var (key, apply) in pending)
                        {
                            try { apply(target); }
                            catch (Exception ex)
                            {
                                pending.Remove(key);
                                Report(ex, notify);
                            }
                        }
                        if (pending.Count > 0)
                        {
                            LogWrapper.Trace("Config", $"正在保存 {target.FilePath}");
                            target.Sync();
                            Volatile.Write(ref _file, target);
                            pending.Clear();
                        }
                    }
                    finally { mutex?.ReleaseMutex(); }
                    reported = false;
                    nextSync = Environment.TickCount64 + syncInterval;
                }
                catch (Exception ex)
                {
                    nextSync = Environment.TickCount64 + (ex is UnauthorizedAccessException ? deniedRetryInterval : syncInterval);
                    Report(ex, notify);
                }
            }

            void Report(Exception ex, bool notify)
            {
                if (reported) return;
                reported = true;
                LogWrapper.Warn(ex, "Config", $"配置文件保存失败：{File.FilePath}");
                if (notify)
                    HintWrapper.Show(Lang.Text("Config.Error.SaveFailed.RetryHint", File.FilePath), HintTheme.Warning);
            }
        });
    }

    protected override void OnStop()
    {
        _writeActionCts.Cancel();
        _writeStopEvent.Wait();
        _writeStopEvent.Dispose();
    }

    protected override bool OnAccess<TKey, TValue>(
        StorageAction action,
        ref TKey key,
        [NotNullWhen(true)] ref TValue value,
        object? argument)
    {
        if (key is not string strKey) throw new NotSupportedException($"Key '{key}' is not supported");
        var file = File;
#pragma warning disable CS8762 // Parameter must have a non-null value when exiting in some condition.
        switch (action)
        {
            case StorageAction.Get:
                if (!file.Exists(strKey)) return false;
                try
                {
                    value = file.Get<TValue>(strKey);
                }
                catch (Exception ex) when (ex is JsonException
                                               or InvalidCastException
                                               or FormatException
                                               or OverflowException
                                               or ArgumentException
                                               or KeyNotFoundException
                                               or InvalidDataException)
                {
                    LogWrapper.Warn(ex, "Config", $"配置项 {strKey} 读取失败（可能已损坏），重置为默认值");
                    if (!_writeActionChannel.Writer.TryWrite((strKey, target => target.Remove(strKey))))
                    {
                        LogWrapper.Warn("Config", $"配置项 {strKey} 清理任务入队失败，改为同步删除");
                        try
                        {
                            file.Remove(strKey);
                            file.Sync();
                        }
                        catch (Exception cleanupEx)
                        {
                            LogWrapper.Error(cleanupEx, "Config", $"配置项 {strKey} 同步删除失败，可能需人工处理");
                        }
                    }
                    return false;
                }
                return true;
            case StorageAction.Exists:
                // 由于 Exists 的 value 类型一定是 bool，此处可 unsafe 直接赋值
                if (typeof(TValue) == typeof(bool)) Unsafe.As<TValue, bool>(ref value) = file.Exists(strKey);
                else throw new InvalidOperationException($"Storage action '{StorageAction.Exists}' must have a boolean value");
                return true;
            case StorageAction.Set:
                var localValue = value;
                _writeActionChannel.Writer.TryWrite((strKey, target => target.Set(strKey, localValue)));
                return false;
            case StorageAction.Delete:
                _writeActionChannel.Writer.TryWrite((strKey, target => target.Remove(strKey)));
                return false;
            default: throw new InvalidOperationException($"Invalid storage action: {action}");
        }
#pragma warning restore CS8762 // Parameter must have a non-null value when exiting in some condition.
    }

    public override string ToString() => $"{base.ToString()} ({File.FilePath})";
}
