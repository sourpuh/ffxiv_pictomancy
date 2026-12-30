namespace Pictomancy;

public enum AutoDraw
{
    /// <summary>Pictomancy renders to a texture but does not display it. Caller is responsible for using the texture.</summary>
    None = 0,
    /// <summary>Auto-display the result via ImGui's drawlist (composited the same frame, no display lag).</summary>
    ImGuiOverlay = 1,
}
