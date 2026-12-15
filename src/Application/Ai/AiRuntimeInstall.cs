namespace NeveMedia.Application.Ai;

/// <summary>Outcome of setting up the optional AI runtime (Python venv + packages). The message is always user-facing Vietnamese text.</summary>
public sealed record AiRuntimeInstallResult(bool Succeeded, string Message);

/// <summary>
/// Creates or repairs the AI runtime that <c>workers\ai\Install-AiRuntime.ps1</c> used to create by hand. Runs only when the user presses
/// the button in Settings > Model &amp; Tài nguyên; the app never installs anything at start-up.
/// </summary>
public interface IAiRuntimeInstaller
{
    /// <param name="progress">Short status lines such as "[3/4] Đang cài gói Python…".</param>
    Task<AiRuntimeInstallResult> InstallAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);
}
