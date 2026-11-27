namespace ClovePet.Core.Domain;

/// <summary>
/// Persisted user-configurable application settings.
/// </summary>
public sealed record AppSettings(
    AutonomyMode AutonomyMode = AutonomyMode.Free,
    int PixelScale = 1)
{
    public const int MinPixelScale = 1;
    public const int MaxPixelScale = 4;

    public static AppSettings Default { get; } = new();

    public static int ClampPixelScale(int pixelScale) =>
        Math.Clamp(pixelScale, MinPixelScale, MaxPixelScale);
}
