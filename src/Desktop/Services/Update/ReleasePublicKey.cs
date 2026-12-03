namespace NeveMedia.Desktop.Services.Update;

internal static class ReleasePublicKey
{
    // ECDSA P-256 release PUBLIC key (SPKI PEM). The matching private key is held by the project owner outside the repository
    // (packaging/Make-UpdateKey.ps1). Update manifests not signed by it are rejected.
    internal const string Pem = """
-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/RqICC4ijSCc0d/uPYZOlf/h8nXh
+JFdhtc6CofARtaiMjZHZyHM+GYZjgZBB+dvVnbQA/IrNpeEtn7ipPVxKQ==
-----END PUBLIC KEY-----
""";
}