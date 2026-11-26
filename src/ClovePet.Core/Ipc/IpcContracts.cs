using System.Text.Json;
using System.Text.Json.Serialization;
using ClovePet.Core.Geometry;

namespace ClovePet.Core.Ipc;

public static class IpcProtocolConstants
{
    public const string DefaultPipeName = "ClovePet.IPC";

    public static JsonSerializerOptions SerializerOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };
}

public enum IpcCommandKind
{
    Wake = 0,
    SkillTrigger = 1
}

/// <summary>
/// Reserved IPC contract for invoking a file or desktop Skill from Windows context menus
/// or external triggers with target file paths and cursor coordinates.
/// </summary>
public sealed record SkillTriggerPayload(
    string SkillId,
    IReadOnlyList<string> FilePaths,
    IntPoint? TriggerScreenPos = null);

public sealed record IpcMessage(
    IpcCommandKind Command,
    SkillTriggerPayload? SkillTrigger = null)
{
    public static IpcMessage CreateWake() => new(IpcCommandKind.Wake);

    public static IpcMessage CreateSkillTrigger(SkillTriggerPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return new(IpcCommandKind.SkillTrigger, payload);
    }
}
