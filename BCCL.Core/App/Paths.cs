using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using BCCL.Core.Utils.OS;
using Special = System.Environment.SpecialFolder;

namespace BCCL.Core.App;

/// <summary>
/// Application global paths.<br/>
/// <b>NOTE</b>: The behaviors of all path strings depends on <see cref="Path"/> API provided by
/// .NET standard library. You should use <see cref="Path"/> and other APIs relative to it to process
/// any path string from this service, rather than concat paths manually.
/// </summary>
public static partial class Paths
{
    public const string DataDirectoryName = "BCCL";
    /// <summary>
    /// The default directory used for relative path combining.
    /// </summary>
    public static string DefaultDirectory => Basics.ExecutableDirectory;

    private static string _data;
    private static string _sharedData;
    private static string _sharedLocalData;
    private static string _temp;
    
    /// <summary>
    /// Per-instance data directory.
    /// </summary>
    public static string Data { get => _data; set => _data = value; }

    /// <summary>
    /// Shared synchronized data directory.
    /// </summary>
    public static string SharedData { get => _sharedData; set => _sharedData = value; }
    
    /// <summary>
    /// Shared synchronized data directory of old versions.<br/>
    /// Keep the value just for migration, DO NOT USE IT.
    /// </summary>
    public static string OldSharedData { get; set; }

    /// <summary>
    /// Shared local data directory, used to put some large files that can be released or downloaded back anytime.
    /// </summary>
    public static string SharedLocalData { get => _sharedLocalData; set => _sharedLocalData = value; }

    /// <summary>Writable local data for applications running with a low-integrity token.</summary>
    public static string? RestrictedLocalData => IsLowIntegrity
        ? LowIntegrityData ?? Path.Combine(Data, "Restricted")
        : null;
    
    /// <summary>
    /// Temporary files directory (can be deleted anytime, except when the program is running).
    /// </summary>
    public static string Temp { get => _temp; set => _temp = value; }

    internal static string? LowIntegrityData { get; }
    internal static bool IsLowIntegrity { get; }

    /// <summary>
    /// Get path string relative to a special folder.
    /// </summary>
    /// <param name="folder">the special folder</param>
    /// <param name="relative">the relative path</param>
    /// <returns>the path string relative to the special folder</returns>
    public static string GetSpecialPath(Special folder, string relative)
    {
        var folderPath = Environment.GetFolderPath(folder);
        return Path.Combine(folderPath, relative);
    }

    static Paths()
    {
#if DEBUG
        const string name = "BCCL_Debug";
        const string oldName = "." + LegacyCompatibility.SharedDirectoryName + "Debug";
        const string legacyName = LegacyCompatibility.SharedDirectoryName + "_Debug";
#else
        const string name = "BCCL";
        const string oldName = "." + LegacyCompatibility.SharedDirectoryName;
        const string legacyName = LegacyCompatibility.SharedDirectoryName;
#endif
        // fill paths
        _data = Path.Combine(DefaultDirectory, DataDirectoryName);
        _sharedData = GetSpecialPath(Special.ApplicationData, name);
        _sharedLocalData = GetSpecialPath(Special.LocalApplicationData, name);
        _temp = Path.Combine(Path.GetTempPath(), name);
        OldSharedData = GetSpecialPath(Special.ApplicationData, oldName);
#if DEBUG
        // read environment variables
        EnvironmentInterop.ReadVariable("BCCL_PATH", ref _data);
        EnvironmentInterop.ReadVariable("BCCL_PATH_SHARED", ref _sharedData);
        EnvironmentInterop.ReadVariable("BCCL_PATH_LOCAL", ref _sharedLocalData);
        EnvironmentInterop.ReadVariable("BCCL_PATH_TEMP", ref _temp);
#endif
        IsLowIntegrity = OperatingSystem.IsWindows() && _IsLowIntegrity();
        if (IsLowIntegrity)
        {
            LowIntegrityData = _GetLocalLowFolder(name);
            // A standard launch must never consume configuration or cache written by a low-integrity process.
            _temp = Path.Combine(LowIntegrityData ?? Path.Combine(_data, "Restricted"), "Temp");
        }
        // create directories
        try { Directory.CreateDirectory(_data); }
        catch (UnauthorizedAccessException) when (LowIntegrityData is not null)
        {
            var installId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(_data.ToUpperInvariant())));
            _data = Directory.CreateDirectory(Path.Combine(LowIntegrityData, "Installations", installId)).FullName;
        }
        if (!IsLowIntegrity)
        {
            Directory.CreateDirectory(_sharedData);
            Directory.CreateDirectory(_sharedLocalData);
            LegacyCompatibility.CopySharedData(legacyName, _sharedData, _sharedLocalData);
        }
        Directory.CreateDirectory(_temp);
    }

    private static bool _IsLowIntegrity()
    {
        const int tokenIntegrityLevel = 25;
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        var token = identity.AccessToken;
        _ = GetTokenInformation(token, tokenIntegrityLevel, IntPtr.Zero, 0, out var length);
        if (length == 0) return false;
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (GetTokenInformation(token, tokenIntegrityLevel, buffer, length, out _) == 0) return false;
            var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;
            return int.TryParse(sid.AsSpan(sid.LastIndexOf('-') + 1), out var rid) && rid < 0x2000;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string? _GetLocalLowFolder(string name)
    {
        var folderId = new Guid("A520A1A4-1780-4FF6-BD18-167343C5AF16");
        var result = SHGetKnownFolderPath(ref folderId, 0, IntPtr.Zero, out var rawPath);
        try
        {
            var path = Marshal.PtrToStringUni(rawPath);
            if (result != 0 || string.IsNullOrWhiteSpace(path)) return null;
            return Directory.CreateDirectory(Path.Combine(path, name)).FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        finally { Marshal.FreeCoTaskMem(rawPath); }
    }

    [LibraryImport("advapi32.dll")]
    private static partial int GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        IntPtr information, int informationLength, out int returnLength);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);
}
