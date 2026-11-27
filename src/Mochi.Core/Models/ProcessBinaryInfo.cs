namespace Mochi.Core.Models;

public enum SignatureVerificationStatus
{
    Unknown,
    Verified,
    InvalidOrUntrusted,
    Unsigned,
    Unavailable
}

public sealed record ProcessBinaryInfo(
    string ExecutablePath,
    string CompanyName,
    string FileDescription,
    string FileVersion,
    SignatureVerificationStatus VerificationStatus,
    string SignerPublisher)
{
    public bool IsSigned => VerificationStatus == SignatureVerificationStatus.Verified;

    public string DisplayStatus => VerificationStatus switch
    {
        SignatureVerificationStatus.Verified when !string.IsNullOrWhiteSpace(SignerPublisher)
            => $"Verified · {SignerPublisher}",
        SignatureVerificationStatus.Verified => "Verified Signature",
        SignatureVerificationStatus.InvalidOrUntrusted => "Signed (Untrusted / Invalid)",
        SignatureVerificationStatus.Unsigned => "Unsigned Binary",
        SignatureVerificationStatus.Unavailable => "Protected / Unavailable",
        _ => "Checking..."
    };
}

