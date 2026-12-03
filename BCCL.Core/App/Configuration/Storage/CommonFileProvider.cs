using System;
using System.IO;

namespace BCCL.Core.App.Configuration.Storage;

public abstract class CommonFileProvider(string path) : IKeyValueFileProvider
{
    public string FilePath { get; set; } = path;

    public abstract T Get<T>(string key);
    public abstract void Set<T>(string key, T value);
    public abstract bool Exists(string key);
    public abstract void Remove(string key);

    protected abstract void WriteToStream(Stream stream);

    public void Sync()
    {
        Directory.CreateDirectory(Basics.GetParentPath(FilePath)!);
        var tmpFile = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        var created = false;
        try
        {
            using (var stream = new FileStream(tmpFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                WriteToStream(stream);
                stream.Flush(true);
            }

            if (File.Exists(FilePath)) File.Replace(tmpFile, FilePath, $"{FilePath}.bak");
            else File.Move(tmpFile, FilePath);
        }
        finally
        {
            if (created)
            {
                try { File.Delete(tmpFile); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logging.LogWrapper.Debug($"无法清理配置临时文件 {tmpFile}: {ex.Message}");
                }
            }
        }
    }
}
