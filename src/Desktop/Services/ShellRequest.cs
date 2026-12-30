using System.IO;
using System.Text.Json;

namespace NeveMedia.Desktop.Services;

/// <summary>One command from the Rust player (rust/nm-app/src/ipc.rs), carried by the single-instance pipe as "shellcmd".</summary>
internal sealed record ShellRequest(string Action, string? File = null, string? Tab = null, long? StartUs = null, long? EndUs = null, long DurationUs = 0)
{
    private static readonly HashSet<string> Actions =
        ["capture", "record", "live", "exit", "settings", "models", "recent", "batch", "editor", "subtitles", "export-subtitled", "opened"];
    private static readonly HashSet<string> Tabs = ["general", "hotkeys", "about", "trim", "compress", "live"];
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public bool NeedsFile => Action is "export-subtitled" or "opened";

    internal static ShellRequest Parse(string json)
    {
        ShellRequest? request;
        try { request = JsonSerializer.Deserialize<ShellRequest>(json, Options); }
        catch (JsonException error) { throw new InvalidDataException("Malformed shell command.", error); }
        if (request?.Action is null || !Actions.Contains(request.Action) || request.Tab is not null && !Tabs.Contains(request.Tab) ||
            request.NeedsFile && request.File is null || request.DurationUs < 0 ||
            request.StartUs.HasValue != request.EndUs.HasValue || request.StartUs < 0 || request.EndUs <= request.StartUs)
            throw new InvalidDataException("Unsupported shell command.");
        return request.File is null ? request : request with { File = SingleInstance.ValidateFilePath(request.File) };
    }
}
