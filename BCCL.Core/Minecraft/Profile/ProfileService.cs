using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using BCCL.Core.App;
using BCCL.Core.App.Configuration;
using BCCL.Core.App.IoC;
using BCCL.Core.Minecraft.IdentityModel;
using BCCL.Core.Minecraft.Profile.Models;
using BCCL.Core.Minecraft.Profile.Authentication;
using BCCL.Core.Utils;
using BCCL.Core.Utils.Secret;

namespace BCCL.Core.Minecraft.Profile;

[LifecycleScope("profile", "档案服务")]
[LifecycleService(LifecycleState.Loaded)]
public partial class ProfileService
{
    private const string EmptyProfiles = "{\"lastUsed\":-1,\"profiles\":[]}";
    private const string VaultMarker = "{\"lastUsed\":-1,\"profiles\":[],\"windowsCredentials\":true}";
    private const string RevisionProperty = "credentialRevision";
    private static readonly ProfileManagement<McProfile> _profiles = new();
    private static readonly object _saveLock = new();
    private static readonly WindowsProfileCredentials _credentials = new(_GetCredentialTarget());
    private static bool _preserveUnreadableConfig;
    private static long _revision;
    private static string? _savedProfiles;

    public static IReadOnlyList<McProfile> Profiles => _profiles.GetAll();
    public static McProfile? Current => _profiles.Current;
    public static int LastUsedProfile => _profiles.LastUsed;
    public static bool IsLoaded => _profiles.IsLoaded;
    public static bool IsCreatingProfile { get; set; }

    [LifecycleStart]
    private static Task _Start()
    {
        Load();
        return Task.CompletedTask;
    }

    [LifecycleStop]
    private static void _Stop()
    {
        if (IsLoaded) Save();
    }

    public static void Load()
    {
        lock (_saveLock)
        {
            if (!_profiles.IsLoaded) _LoadProfiles();
        }
    }

    private static void _LoadProfiles()
    {
        var encryptedProvider = ConfigService.GetProvider(ConfigSource.SharedEncrypt);
        var hasConfiguredProfiles = encryptedProvider.GetValue<string>("Profile", out var configured);
        if (!hasConfiguredProfiles && ConfigService.GetProvider(ConfigSource.Shared).GetValue<string>("Profile", out var rawProfile))
        {
            configured = rawProfile;
            hasConfiguredProfiles = true;
        }

        string? credential = null;
        if (!Paths.IsLowIntegrity)
        {
            try { credential = _credentials.Read(); }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidDataException)
            {
                Context.Warn("Windows 凭据暂时无法读取，将检查加密档案配置。", ex);
            }
        }

        var configuredRevision = _ReadRevision(configured);
        var credentialRevision = _ReadRevision(credential);
        _revision = Math.Max(credentialRevision ?? 0, configuredRevision ?? 0);
        if (credential is not null && credentialRevision is { } saved &&
            saved >= (configuredRevision ?? 0) && _TryLoad(credential))
        {
            _preserveUnreadableConfig = hasConfiguredProfiles && configuredRevision is null;
            _savedProfiles = _profiles.Serialize();
            _EnsureProfileIds();
            if (!string.Equals(configured, VaultMarker, StringComparison.Ordinal)) _WriteVaultMarker();
            Save();
            return;
        }

        if (hasConfiguredProfiles)
        {
            if (_TryLoad(configured))
            {
                if (configured == VaultMarker)
                {
                    _savedProfiles = _profiles.Serialize();
                    return;
                }
                _EnsureProfileIds();
                Save();
                return;
            }
            Context.Warn("现有档案配置无法读取，将保留原始配置。");
            _preserveUnreadableConfig = true;
            _LoadEmpty();
            return;
        }

        if (credential is not null)
        {
            Context.Warn("Windows 档案凭据格式无效，请重新登录以保存新的登录状态。");
            _LoadEmpty();
            return;
        }

        if (!_TryMigrateLegacy(out var migrated))
        {
            Context.Warn("旧档案迁移失败，将保留原有档案。");
            _LoadEmpty();
            return;
        }
        _profiles.LoadFromString(migrated ?? EmptyProfiles);
        if (migrated is null) _savedProfiles = _profiles.Serialize();
        else Save();
    }

    private static void _LoadEmpty()
    {
        _profiles.LoadFromString(EmptyProfiles);
        _savedProfiles = _profiles.Serialize();
    }

    public static void Save()
    {
        lock (_saveLock)
        {
            if (!IsLoaded) return;
            var json = _profiles.Serialize();
            if (string.Equals(_savedProfiles, json, StringComparison.Ordinal)) return;

            _revision = Math.Max(_revision + 1, DateTime.UtcNow.Ticks);
            var archive = (JsonObject)JsonNode.Parse(json)!;
            archive[RevisionProperty] = _revision;
            var payload = archive.ToJsonString();

            if (!Paths.IsLowIntegrity)
            {
                try
                {
                    _credentials.Write(payload);
                    _savedProfiles = json;
                    _WriteVaultMarker();
                    return;
                }
                catch (Exception ex) when (ex is Win32Exception or IOException or InvalidDataException)
                {
                    Context.Warn("Windows 凭据暂时无法写入，将使用加密档案配置。", ex);
                }
            }

            if (_preserveUnreadableConfig)
            {
                Context.Warn("Windows 凭据保存失败，已保留无法读取的旧档案配置。");
                return;
            }
            Config.System.ProfilesConfig.SetValue(payload, forceNewValue: true);
            _savedProfiles = json;
        }
    }

    private static string _GetCredentialTarget()
    {
        var path = Path.GetFullPath(Paths.SharedData).ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(path));
        return "BCCL/Minecraft Accounts/" + Convert.ToHexString(hash.AsSpan(0, 8));
    }

    private static long? _ReadRevision(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            if (JsonCompat.ParseNode(json) is not JsonObject root || root["profiles"] is not JsonArray) return null;
            return root[RevisionProperty] is JsonValue value &&
                   value.TryGetValue<long>(out var revision) &&
                   revision > 0 && revision < DateTime.MaxValue.Ticks ? revision : 0;
        }
        catch (JsonException) { return null; }
    }

    private static void _WriteVaultMarker()
    {
        if (!_preserveUnreadableConfig)
            Config.System.ProfilesConfig.SetValue(VaultMarker);
    }

    public static void Add(McProfile profile, bool select = true)
    {
        _EnsureLoaded();
        if (string.IsNullOrWhiteSpace(profile.ProfileId)) profile.ProfileId = Guid.NewGuid().ToString("N");
        _profiles.Add(profile, select);
        Save();
    }

    public static void Update(McProfile origin, McProfile current)
    {
        _EnsureLoaded();
        _profiles.Update(origin, current);
        Save();
    }

    public static void Remove(McProfile profile)
    {
        _EnsureLoaded();
        _profiles.Delete(profile);
        Save();
    }

    public static void Select(McProfile? profile)
    {
        _EnsureLoaded();
        _profiles.Select(profile);
        Save();
    }

    public static void SelectAt(int index)
    {
        _EnsureLoaded();
        _profiles.SelectAt(index);
        Save();
    }

    public static void Clear()
    {
        _EnsureLoaded();
        _profiles.Clear();
        Save();
    }

    public static async Task<McProfile> AuthenticateAsync(ProfileType profileType, AuthenticationRequest request,
        McProfile? existing, bool select, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        _EnsureLoaded();

        var canUseExisting = existing?.ProfileType == profileType;

        if (canUseExisting && !request.ForceRefresh &&
            (profileType is ProfileType.Microsoft or ProfileType.YggdrasilConnect) &&
            existing!.ExpiresAt is { } expires &&
            expires > DateTimeOffset.UtcNow.AddMinutes(1) &&
            !string.IsNullOrWhiteSpace(existing.AccessToken))
        {
            if (select) Select(existing);
            return existing;
        }

        var provider = await _CreateProviderAsync(profileType, request, existing, token).ConfigureAwait(false);
        AuthenticationResult? result = null;

        if (canUseExisting && profileType == ProfileType.Authlib && !request.ForceRefresh &&
            !request.ForceReselectProfile)
        {
            try
            {
                if (await provider.ValidateAsync(existing!, token).ConfigureAwait(false))
                {
                    if (select) Select(existing!);
                    return existing!;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Context.Warn("验证第三方档案失败，将尝试刷新", ex);
            }
        }

        if (canUseExisting && (!request.ForceReselectProfile || profileType != ProfileType.Authlib))
        {
            try
            {
                result = await provider.RefreshAsync(existing!, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (IdentityModelAuthenticationException ex)
            {
                Context.Warn("刷新档案失败，将尝试重新认证", ex);
                if (ex.Error?.StartsWith("xsts_", StringComparison.OrdinalIgnoreCase) == true)
                    throw;
                if (!string.Equals(ex.Error, "invalid_grant", StringComparison.OrdinalIgnoreCase) &&
                    request.RefreshFailureHandler is not null &&
                    await request.RefreshFailureHandler(ex, token).ConfigureAwait(false))
                {
                    if (select) Select(existing!);
                    return existing!;
                }
                // Reauthorizing the Microsoft account does not resolve a Minecraft Services refusal.
                if (ex.Error == MicrosoftProvider.MinecraftLoginForbidden)
                    throw;
            }
            catch (Exception ex)
            {
                if (request.RefreshFailureHandler is not null &&
                    await request.RefreshFailureHandler(ex, token).ConfigureAwait(false))
                {
                    if (select) Select(existing!);
                    return existing!;
                }
                if (profileType == ProfileType.Authlib &&
                    !string.IsNullOrWhiteSpace(request.Username) && !string.IsNullOrWhiteSpace(request.Password))
                {
                    Context.Warn("刷新第三方档案失败，将尝试使用凭据重新认证", ex);
                }
                else
                {
                    throw;
                }
            }
        }

        if (result is null)
        {
            var loginRequest = request with { RefreshToken = null, IdToken = existing?.IdToken ?? request.IdToken };
            result = await provider.AuthenticateAsync(loginRequest, token).ConfigureAwait(false);
        }

        var matched = canUseExisting ? existing : _FindMatchingProfile(result);
        return ApplyAuthenticationResult(result, matched, select);
    }

    public static McProfile ApplyAuthenticationResult(AuthenticationResult result, McProfile? existing = null, bool select = true)
    {
        ArgumentNullException.ThrowIfNull(result);
        var profile = existing?.Clone() ?? new McProfile { ProfileId = Guid.NewGuid().ToString("N") };
        profile.ProfileType = result.ProfileType;
        profile.UserName = result.UserName;
        profile.Uuid = result.Uuid;
        profile.AccessToken = result.AccessToken;
        profile.RefreshToken = result.RefreshToken;
        profile.ClientToken = result.ClientToken;
        profile.TokenType = result.TokenType;
        profile.ExpiresAt = result.ExpiresAt;
        profile.RawJson = result.RawJson;
        profile.Server = result.Server ?? profile.Server;
        profile.ServerName = result.ServerName ?? profile.ServerName;
        profile.LoginName = result.LoginName ?? profile.LoginName;
        profile.Password = result.Password ?? profile.Password;
        profile.Provider = result.Provider ?? profile.Provider;
        profile.DiscoveryAddress = result.DiscoveryAddress ?? profile.DiscoveryAddress;
        profile.IdToken = result.IdToken ?? profile.IdToken;
        if (existing is null) Add(profile, select);
        else
        {
            Update(existing, profile);
            if (select) Select(profile);
        }
        return profile;
    }

    public static bool HasMicrosoftProfile => Profiles.Any(p => p.ProfileType == ProfileType.Microsoft);

    private static async Task<IAuthenticateProvider> _CreateProviderAsync(ProfileType profileType,
        AuthenticationRequest request, McProfile? existing, CancellationToken token)
    {
        switch (profileType)
        {
            case ProfileType.Microsoft:
                return new MicrosoftProvider();
            case ProfileType.Authlib:
                return new AuthlibProvider(request.Server ?? existing?.Server ??
                    throw new InvalidOperationException("Authlib profile has no server."));
            case ProfileType.YggdrasilConnect:
            {
                var provider = new YggdrasilConnectProvider(
                    request.DiscoveryAddress ?? existing?.DiscoveryAddress ??
                    throw new InvalidOperationException("Yggdrasil Connect profile has no discovery address."),
                    request.ClientId,
                    request.Server ?? existing?.Server);
                await provider.InitializeAsync(token).ConfigureAwait(false);
                return provider;
            }
            default:
                throw new InvalidOperationException($"Profile type '{profileType}' does not require remote authentication.");
        }
    }

    private static McProfile? _FindMatchingProfile(AuthenticationResult result)
        => Profiles.FirstOrDefault(profile =>
            profile.ProfileType == result.ProfileType &&
            string.Equals(profile.Uuid, result.Uuid, StringComparison.Ordinal) &&
            (result.ProfileType == ProfileType.Microsoft ||
             string.Equals(profile.Server, result.Server, StringComparison.OrdinalIgnoreCase)));

    private static void _EnsureLoaded()
    {
        if (!IsLoaded) Load();
    }

    private static bool _TryLoad(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            var node = JsonCompat.ParseNode(json);
            if (node is not JsonObject root || root["profiles"] is not JsonArray)
                return false;
            _profiles.LoadFromString(json);
            return true;
        }
        catch (Exception ex)
        {
            Context.Warn("读取新档案配置失败，将尝试迁移旧档案", ex);
            return false;
        }
    }

    private static void _EnsureProfileIds()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in Profiles)
        {
            if (!string.IsNullOrWhiteSpace(profile.ProfileId) && ids.Add(profile.ProfileId)) continue;
            do profile.ProfileId = Guid.NewGuid().ToString("N");
            while (!ids.Add(profile.ProfileId));
        }
    }

    private static bool _TryMigrateLegacy(out string? migrated)
    {
        migrated = null;
        var candidates = new[]
        {
            Path.Combine(Paths.OldSharedData, "profiles.json"),
            Path.Combine(Paths.SharedData, "profiles.json")
        };
        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null) return true;

        try
        {
            var root = JsonCompat.ParseNode(File.ReadAllText(path)) as JsonObject;
            if (root?["profiles"] is not JsonArray oldProfiles) return false;
            var result = new ProfileJson<McProfile>
            {
                LastUsed = root["lastUsed"]?.GetValue<int>() ?? -1
            };

            foreach (var node in oldProfiles.OfType<JsonObject>())
            {
                var type = node["type"]?.ToString()?.ToLowerInvariant();
                var profile = new McProfile
                {
                    ProfileId = Guid.NewGuid().ToString("N"),
                    UserName = node["username"]?.ToString() ?? string.Empty,
                    Uuid = node["uuid"]?.ToString() ?? string.Empty,
                    Description = node["desc"]?.ToString() ?? string.Empty,
                    SkinHeadId = node["skinHeadId"]?.ToString() ?? string.Empty,
                    Server = node["server"]?.ToString(),
                    ServerName = node["serverName"]?.ToString(),
                    LoginName = _Decrypt(node["name"]?.ToString()),
                    Password = _Decrypt(node["password"]?.ToString()),
                    ClientToken = _Decrypt(node["clientToken"]?.ToString()),
                    AccessToken = _Decrypt(node["accessToken"]?.ToString()),
                    RefreshToken = _Decrypt(node["refreshToken"]?.ToString()),
                    RawJson = _Decrypt(node["rawJson"]?.ToString()),
                    TokenType = "Bearer",
                    ProfileType = type switch
                    {
                        "microsoft" => ProfileType.Microsoft,
                        "authlib" => ProfileType.Authlib,
                        _ => ProfileType.Offline
                    }
                };

                if (node["expires"]?.GetValue<long>() is { } expires && expires > 0)
                {
                    try
                    {
                        profile.ExpiresAt = DateTimeOffset.FromUnixTimeMilliseconds(expires);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        profile.ExpiresAt = null;
                    }
                }
                result.Profiles.Add(profile);
            }

            migrated = JsonSerializer.Serialize(result, JsonCompat.SerializerOptions);
            return true;
        }
        catch (Exception ex)
        {
            Context.Error("迁移旧档案失败", ex);
            return false;
        }
    }

    private static string _Decrypt(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        try { return EncryptHelper.SecretDecrypt(value); }
        catch { return value; }
    }
}
