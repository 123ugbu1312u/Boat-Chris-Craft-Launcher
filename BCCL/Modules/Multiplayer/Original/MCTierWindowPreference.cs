using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BCCL.Core.App;

namespace BCCL.Multiplayer.Original;

internal static class MCTierWindowPreference
{
    private static string SettingsPath => Path.Combine(Basics.ExecutableDirectory, "BCCL", "setting.multiplayer.json");

    internal static bool Load()
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath))?.DetachedWindow == true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ModBase.Log(error, "[Multiplayer] 无法读取独立联机窗口设置", ModBase.LogLevel.Debug);
            return false;
        }
    }

    internal static void Save(bool detached)
    {
        var path = SettingsPath;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Settings(detached)) + Environment.NewLine);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ModBase.Log(error, "[Multiplayer] 无法保存独立联机窗口设置", ModBase.LogLevel.Hint,
                userSummary: "无法保存独立联机窗口设置，请检查 BCCL 文件夹的写入权限。");
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed record Settings([property: JsonPropertyName("detachedWindow")] bool DetachedWindow);
}
