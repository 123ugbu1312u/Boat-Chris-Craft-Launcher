using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BCCL.Core.App;

namespace BCCL.Multiplayer.Original;

internal static class MCTierWindowPreference
{
    private static string SettingsPath => Path.Combine(Paths.RestrictedLocalData ?? Paths.SharedLocalData, "setting.multiplayer.json");
    private static string LegacySettingsPath => Path.Combine(Basics.ExecutableDirectory, "BCCL", "setting.multiplayer.json");

    internal static bool Load() => Load(File.Exists(SettingsPath) ? SettingsPath : LegacySettingsPath);

    internal static bool Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))?.DetachedWindow == true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ModBase.Log(error, $"无法读取独立窗口设置 {path}", ModBase.LogLevel.Debug);
            return false;
        }
    }

    internal static void Save(bool detached) => Save(SettingsPath, detached);

    internal static void Save(string path, bool detached)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Settings(detached)) + Environment.NewLine);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ModBase.Log(error, $"无法保存独立窗口设置 {path}", ModBase.LogLevel.Hint,
                userSummary: "无法保存独立窗口设置，请检查 BCCL 文件夹的写入权限。");
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed record Settings([property: JsonPropertyName("detachedWindow")] bool DetachedWindow);
}
