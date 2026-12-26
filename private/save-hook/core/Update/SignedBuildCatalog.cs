using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Platform;
namespace HwpSaveHook.Launcher.Update;

/// <summary>서명을 확인한 온라인 검증 빌드 목록.</summary>
public sealed record BuildCatalog(DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, IReadOnlyList<KnownHwpBuild> Builds)
{
    internal string SignedJson { get; init; } = "";
}

/// <summary>
/// 런처를 다시 배포하지 않고 새로 실기 검증한 한글 빌드를 알리는 서명 목록(updates/verified-builds.json).
/// 업데이트 매니페스트와 같은 ECDSA P-256 키로 서명하지만 서명 대상 앞에 다른 도메인 문자열을 붙여
/// 한쪽 서명을 다른 쪽에 재사용할 수 없다.
/// 목록에 있는 빌드도 런처가 그 파일에서 직접 읽은 MVID·토큰·IL 지문이 목록과 같을 때만 후킹하고,
/// 프로파일러는 compatible 모드(토큰·MVID 대조)로 다시 확인한다.
/// </summary>
public static class SignedBuildCatalog
{
    public const string Format = "hwpsavehook-builds-v1";
    public const int MaxCatalogBytes = 64 * 1024;
    public const int MaxEntries = 256;

    public const string DefaultUrl = "https://raw.githubusercontent.com/twbeatles/HwpLegacySave/main/updates/verified-builds.json";

    /// <summary>테스트용으로 다른 HTTPS 주소를 지정한다.</summary>
    public const string UrlVariable = "HWPSAVEHOOK_BUILDS_URL";

    public static string Url =>
        Environment.GetEnvironmentVariable(UrlVariable) is string custom && !string.IsNullOrWhiteSpace(custom)
            ? custom.Trim() : DefaultUrl;

    public static string GetCachePath(string? settingsDirectory = null) =>
        Path.Combine(settingsDirectory ?? SaveHookSettings.DefaultSettingsDirectory, "verified-builds.json");

    /// <summary>서명 대상 문자열. 필드 순서·형식을 고정해 JSON 직렬화 차이에 영향을 받지 않는다.</summary>
    public static byte[] CanonicalPayload(string issuedAt, string expiresAt, string builds) =>
        Encoding.UTF8.GetBytes(string.Join("\n",
            Format,
            "issued_at=" + issuedAt,
            "expires_at=" + expiresAt,
            "builds=" + builds) + "\n");

    /// <summary>목록 한 줄: SHA-256|MVID|0x토큰|제품|파일 버전. 줄은 ';'로 잇는다.</summary>
    public static string FormatEntry(KnownHwpBuild build) =>
        $"{build.Sha256.ToUpperInvariant()}|{build.Mvid:D}|0x{build.TargetToken:X8}|{build.Product}|{build.FileVersion}";

    public static string FormatEntries(IEnumerable<KnownHwpBuild> builds) => string.Join(";", builds.Select(FormatEntry));

    /// <summary>
    /// 원본 목록 파일(updates/verified-builds.txt)을 읽는다. 빈 줄과 '#' 주석은 건너뛴다.
    /// 각 줄은 <see cref="FormatEntry"/>와 같은 형식이다.
    /// </summary>
    public static IReadOnlyList<KnownHwpBuild> ParseSource(string text) =>
        ParseEntries(string.Join(";", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))));

    public static IReadOnlyList<KnownHwpBuild> ParseEntries(string builds)
    {
        var result = new List<KnownHwpBuild>();
        if (string.IsNullOrWhiteSpace(builds)) return result;
        foreach (string entry in builds.Split(';'))
        {
            string[] parts = entry.Split('|');
            if (parts.Length != 5) throw new FormatException($"검증 목록 항목 형식이 잘못됐습니다: {entry}");
            string sha = parts[0].Trim().ToUpperInvariant();
            if (!SaveHookSettings.IsSha256Hex(sha)) throw new FormatException($"검증 목록의 SHA-256이 잘못됐습니다: {parts[0]}");
            if (!Guid.TryParse(parts[1].Trim(), out Guid mvid)) throw new FormatException($"검증 목록의 MVID가 잘못됐습니다: {parts[1]}");
            string tokenText = parts[2].Trim();
            if (!tokenText.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                !uint.TryParse(tokenText.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint token) ||
                token >> 24 != 0x06 || (token & 0xFFFFFF) == 0)
                throw new FormatException($"검증 목록의 메서드 토큰이 잘못됐습니다: {parts[2]}");
            string product = parts[3].Trim();
            string version = parts[4].Trim();
            if (product.Length == 0 || product.Length > 64 || version.Length == 0 || version.Length > 32 ||
                product.Any(char.IsControl) || version.Any(char.IsControl))
                throw new FormatException($"검증 목록의 제품 이름이나 버전이 잘못됐습니다: {entry}");
            if (result.Any(build => build.Sha256 == sha)) throw new FormatException($"검증 목록에 같은 빌드가 두 번 있습니다: {sha}");
            result.Add(new KnownHwpBuild(sha, product, version, mvid, unchecked((int)token)));
            if (result.Count > MaxEntries) throw new FormatException("검증 목록 항목이 너무 많습니다.");
        }
        return result;
    }

    /// <summary>JSON의 서명과 형식을 확인한다. 만료됐으면 <see cref="ManifestExpiredException"/>.</summary>
    public static BuildCatalog Verify(string json, string publicKeyBase64, DateTimeOffset? now = null)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxCatalogBytes) throw new FormatException("검증 목록이 너무 큽니다.");
        Dictionary<string, string> fields = UpdateManifestVerifier.FlatJson.Parse(json);
        string Field(string name, bool allowEmpty = false) =>
            fields.TryGetValue(name, out string? value) && (allowEmpty || !string.IsNullOrWhiteSpace(value))
                ? value.Trim() : throw new FormatException($"검증 목록에 {name} 항목이 없습니다.");

        if (Field("format") != Format) throw new FormatException("지원하지 않는 검증 목록 형식입니다.");
        string issuedText = Field("issued_at");
        string expiresText = Field("expires_at");
        string builds = Field("builds", allowEmpty: true);
        byte[] signature;
        try { signature = Convert.FromBase64String(Field("signature")); }
        catch (FormatException) { throw new FormatException("검증 목록 서명 형식이 잘못됐습니다."); }

        if (!UpdateManifestVerifier.VerifySignature(CanonicalPayload(issuedText, expiresText, builds), signature, publicKeyBase64))
            throw new CryptographicException("검증 목록 서명 확인에 실패했습니다.");

        // 서명이 맞아도 값 자체를 검사한다(서명 키 유출 시 피해를 줄이는 이중 확인).
        DateTimeOffset issuedAt = ParseTime(issuedText, "issued_at");
        DateTimeOffset expiresAt = ParseTime(expiresText, "expires_at");
        if (expiresAt <= issuedAt) throw new FormatException("검증 목록의 만료 시각이 발급 시각보다 앞섭니다.");
        if (expiresAt <= (now ?? DateTimeOffset.UtcNow)) throw new ManifestExpiredException("검증 목록이 만료됐습니다.");
        return new BuildCatalog(issuedAt, expiresAt, ParseEntries(builds)) { SignedJson = json };
    }

    private static DateTimeOffset ParseTime(string text, string name) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset value)
            ? value : throw new FormatException($"검증 목록의 {name} 값이 잘못됐습니다.");

    /// <summary>
    /// 캐시에 저장된 목록을 다시 검증해 빌드 목록을 돌려준다. 없거나 만료·변조됐으면 빈 목록(내장 목록만 사용).
    /// 실행 계획을 만들 때마다 부르므로 네트워크는 쓰지 않는다.
    /// </summary>
    public static IReadOnlyList<KnownHwpBuild> LoadCachedBuilds(string? settingsDirectory = null, DateTimeOffset? now = null) =>
        LoadCached(settingsDirectory, now)?.Builds ?? [];

    public static BuildCatalog? LoadCached(string? settingsDirectory = null, DateTimeOffset? now = null,
        string? publicKeyBase64 = null)
    {
        try
        {
            string? json = ReadCatalogText(GetCachePath(settingsDirectory));
            if (json is null) return null;
            return Verify(json, publicKeyBase64 ?? UpdateInstaller.PublicKeyBase64, now);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                                      or FormatException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// 받은 목록을 검증하고, 캐시보다 새로 발급된 것만 저장한다(예전 목록으로 되돌리는 공격 방지).
    /// 저장했으면 true, 캐시가 같거나 더 새로우면 false.
    /// </summary>
    public static bool Store(string json, string? settingsDirectory = null, DateTimeOffset? now = null,
        string? publicKeyBase64 = null)
    {
        string key = publicKeyBase64 ?? UpdateInstaller.PublicKeyBase64;
        BuildCatalog incoming = Verify(json, key, now);
        return SaveHookSettings.WithSettingsLock(settingsDirectory, () =>
        {
            BuildCatalog? cached = LoadCachedIgnoringExpiry(settingsDirectory, key);
            if (cached is not null && incoming.IssuedAt <= cached.IssuedAt) return false;
            SaveHookSettings.WriteSettingAtomic(GetCachePath(settingsDirectory), json, settingsDirectory);
            return true;
        });
    }

    /// <summary>롤백 판정용. 만료된 캐시라도 발급 시각은 비교한다.</summary>
    private static BuildCatalog? LoadCachedIgnoringExpiry(string? settingsDirectory, string key)
    {
        try
        {
            string? json = ReadCatalogText(GetCachePath(settingsDirectory));
            if (json is null) return null;
            return Verify(json, key, DateTimeOffset.MinValue);
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// 캐시된 카탈로그 JSON을 삭제 공유(<see cref="FileShare.Delete"/>)로 읽는다.
    /// 백그라운드 갱신(<see cref="Store"/>)이 <see cref="SaveHookSettings.WriteSettingAtomic"/>으로 파일을 교체하는 동안
    /// 공유 위반으로 읽기가 실패하거나 교체가 막히지 않게 한다.
    /// </summary>
    private static string? ReadCatalogText(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using FileStream stream = SaveHookSettings.OpenSettingForRead(path);
                if (stream.Length > MaxCatalogBytes) return null;
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                return reader.ReadToEnd();
            }
            catch (FileNotFoundException) when (attempt < 8 && SaveHookSettings.IsSettingReplacementInProgress(path))
            {
                Thread.Sleep(25 * (attempt + 1));
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (IOException) when (attempt < 8)
            {
                Thread.Sleep(40 * (attempt + 1));
            }
            catch (UnauthorizedAccessException) when (attempt < 8)
            {
                // ReplaceFileW 교체 순간(STATUS_DELETE_PENDING)의 일시적 ACCESS_DENIED를 흡수한다.
                Thread.Sleep(40 * (attempt + 1));
            }
        }
    }

    /// <summary>
    /// 온라인 목록을 내려받아 검증하고 새 것이면 캐시에 저장한다. 서명 키가 없는 빌드면 아무것도 하지 않는다.
    /// 바뀌었으면 true. 네트워크·서명 오류는 예외로 알린다(호출자가 조용히 무시할지 정한다).
    /// </summary>
    public static bool Refresh(string? settingsDirectory = null, CancellationToken cancellationToken = default)
    {
        if (!UpdateInstaller.IsConfigured) return false;
        byte[] body = UpdateInstaller.DownloadSmall(Url, MaxCatalogBytes, cancellationToken);
        return Store(Encoding.UTF8.GetString(body), settingsDirectory);
    }

    /// <summary>개인키로 목록에 서명한 JSON을 만든다(릴리스 도구 전용).</summary>
    public static string Sign(IReadOnlyList<KnownHwpBuild> builds, ECDsa key, DateTimeOffset issuedAt, int expiresInDays)
    {
        if (expiresInDays <= 0) throw new FormatException("expires-in-days must be positive.");
        if (builds.Count > MaxEntries) throw new FormatException("검증 목록 항목이 너무 많습니다.");
        string issued = issuedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string expires = issuedAt.ToUniversalTime().AddDays(expiresInDays).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string entries = FormatEntries(builds);
        // 서명 전에 같은 파서로 다시 읽어 잘못된 항목이 배포되지 않게 한다.
        _ = ParseEntries(entries);
        string signature = Convert.ToBase64String(key.SignData(CanonicalPayload(issued, expires, entries), HashAlgorithmName.SHA256));
        string json = "{\n" +
                      $"  \"format\": \"{Format}\",\n" +
                      $"  \"issued_at\": \"{issued}\",\n" +
                      $"  \"expires_at\": \"{expires}\",\n" +
                      $"  \"builds\": \"{EscapeJson(entries)}\",\n" +
                      $"  \"signature\": \"{signature}\"\n" +
                      "}\n";
        if (Encoding.UTF8.GetByteCount(json) > MaxCatalogBytes) throw new FormatException("서명한 검증 목록이 크기 제한을 넘습니다.");
        return json;
    }

    private static string EscapeJson(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c == '"' || c == '\\') text.Append('\\').Append(c);
            else if (c < ' ') text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else text.Append(c);
        }
        return text.ToString();
    }
}
