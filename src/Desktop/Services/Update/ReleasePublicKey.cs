namespace NeveMedia.Desktop.Services.Update;

internal static class ReleasePublicKey
{
    // Owner supplies the release P-256 PUBLIC key (SPKI PEM) here before publishing.
    // Deliberately fail closed until configured; never generate/commit a release private key.
    internal const string Pem = "";
}
