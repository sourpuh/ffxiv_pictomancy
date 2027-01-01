namespace Pictomancy;

public enum UIMask
{
    /// <summary>Choose best possible masking solution.</summary>
    Default,
    /// <summary>No UI masking. Pictomancy renders over the game's UI.</summary>
    None,
    /// <summary>
    /// Mask pixels where the game's backbuffer alpha indicates UI. Pictomancy renders "behind" the UI.
    /// When using this setting, Pictomancy destructively clears the backbuffer alpha before the game draws its UI.
    /// There are no known negative side effects of doing this.
    /// </summary>
    BackbufferAlpha,
}
