namespace CanvasDesktop.Dictation;

/// <summary>Options controlling on-demand local transcription server bootstrapping.</summary>
public sealed record DictationBootOptions(
    bool AutoStart = false,
    string? LaunchCommand = null,
    string? WorkingDirectory = null,
    int BootTimeoutSeconds = DictationBootOptions.DefaultTimeoutSeconds)
{
    public const int DefaultTimeoutSeconds = 60;
    public const int MinimumTimeoutSeconds = 5;
    public const int MaximumTimeoutSeconds = 600;

    /// <summary>
    /// Indicates whether auto-boot is enabled and a launch command has been configured.
    /// </summary>
    public bool CanAutoStart => AutoStart && !string.IsNullOrWhiteSpace(LaunchCommand);

    /// <summary>
    /// The effective boot timeout clamped between <see cref="MinimumTimeoutSeconds"/> and <see cref="MaximumTimeoutSeconds"/>.
    /// </summary>
    public TimeSpan EffectiveTimeout =>
        TimeSpan.FromSeconds(Math.Clamp(
            BootTimeoutSeconds <= 0 ? DefaultTimeoutSeconds : BootTimeoutSeconds,
            MinimumTimeoutSeconds,
            MaximumTimeoutSeconds));
}
