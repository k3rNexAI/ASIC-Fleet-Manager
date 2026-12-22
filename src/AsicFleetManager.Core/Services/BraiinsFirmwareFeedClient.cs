using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace AsicFleetManager.Core.Services;

public sealed record BraiinsFirmwareRelease(string Version);

public enum BraiinsFirmwareVerificationMode
{
    PinnedGpgSignature,
    OfficialChecksumOnly
}

public sealed record BraiinsFirmwareArtifact(
    string Version,
    string FileName,
    string Platform,
    Uri DownloadUri,
    BraiinsFirmwareVerificationMode VerificationMode)
{
    public string VerificationDescription => VerificationMode switch
    {
        BraiinsFirmwareVerificationMode.PinnedGpgSignature => "SHA-256 + pinned Braiins GPG signature",
        _ => "SHA-256 only · no detached GPG signature"
    };

    public string Description => $"BOS {Version} · {Platform} · {FileName} · {VerificationDescription}";
}

/// <summary>Read-only catalog and verifier for official Braiins feed system-upgrade archives.</summary>
public sealed class BraiinsFirmwareFeedClient
{
    public static readonly Uri FeedRoot = new("https://feeds.braiins-os.com/");
    private const string PublicKeyFingerprint = "210C54F2DED0F605F54A0A8F51B09A57616D9548";
    private const long MaximumArtifactSize = 100L * 1024 * 1024;
    private const string Am3Aml = "am3-aml";
    private const string Am3Bbb = "am3-bbb";
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly Regex ReleasePattern = new(@"^\d{2}\.\d{2}(?:\.\d+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex LinkPattern = new("href=\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PlatformTarPattern = new(
        @"^(?<sd>sd-)?firmware_\d{4}-\d{2}-\d{2}-\d+-[a-fA-F0-9]{8}-(?<version>\d{2}\.\d{2}(?:\.\d+)?)-plus_(?<arch>aarch64_armv8-a|omap)\.tar$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<IReadOnlyList<BraiinsFirmwareRelease>> GetReleasesAsync(CancellationToken cancellationToken)
    {
        var html = await Http.GetStringAsync(FeedRoot, cancellationToken);
        return LinkPattern.Matches(html).Select(match => Uri.UnescapeDataString(match.Groups[1].Value.TrimEnd('/')))
            .Where(name => ReleasePattern.IsMatch(name)).Distinct(StringComparer.Ordinal)
            .Select(name => new BraiinsFirmwareRelease(name))
            .OrderByDescending(item => Version.TryParse(item.Version, out var version) ? version : new Version(0, 0))
            .ToArray();
    }

    public async Task<IReadOnlyList<BraiinsFirmwareArtifact>> GetSystemUpgradeArchivesAsync(string version, CancellationToken cancellationToken)
    {
        if (!ReleasePattern.IsMatch(version)) throw new ArgumentException("Invalid feed release.", nameof(version));

        var releaseUri = new Uri(FeedRoot, version + "/");
        var html = await Http.GetStringAsync(releaseUri, cancellationToken);
        var result = new List<BraiinsFirmwareArtifact>();
        foreach (Match match in LinkPattern.Matches(html))
        {
            var file = Uri.UnescapeDataString(match.Groups[1].Value);
            if (!file.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".asc.tar.gz", StringComparison.OrdinalIgnoreCase) ||
                file.Contains("/", StringComparison.Ordinal)) continue;
            // Keep the existing signed SSH/upgrader path for Zynq and Cvitek only.
            var platform = GetPlatformFromArchiveFileName(file);
            if (platform is null) continue;
            result.Add(new(version, file, platform, new Uri(releaseUri, file), BraiinsFirmwareVerificationMode.PinnedGpgSignature));
        }

        result.AddRange(await GetAmlSystemUpgradeArchivesAsync(version, cancellationToken));
        result.AddRange(await GetBbbNandSystemUpgradeArchivesAsync(version, cancellationToken));
        return result.OrderBy(item => item.Platform, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Return only signed release-root SSH packages whose filename identifies a supported legacy platform.</summary>
    public static string? GetPlatformFromArchiveFileName(string file)
    {
        if (!file.Contains("_ssh_", StringComparison.OrdinalIgnoreCase)) return null;
        if (file.Contains("zynq-bm3-am2", StringComparison.OrdinalIgnoreCase)) return "zynq-bm3-am2";
        if (file.Contains("cvitek-bm1-am2", StringComparison.OrdinalIgnoreCase)) return "cvitek-bm1-am2";
        return null;
    }

    /// <summary>
    /// Maps only an indexed platform-feed entry for the selected BOS version. BBB's NAND archive is
    /// intentionally not listed by name: Braiins lists its matching SD archive, and the known NAND
    /// artifact is the same build name without the leading "sd-". The derived archive is exposed
    /// only after its own official checksum sidecar is retrieved and validated.
    /// </summary>
    public static string? GetPlatformSystemUpgradeFileName(string directory, string indexedFile, string version)
    {
        if (!ReleasePattern.IsMatch(version) || indexedFile.Contains('/', StringComparison.Ordinal) ||
            indexedFile.Contains('\\', StringComparison.Ordinal)) return null;
        var match = PlatformTarPattern.Match(indexedFile);
        if (!match.Success || !string.Equals(match.Groups["version"].Value, version, StringComparison.Ordinal)) return null;

        var sdPrefix = match.Groups["sd"].Value;
        var architecture = match.Groups["arch"].Value;
        if (string.Equals(directory, Am3Aml, StringComparison.Ordinal) && sdPrefix.Length == 0 &&
            string.Equals(architecture, "aarch64_armv8-a", StringComparison.Ordinal))
            return indexedFile;

        if (string.Equals(directory, Am3Bbb, StringComparison.Ordinal) && sdPrefix == "sd-" &&
            string.Equals(architecture, "omap", StringComparison.Ordinal))
            return indexedFile[3..]; // Strip only "sd-"; the exact derived archive is separately checksum-checked.

        return null;
    }

    public async Task<byte[]> DownloadAndVerifyAsync(
        BraiinsFirmwareArtifact artifact,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        if (artifact.DownloadUri.Scheme != Uri.UriSchemeHttps || artifact.DownloadUri.Host != FeedRoot.Host ||
            !string.Equals(Path.GetFileName(artifact.FileName), artifact.FileName, StringComparison.Ordinal) ||
            !string.Equals(Uri.UnescapeDataString(Path.GetFileName(artifact.DownloadUri.AbsolutePath)), artifact.FileName, StringComparison.Ordinal))
            throw new InvalidOperationException("Firmware URL is outside the official HTTPS feed or has an invalid file name.");

        ValidateArtifactSource(artifact);
        var bytes = await DownloadBoundedAsync(artifact.DownloadUri, progress, cancellationToken);
        var checksumText = await Http.GetStringAsync(new Uri(artifact.DownloadUri + ".checksum"), cancellationToken);
        if (!TryReadChecksum(checksumText, artifact.FileName, out var expectedHash))
            throw new InvalidDataException("Official checksum sidecar is malformed or names a different archive.");
        var actualHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actualHash), Encoding.ASCII.GetBytes(expectedHash)))
            throw new InvalidDataException("SHA-256 does not match the official Braiins checksum.");

        if (artifact.VerificationMode == BraiinsFirmwareVerificationMode.PinnedGpgSignature)
        {
            var signature = await Http.GetByteArrayAsync(new Uri(artifact.DownloadUri + ".asc"), cancellationToken);
            var key = await Http.GetByteArrayAsync(new Uri(FeedRoot, "braiins-os.gpg.pub"), cancellationToken);
            if (!VerifyPinnedSignature(bytes, signature, key))
                throw new InvalidDataException("Detached signature verification failed or was not made by the pinned Braiins release key.");
        }
        else
        {
            // These official platform feeds publish a checksum sidecar but no detached signature.
            // Never treat a checksum-only artifact as publisher-signed; validate its NAND target too.
            ValidateNandSystemUpgradeBundle(bytes, artifact.Platform);
        }

        return bytes;
    }

    /// <summary>Strictly validates the embedded target of the unsigned AM3 NAND system-upgrade tar.</summary>
    public static void ValidateNandSystemUpgradeBundle(byte[] bytes, string platform)
    {
        var board = platform switch
        {
            Am3Aml => Am3Aml,
            Am3Bbb => Am3Bbb,
            _ => throw new InvalidDataException("Checksum-only bundles are permitted only for AM3-AML and AM3-BBB.")
        };
        var root = $"sysupgrade-{board}/";
        string? mode = null;
        string? control = null;
        string? command = null;
        var hasRootFs = false;

        using var input = new MemoryStream(bytes, writable: false);
        using var reader = new TarReader(input);
        TarEntry? entry;
        while ((entry = reader.GetNextEntry()) is not null)
        {
            var name = entry.Name.Replace('\\', '/');
            if (entry.EntryType != TarEntryType.RegularFile || !name.StartsWith(root, StringComparison.Ordinal)) continue;
            var relativeName = name[root.Length..];
            if (relativeName == "MODE") mode = ReadSmallTarText(entry);
            else if (relativeName == "CONTROL") control = ReadSmallTarText(entry);
            else if (relativeName == "COMMAND") command = ReadSmallTarText(entry);
            else if (relativeName == "rootfs.img") hasRootFs = true;
        }

        if (!string.Equals(mode, "nand", StringComparison.Ordinal))
            throw new InvalidDataException($"The {platform} archive is not a NAND system-upgrade bundle (MODE must be nand).");
        if (control is null || !control.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Any(line => string.Equals(line.Trim(), $"BOARD={board}", StringComparison.Ordinal)))
            throw new InvalidDataException($"The archive CONTROL board does not match {board}.");
        if (string.IsNullOrWhiteSpace(command) || !command.Contains("UPGRADE_FW_VERSION=", StringComparison.Ordinal) || !hasRootFs)
            throw new InvalidDataException("The archive is missing required system-upgrade command metadata or rootfs.img.");
    }

    private async Task<IReadOnlyList<BraiinsFirmwareArtifact>> GetAmlSystemUpgradeArchivesAsync(string version, CancellationToken ct)
    {
        var directory = Am3Aml;
        var feedUri = new Uri(FeedRoot, directory + "/");
        var html = await Http.GetStringAsync(feedUri, ct);
        var result = new List<BraiinsFirmwareArtifact>();
        foreach (Match match in LinkPattern.Matches(html))
        {
            var indexedFile = Uri.UnescapeDataString(match.Groups[1].Value);
            var file = GetPlatformSystemUpgradeFileName(directory, indexedFile, version);
            if (file is null) continue;
            var uri = new Uri(feedUri, file);
            if (!await HasValidChecksumSidecarAsync(uri, file, ct)) continue;
            result.Add(new(version, file, directory, uri, BraiinsFirmwareVerificationMode.OfficialChecksumOnly));
        }
        return result;
    }

    private async Task<IReadOnlyList<BraiinsFirmwareArtifact>> GetBbbNandSystemUpgradeArchivesAsync(string version, CancellationToken ct)
    {
        var directory = Am3Bbb;
        var feedUri = new Uri(FeedRoot, directory + "/");
        var html = await Http.GetStringAsync(feedUri, ct);
        var result = new List<BraiinsFirmwareArtifact>();
        foreach (Match match in LinkPattern.Matches(html))
        {
            var indexedFile = Uri.UnescapeDataString(match.Groups[1].Value);
            var file = GetPlatformSystemUpgradeFileName(directory, indexedFile, version);
            if (file is null) continue;
            var uri = new Uri(feedUri, file);
            if (!await HasValidChecksumSidecarAsync(uri, file, ct)) continue;
            result.Add(new(version, file, directory, uri, BraiinsFirmwareVerificationMode.OfficialChecksumOnly));
        }
        return result;
    }

    private static void ValidateArtifactSource(BraiinsFirmwareArtifact artifact)
    {
        if (artifact.VerificationMode == BraiinsFirmwareVerificationMode.PinnedGpgSignature)
        {
            if (artifact.Platform is not ("zynq-bm3-am2" or "cvitek-bm1-am2") ||
                GetPlatformFromArchiveFileName(artifact.FileName) != artifact.Platform ||
                !artifact.DownloadUri.AbsolutePath.StartsWith($"/{artifact.Version}/", StringComparison.Ordinal))
                throw new InvalidDataException("The signed archive does not match an enabled release-root platform.");
            return;
        }

        var pathParts = artifact.DownloadUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (pathParts.Length != 2 || pathParts[0] != artifact.Platform ||
            artifact.Platform is not (Am3Aml or Am3Bbb) ||
            !IsNandSystemUpgradeFileName(artifact.Platform, artifact.FileName, artifact.Version))
            throw new InvalidDataException("The checksum-only archive is not an allow-listed AM3 platform system-upgrade package.");
    }

    private static bool IsNandSystemUpgradeFileName(string platform, string file, string version)
    {
        var match = PlatformTarPattern.Match(file);
        if (!match.Success || match.Groups["sd"].Value.Length != 0 ||
            !string.Equals(match.Groups["version"].Value, version, StringComparison.Ordinal)) return false;
        return platform switch
        {
            Am3Aml => match.Groups["arch"].Value == "aarch64_armv8-a",
            Am3Bbb => match.Groups["arch"].Value == "omap",
            _ => false
        };
    }

    private static async Task<bool> HasValidChecksumSidecarAsync(Uri archiveUri, string fileName, CancellationToken ct)
    {
        try
        {
            var text = await Http.GetStringAsync(new Uri(archiveUri + ".checksum"), ct);
            return TryReadChecksum(text, fileName, out _);
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    private static bool TryReadChecksum(string text, string expectedFileName, out string hash)
    {
        hash = "";
        var match = Regex.Match(text, @"^\s*([a-fA-F0-9]{64})\s+(.+?)\s*$", RegexOptions.CultureInvariant);
        if (!match.Success || !string.Equals(Path.GetFileName(match.Groups[2].Value), expectedFileName, StringComparison.Ordinal))
            return false;
        hash = match.Groups[1].Value.ToLowerInvariant();
        return true;
    }

    private static string ReadSmallTarText(TarEntry entry)
    {
        if (entry.DataStream is null) return "";
        using var reader = new StreamReader(entry.DataStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var buffer = new char[1024];
        var output = new StringBuilder();
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > 16 * 1024) throw new InvalidDataException("Upgrade metadata member exceeds the 16 KiB limit.");
            output.Append(buffer, 0, read);
        }
        return output.ToString().Trim();
    }

    private static async Task<byte[]> DownloadBoundedAsync(Uri uri, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaximumArtifactSize)
            throw new InvalidDataException("Firmware archive exceeds the 100 MiB safety limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;
            total += read;
            if (total > MaximumArtifactSize) throw new InvalidDataException("Firmware archive exceeds the 100 MiB safety limit.");
            output.Write(buffer, 0, read);
            if (response.Content.Headers.ContentLength is long length && length > 0)
                progress?.Report(Math.Min(100, total * 100d / length));
        }
        return output.ToArray();
    }

    private static bool VerifyPinnedSignature(byte[] data, byte[] signatureBytes, byte[] keyBytes)
    {
        using var keyInput = PgpUtilities.GetDecoderStream(new MemoryStream(keyBytes));
        var keyBundle = new PgpPublicKeyRingBundle(keyInput);
        PgpPublicKey? signingKey = null;
        foreach (PgpPublicKeyRing ring in keyBundle.GetKeyRings())
            foreach (PgpPublicKey key in ring.GetPublicKeys())
                if (Convert.ToHexString(key.GetFingerprint()).Equals(PublicKeyFingerprint, StringComparison.OrdinalIgnoreCase))
                    signingKey = key;
        if (signingKey is null) return false;

        using var signatureInput = PgpUtilities.GetDecoderStream(new MemoryStream(signatureBytes));
        var factory = new PgpObjectFactory(signatureInput);
        var item = factory.NextPgpObject();
        if (item is PgpCompressedData compressed)
            item = new PgpObjectFactory(compressed.GetDataStream()).NextPgpObject();
        if (item is not PgpSignatureList signatures || signatures.Count == 0) return false;
        var signature = signatures[0];
        if (signature.KeyId != signingKey.KeyId || (signature.SignatureType != 0 && signature.SignatureType != 1)) return false;
        signature.InitVerify(signingKey);
        signature.Update(data, 0, data.Length);
        return signature.Verify();
    }
}
