namespace Pictomancy;

public enum UIMask
{
    /// <summary>Choose the best available masking. Currently no swapchain-alpha mask; use NativeOverlay to draw behind the game UI.</summary>
    Default,
    /// <summary>No UI masking. Pictomancy renders over the game's UI.</summary>
    None,
    /// <summary>
    /// Mask pixels where the game's backbuffer alpha indicates UI. Pictomancy renders "behind" the UI.
    /// Automatically disabled if using AutoDraw.NativeOverlay.
    /// After FFXIV 7.56 the swapchain is typically opaque, so this mode usually hides the overlay; prefer Default or NativeOverlay.
    /// </summary>
    BackbufferAlpha,
}
