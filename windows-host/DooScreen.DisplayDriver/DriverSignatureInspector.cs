using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;

namespace DooScreen.DisplayDriver;

public sealed record SignatureInspectionResult(
    bool FileExists,
    bool HasSignature,
    bool ChainValid,
    bool IsMicrosoftHardwareSigned,
    string Subject,
    string Issuer,
    string Summary);

/// <summary>
/// Inspects real X.509 Authenticode signatures on driver catalogs/binaries (cached by path).
/// Never claims a driver is Microsoft-signed unless the certificate chain genuinely verifies to Microsoft.
/// </summary>
public static class DriverSignatureInspector
{
    private static readonly ConcurrentDictionary<string, SignatureInspectionResult> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static SignatureInspectionResult InspectFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new(false, false, false, false, string.Empty, string.Empty, "Catalog/binary not found.");

        return Cache.GetOrAdd(path, static p =>
        {
            try
            {
#pragma warning disable SYSLIB0057
                using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(p));
#pragma warning restore SYSLIB0057
                using var chain = new X509Chain();
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                bool valid = chain.Build(cert);

                string issuer = cert.Issuer;
                string subject = cert.Subject;
                bool isMsRoot = chain.ChainElements.Any(e =>
                    e.Certificate.Subject.Contains("Microsoft Windows Hardware Compatibility", StringComparison.OrdinalIgnoreCase) ||
                    e.Certificate.Subject.Contains("Microsoft Code Signing PCA", StringComparison.OrdinalIgnoreCase));

                string summary = !valid
                    ? $"Untrusted/unverified signature ({subject})"
                    : isMsRoot
                        ? $"Verified Microsoft-rooted signature ({subject})"
                        : $"Trusted Authenticode signature — NOT Microsoft WHCP root ({issuer})";

                return new(true, true, valid, valid && isMsRoot, subject, issuer, summary);
            }
            catch (Exception ex)
            {
                return new(true, false, false, false, string.Empty, string.Empty, $"No valid Authenticode signature: {ex.Message}");
            }
        });
    }
}
