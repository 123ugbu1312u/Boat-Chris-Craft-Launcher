using System;
using System.Linq;
using System.Reflection;
using System.Text;
using BCCL.Core.Utils.Exts;
using BCCL.Core.Utils.OS;

namespace BCCL.Core.App;

// ReSharper disable InconsistentNaming
public static class Secrets
{
    /// <summary>
    /// 微软 OAuth 的 Client ID
    /// </summary>
    public static string MSOAuthClientId
    {
        get
        {
            // A public OAuth application identifier may be supplied to Release builds too.
            var runtimeId = MicrosoftOAuthConfiguration.NormalizeOrEmpty(Environment.GetEnvironmentVariable("BCCL_MS_CLIENT_ID"));
            if (runtimeId.Length > 0) return runtimeId;
            if (HasBundledMicrosoftOAuthClientId) return EmbeddedMSOAuthClientId;
            return MicrosoftOAuthConfiguration.Read(MicrosoftOAuthConfiguration.FilePath);
        }
    }

    public static bool HasBundledMicrosoftOAuthClientId => EmbeddedMSOAuthClientId.Length > 0;

    private static readonly string EmbeddedMSOAuthClientId = ReadBundledMicrosoftOAuthClientId();

    private static string ReadBundledMicrosoftOAuthClientId()
    {
        var encodedId = typeof(Secrets).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "BCCL.MicrosoftOAuthClientIdBase64")?.Value;
        if (string.IsNullOrEmpty(encodedId)) return string.Empty;
        try
        {
            return MicrosoftOAuthConfiguration.NormalizeOrEmpty(Encoding.UTF8.GetString(Convert.FromBase64String(encodedId)));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// CurseForge API 的 Client ID
    /// </summary>
    public static string CurseForgeAPIKey { get; } = EnvironmentInterop.GetSecret("CURSEFORGE_API_KEY", readEnvDebugOnly: true).ReplaceNullOrEmpty();

    /// <summary>
    /// Natayark ID OAuth 的 Client ID
    /// </summary>
    public static string NatayarkClientId { get; } = EnvironmentInterop.GetSecret("NAID_CLIENT_ID", readEnvDebugOnly: true).ReplaceNullOrEmpty();

    /// <summary>
    /// Natayark ID OAuth 的 Client ID
    /// </summary>
    public static string NatayarkClientSecret { get; } = EnvironmentInterop.GetSecret("NAID_CLIENT_SECRET", readEnvDebugOnly: true).ReplaceNullOrEmpty();

    /// <summary>
    /// 联机根服务器
    /// </summary>
    public static string[] LinkServers { get; } = EnvironmentInterop.GetSecret("LINK_SERVER_ROOT", readEnvDebugOnly: true).ReplaceNullOrEmpty().Split("|");

    /// <summary>
    /// 当前版本的 Git 提交 SHA
    /// </summary>
    public static string CommitHash { get; } = EnvironmentInterop.GetSecret("GITHUB_SHA", readEnvDebugOnly: true).ReplaceNullOrEmpty();
}
