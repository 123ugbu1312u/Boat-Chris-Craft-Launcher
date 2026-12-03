using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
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
    public IKeyValueFileProvider File { get; }

    private readonly Channel<(string, Action)> _writeActionChannel;
    private readonly CancellationTokenSource _writeActionCts;
    private readonly ManualResetEventSlim _writeStopEvent = new(false);

    public FileConfigStorage(IKeyValueFileProvider file)
    {
        File = file;
        _writeActionChannel = Channel.CreateUnbounded<(string, Action)>();
        _writeActionCts = new CancellationTokenSource();
        Task.Run(async () =>
        {
            const int syncInterval = 10000;
            const int deniedRetryInterval = 60000;
            var nextSync = 0L;
            var dirty = false;
            var reported = false;
            var cancelToken = _writeActionCts.Token;
            var reader = _writeActionChannel.Reader;
            try
            {
                while (!cancelToken.IsCancellationRequested)
                {
                    if (!dirty && !await reader.WaitToReadAsync(cancelToken).ConfigureAwait(false)) break;
                    var delay = nextSync - Environment.TickCount64;
                    if (delay > 0) await Task.Delay((int)delay, cancelToken).ConfigureAwait(false);
                    ApplyPending();
                    if (dirty) Save(notify: true);
                }
            }
            catch (OperationCanceledException) { /* ignoring*/ }
            finally
            {
                try
                {
                    ApplyPending();
                    if (dirty) Save(notify: false);
                }
                finally { _writeStopEvent.Set(); }
            }

            void ApplyPending()
            {
                var pending = new Dictionary<string, Action>();
                while (reader.TryRead(out var item)) pending[item.Item1] = item.Item2;
                foreach (var action in pending.Values)
                {
                    try
                    {
                        action();
                        dirty = true;
                    }
                    catch (Exception ex)
                    {
                        Report(ex, notify: true);
                    }
                }
            }

            void Save(bool notify)
            {
                try
                {
                    LogWrapper.Trace("Config", $"正在保存 {File.FilePath}");
                    File.Sync();
                    dirty = false;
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
#pragma warning disable CS8762 // Parameter must have a non-null value when exiting in some condition.
        switch (action)
        {
            case StorageAction.Get:
                if (!File.Exists(strKey)) return false;
                try
                {
                    value = File.Get<TValue>(strKey);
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
                    if (!_writeActionChannel.Writer.TryWrite((strKey, () => File.Remove(strKey))))
                    {
                        LogWrapper.Warn("Config", $"配置项 {strKey} 清理任务入队失败，改为同步删除");
                        try
                        {
                            File.Remove(strKey);
                            File.Sync();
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
                if (typeof(TValue) == typeof(bool)) Unsafe.As<TValue, bool>(ref value) = File.Exists(strKey);
                else throw new InvalidOperationException($"Storage action '{StorageAction.Exists}' must have a boolean value");
                return true;
            case StorageAction.Set:
                var localValue = value;
                _writeActionChannel.Writer.TryWrite((strKey, () => File.Set(strKey, localValue)));
                return false;
            case StorageAction.Delete:
                _writeActionChannel.Writer.TryWrite((strKey, () => File.Remove(strKey)));
                return false;
            default: throw new InvalidOperationException($"Invalid storage action: {action}");
        }
#pragma warning restore CS8762 // Parameter must have a non-null value when exiting in some condition.
    }

    public override string ToString() => $"{base.ToString()} ({File.FilePath})";
}
