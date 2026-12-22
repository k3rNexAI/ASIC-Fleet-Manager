using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace AsicFleetManager.Core.Services;

public sealed record BraiinsFirmwareRelease(string Version);
public sealed record BraiinsFirmwareArtifact(string Version, string FileName, string Platform, Uri DownloadUri)
{
    public string Description => $"BOS {Version} · {Platform} · {FileName}" +
        (Platform == "am2-s17" ? " · LEGACY (Amlogic / AM2-S17)" : "");
}

/// <summary>Read-only catalog and verifier for official Braiins feed system-upgrade archives.</summary>
public sealed class BraiinsFirmwareFeedClient
{
    public static readonly Uri FeedRoot = new("https://feeds.braiins-os.com/");
    private const string PublicKeyFingerprint = "210C54F2DED0F605F54A0A8F51B09A57616D9548";
    private const long MaximumArtifactSize = 100L * 1024 * 1024;
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly Regex ReleasePattern = new(@"^\d{2}\.\d{2}(?:\.\d+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex LinkPattern = new("href=\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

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
            // Only feed archives explicitly marked as SSH builds and mapped to a confirmed REST platform are candidates.
            var platform = GetPlatformFromArchiveFileName(file);
            if (platform is null) continue;
            result.Add(new(version, file, platform, new Uri(releaseUri, file)));
        }
        return result.OrderBy(item => item.Platform, StringComparer.Ordinal).ToArray();
    }

    public static string? GetPlatformFromArchiveFileName(string file)
    {
        if (!file.Contains("_ssh_", StringComparison.OrdinalIgnoreCase)) return null;
        if (file.Contains("am2-s17", StringComparison.OrdinalIgnoreCase)) return "am2-s17";
        if (file.Contains("zynq-bm3-am2", StringComparison.OrdinalIgnoreCase)) return "zynq-bm3-am2";
        if (file.Contains("cvitek-bm1-am2", StringComparison.OrdinalIgnoreCase)) return "cvitek-bm1-am2";
        return null;
    }

    public async Task<byte[]> DownloadAndVerifyAsync(BraiinsFirmwareArtifact artifact, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (artifact.DownloadUri.Scheme != Uri.UriSchemeHttps || artifact.DownloadUri.Host != FeedRoot.Host)
            throw new InvalidOperationException("Firmware URL is outside the official HTTPS feed.");
        var bytes = await DownloadBoundedAsync(artifact.DownloadUri, progress, cancellationToken);
        var checksumText = await Http.GetStringAsync(new Uri(artifact.DownloadUri + ".checksum"), cancellationToken);
        var checksumMatch = Regex.Match(checksumText, @"^\s*([a-fA-F0-9]{64})\s+(.+?)\s*$", RegexOptions.CultureInvariant);
        if (!checksumMatch.Success || !string.Equals(Path.GetFileName(checksumMatch.Groups[2].Value), artifact.FileName, StringComparison.Ordinal))
            throw new InvalidDataException("Official checksum sidecar is malformed or names a different archive.");
        var actualHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actualHash), Encoding.ASCII.GetBytes(checksumMatch.Groups[1].Value.ToLowerInvariant())))
            throw new InvalidDataException("SHA-256 does not match the official Braiins checksum.");

        var signature = await Http.GetByteArrayAsync(new Uri(artifact.DownloadUri + ".asc"), cancellationToken);
        var key = await Http.GetByteArrayAsync(new Uri(FeedRoot, "braiins-os.gpg.pub"), cancellationToken);
        if (!VerifyPinnedSignature(bytes, signature, key))
            throw new InvalidDataException("Detached signature verification failed or was not made by the pinned Braiins release key.");
        return bytes;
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
