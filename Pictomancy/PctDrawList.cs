using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Pictomancy.DXDraw;
using Pictomancy.ImGuiDraw;
using System.Drawing;
using System.Numerics;

namespace Pictomancy;
public class PctDrawList : IDisposable
{
    internal readonly ImDrawListPtr _drawList;
    internal readonly List<Vector3> _path;
    private readonly List<(Vector3 worldPos, uint color, string text, float scale)> _textFallback = new();
    private readonly List<(Vector3 worldPos, float radiusPixels, uint color, uint numSegments)> _dotFallback = new();
    internal readonly DXRenderer _renderer;
    internal readonly SceneDepth _sceneDepth;
    internal readonly SceneInfo _sceneInfo;
    internal readonly SceneNormal _sceneNormal;
    internal readonly AutoDraw _autodraw;
    internal readonly PctOverlayNode? _overlayNode;
    internal readonly ImGuiRenderer _fallbackRenderer;
    internal readonly bool isMyWindow;
    private PctTexture? _texture;
    internal bool Finalized => _texture != null;

    /// <summary>Default rendering params applied to any shape that doesn't pass an explicit override.</summary>
    public PctDxParams DefaultParams { get; }

    internal PctDrawList(ImDrawListPtr? drawlist, DXRenderer renderer, SceneDepth sceneDepth, SceneInfo sceneInfo, SceneNormal sceneNormal, AutoDraw autoDraw, UIMask mask, PctOverlayNode? overlayNode = null, PctDxParams? defaultParams = null)
    {
        DefaultParams = defaultParams ?? new PctDxParams();
        if (drawlist != null)
        {
            _drawList = (ImDrawListPtr)drawlist;
        }
        else
        {
            _drawList = ImGui.GetBackgroundDrawList();
            ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGuiHelpers.SetNextWindowPosRelativeMainViewport(Vector2.Zero);
            ImGui.SetNextWindowSize(ImGuiHelpers.MainViewport.Size);
            if (ImGui.Begin("PctWindow#" + PctService.PluginInterface.InternalName, ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing))
            {
                CImGui.igBringWindowToDisplayBack(CImGui.igGetCurrentWindow());
                _drawList = ImGui.GetWindowDrawList();
                isMyWindow = true;
            }
            ImGui.PopStyleVar();
        }
        _path = new();
        _renderer = renderer;
        _sceneDepth = sceneDepth;
        _sceneInfo = sceneInfo;
        _sceneNormal = sceneNormal;
        _autodraw = autoDraw;
        _overlayNode = overlayNode;
        _texture = null;
        _renderer.BeginFrame(mask);
        _sceneDepth.Update();
        _sceneInfo.Update();
        _sceneNormal.Update();
        _fallbackRenderer = new(_drawList);
    }

    public PctTexture DrawToTexture()
    {
        if (_texture == null)
        {
            var target = _renderer.EndFrame(_sceneDepth.SRV, _sceneDepth.UvScale, _sceneInfo.SRV, _sceneNormal.SRV);
            _texture = target.Texture;
        }
        return _texture.Value;
    }

    public void Dispose()
    {
        if (PctService.DrawList == this) PctService.DrawList = null;

        PctTexture texture = DrawToTexture();
        switch (_autodraw)
        {
            case AutoDraw.NativeOverlay:
                if (_overlayNode == null)
                {
                    goto case AutoDraw.ImGuiOverlay;
                }
                _overlayNode.IsVisible = true;
                _overlayNode.UpdateTexture(_renderer.RenderTarget?.ProcessedTexture, _renderer.RenderTarget?.ProcessedSRV);
                break;
            case AutoDraw.ImGuiOverlay:
                _drawList.AddImage(
                    texture.TextureId,
                    ImGuiHelpers.MainViewport.Pos,
                    ImGuiHelpers.MainViewport.Pos + texture.Size);
                goto default;
            default:
                _overlayNode?.IsVisible = false;
                break;
        }

        if (_autodraw is not AutoDraw.None)
        {
            foreach (var (worldPos, radiusPixels, color, numSegments) in _dotFallback)
            {
                if (!PctService.GameGui.WorldToScreen(worldPos, out var position2D))
                    continue;
                _drawList.AddCircleFilled(position2D, radiusPixels, color, (int)numSegments);
            }
            foreach (var (worldPos, color, text, scale) in _textFallback)
            {
                if (!PctService.GameGui.WorldToScreen(worldPos, out var position2D))
                    continue;
                ImGui.SetWindowFontScale(scale);
                var textPosition = position2D - (ImGui.CalcTextSize(text) / 2f);
                _drawList.AddText(textPosition, color, text);
                ImGui.SetWindowFontScale(1f);
            }
        }
        _dotFallback.Clear();
        _textFallback.Clear();

        if (isMyWindow)
            ImGui.End();
    }

    /// <summary>
    /// Add text to a position in world space using the current ImGui font.
    /// Drawn with the DirectX overlay so it is occluded, clipped, and UI-masked like other shapes.
    /// </summary>
    /// <param name="position">Position in world space</param>
    /// <param name="color">Text color</param>
    /// <param name="text">Text to draw</param>
    /// <param name="scale">Scale relative to the current ImGui font size.</param>
    /// <param name="p">Optional occlusion/fade override; defaults to <see cref="DefaultParams"/>.</param>
    public void AddText(Vector3 position, uint color, string text, float scale = 1, PctDxParams? p = null)
    {
        if (!_renderer.DrawWorldText(position, color, text, scale, p ?? DefaultParams))
            _textFallback.Add((position, color, text, scale));
    }

    /// <summary>
    /// Add a screen-space dot at a position in world space.
    /// Drawn with the DirectX overlay so it is occluded, clipped, and UI-masked like other shapes.
    /// </summary>
    /// <param name="position">Position in world space</param>
    /// <param name="radiusPixels">Dot radius in pixels</param>
    /// <param name="color">Dot color</param>
    /// <param name="numSegments">Unused; kept for API compatibility.</param>
    /// <param name="p">Optional occlusion/fade override; defaults to <see cref="DefaultParams"/>.</param>
    public void AddDot(Vector3 position, float radiusPixels, uint color, uint numSegments = 0, PctDxParams? p = null)
    {
        if (!_renderer.DrawDot(position, radiusPixels, color, p ?? DefaultParams))
            _dotFallback.Add((position, radiusPixels, color, numSegments));
    }

    /// <summary>
    /// Add a screen-space rectangle that excludes pictomancy shapes from being drawn inside it.
    /// Coordinates are in pixels relative to the main viewport (same convention as ImGui).
    /// </summary>
    public void AddClipZone(Rectangle rectangle)
    {
        _renderer.AddClipZone(new(rectangle.Left, rectangle.Top), new(rectangle.Right, rectangle.Bottom));
    }

    /// <summary>
    /// Add a screen-space rectangle that excludes pictomancy shapes from being drawn inside it.
    /// Coordinates are in pixels relative to the main viewport (same convention as ImGui).
    /// </summary>
    public void AddClipZone(Vector2 min, Vector2 max)
    {
        _renderer.AddClipZone(min, max);
    }

    public void PathLineTo(Vector3 point)
    {
        _path.Add(point);
    }

    public void PathArcTo(Vector3 point, float radius, float startAngle, float stopAngle, uint numSegments = 0)
    {
        float totalAngle = stopAngle - startAngle;
        if (numSegments == 0) numSegments = (uint)(MathF.Abs(totalAngle) * 16);

        float angleStep = totalAngle / numSegments;

        for (int step = 0; step <= numSegments; step++)
        {
            float angle = MathF.PI / 2 + startAngle + step * angleStep;
            Vector3 offset = new(MathF.Cos(angle), 0, MathF.Sin(angle));
            _path.Add(point + radius * offset);
        }
    }

    public void PathStroke(uint color, PctStrokeFlags flags = default, float thickness = 2f, PctDxParams? p = null)
    {
        bool closed = (flags & PctStrokeFlags.Closed) > 0;
        if (closed && _path.Count >= 3 && _path[0].Equals(_path[_path.Count - 1]))
            _path.RemoveAt(_path.Count - 1);

        if (_renderer.StrokeDegraded)
        {
            _fallbackRenderer.DrawStroke(_path, thickness, color, closed);
        }
        else
        {
            _renderer.DrawStroke(_path, thickness, color, closed, p ?? DefaultParams);
        }
        _path.Clear();
    }

    /// <summary>
    /// Draw a filled triangle. <paramref name="aaMask"/>'s x/y/z components enable AA on the edge
    /// opposite vertex A/B/C respectively (1 = fwidth-based fade, 0 = hard cut). Default is no AA
    /// on any edge so triangles composed into a larger polygon don't show seams at the shared
    /// edges; pass <see cref="Vector3.One"/> for a single anti-aliased triangle.
    /// </summary>
    public void AddTriangleFilled(Vector3 a, Vector3 b, Vector3 c, uint color, PctDxParams? p = null, Vector3? aaMask = null)
    {
        AddTriangleFilled(a, b, c, color, color, color, p, aaMask);
    }

    public void AddTriangleFilled(Vector3 a, Vector3 b, Vector3 c, uint colorA, uint colorB, uint colorC, PctDxParams? p = null, Vector3? aaMask = null)
    {
        _renderer.DrawTriangle(a, b, c, colorA, colorB, colorC, aaMask ?? Vector3.Zero, p ?? DefaultParams);
    }

    public void AddLine(Vector3 start, Vector3 stop, float halfWidth, uint color, float thickness = 2, PctDxParams? p = null)
    {
        Vector3 direction = stop - start;
        Vector3 perpendicular = halfWidth * Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
        AddQuad(start - perpendicular, stop - perpendicular, stop + perpendicular, start + perpendicular, color, thickness, p);
    }

    public void AddLineFilled(Vector3 start, Vector3 stop, float halfWidth, uint color, uint? outerColor = null, PctDxParams? p = null)
    {
        Vector3 direction = stop - start;
        Vector3 perpendicular = halfWidth * Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
        AddQuadFilled(start - perpendicular, stop - perpendicular, stop + perpendicular, start + perpendicular, color, outerColor ?? color, outerColor ?? color, color, p);
    }

    public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, uint color, float thickness = 2, PctDxParams? p = null)
    {
        PathLineTo(a);
        PathLineTo(b);
        PathLineTo(c);
        PathLineTo(d);
        PathStroke(color, PctStrokeFlags.Closed, thickness, p);
    }

    public void AddQuadFilled(Vector3 a, Vector3 b, Vector3 c, Vector3 d, uint color, PctDxParams? p = null)
    {
        AddQuadFilled(a, b, c, d, color, color, color, color, p);
    }

    public void AddQuadFilled(Vector3 a, Vector3 b, Vector3 c, Vector3 d, uint colorA, uint colorB, uint colorC, uint colorD, PctDxParams? p = null)
    {
        // Quad ABCD split as tris ABC + ACD with shared diagonal AC. Each triangle's mask enables
        // AA on its two external edges and disables it on the diagonal so the join doesn't seam.
        // Mask axis x/y/z corresponds to the edge opposite vertex A/B/C of that triangle.
        //   tri(A,B,C): diagonal AC is opposite B -> mask.y = 0; other edges get AA.
        //   tri(A,C,D): diagonal AC is opposite D -> mask.z = 0; other edges get AA.
        AddTriangleFilled(a, b, c, colorA, colorB, colorC, p, new Vector3(1, 0, 1));
        AddTriangleFilled(a, c, d, colorA, colorC, colorD, p, new Vector3(1, 1, 0));
    }

    public void AddCircle(Vector3 origin, float radius, uint color, uint numSegments = 0, float thickness = 2, PctDxParams? p = null)
    {
        PathArcTo(origin, radius, 0, 2 * MathF.PI, numSegments);
        PathStroke(color, PctStrokeFlags.Closed, thickness, p);
    }

    public void AddCircleFilled(Vector3 origin, float radius, uint color, uint? outerColor = null, uint numSegments = 0, PctDxParams? p = null)
    {
        AddFanFilled(origin, 0, radius, 0, 2 * MathF.PI, color, outerColor, numSegments, p);
    }

    public void AddArc(Vector3 origin, float radius, float minAngle, float maxAngle, uint color, uint numSegments = 0, float thickness = 2, PctDxParams? p = null)
    {
        PathArcTo(origin, radius, minAngle, maxAngle, numSegments);
        PathStroke(color, PctStrokeFlags.None, thickness, p);
    }

    public void AddArcFilled(Vector3 origin, float radius, float minAngle, float maxAngle, uint color, uint? outerColor = null, uint numSegments = 0, PctDxParams? p = null)
    {
        AddFanFilled(origin, 0, radius, minAngle, maxAngle, color, outerColor, numSegments, p);
    }

    public void AddConeFilled(Vector3 origin, float radius, float rotation, float angle, uint color, uint? outerColor = null, uint numSegments = 0, PctDxParams? p = null)
    {
        var halfAngle = angle / 2;
        AddFanFilled(origin, 0, radius, rotation - halfAngle, rotation + halfAngle, color, outerColor, numSegments, p);
    }

    public void AddFan(Vector3 origin, float innerRadius, float outerRadius, float minAngle, float maxAngle, uint color, uint numSegments = 0, float thickness = 2, PctDxParams? p = null)
    {
        bool isCircle = maxAngle - minAngle >= 2 * MathF.PI - 0.000001;
        PathArcTo(origin, outerRadius, minAngle, maxAngle, numSegments);
        if (innerRadius > 0)
        {
            if (isCircle)
            {
                PathStroke(color, PctStrokeFlags.Closed, thickness, p);
            }
            PathArcTo(origin, innerRadius, maxAngle, minAngle, numSegments);
        }
        else if (!isCircle)
        {
            PathLineTo(origin);
        }
        PathStroke(color, PctStrokeFlags.Closed, thickness, p);
    }

    public void AddFanFilled(Vector3 origin, float innerRadius, float outerRadius, float minAngle, float maxAngle, uint color, uint? outerColor = null, uint numSegments = 0, PctDxParams? p = null)
    {
        _renderer.DrawFan(origin, innerRadius, outerRadius, minAngle, maxAngle, color, outerColor ?? color, numSegments, p ?? DefaultParams);
    }

    /// <summary>
    /// Draw a 3D sphere in world space with fresnel effect on the sphere and its contents.
    /// Occlusion, distance fade, and fresnel all come from <see cref="PctDxParams"/>.
    /// </summary>
    public void AddSphere(Vector3 origin, float radius, uint color, PctDxParams? p = null)
    {
        _renderer.DrawSphere(origin, radius, color, p ?? DefaultParams);
    }

    /// <inheritdoc cref="AddImage"/>
    public void AddImage(IDalamudTextureWrap textureWrap, Vector3 center, Vector3 right, Vector3 down, PctDxParams? p = null)
    {
        AddImage(textureWrap.Handle, center, right, down, p);
    }

    /// <inheritdoc cref="AddImage"/>
    public void AddImage(ImTextureID textureId, Vector3 center, Vector3 right, Vector3 down, PctDxParams? p = null)
    {
        AddImage((nint)textureId.Handle, center, right, down, p);
    }

    /// <summary>
    /// Draw a textured rectangle centered at <paramref name="center"/>. Corners are
    /// <c>center +/- right/2 +/- down/2</c>.
    /// U follows +right, V follows +down.
    /// When <see cref="PctDxParams.ProjectionHeight"/> &gt; 0 the rectangle becomes a decal that
    /// projects onto scene geometry within +/- ProjectionHeight/2 along the plane normal.
    /// </summary>
    /// <param name="right">Horizontal edge vector; length = image width.</param>
    /// <param name="down">Vertical edge vector; length = image height.</param>
    public void AddImage(nint nativePtr, Vector3 center, Vector3 right, Vector3 down, PctDxParams? p = null)
    {
        _renderer.DrawImage(nativePtr, center, right, down, p ?? DefaultParams);
    }

    /// <inheritdoc cref="AddSprite"/>
    public void AddSprite(IDalamudTextureWrap textureWrap, Vector3 worldPosition, Vector2 screenSize, Vector2 offset = default, PctDxParams? p = null)
    {
        AddSprite(textureWrap.Handle, worldPosition, screenSize, offset, p);
    }

    /// <inheritdoc cref="AddSprite"/>
    public void AddSprite(ImTextureID textureId, Vector3 worldPosition, Vector2 screenSize, Vector2 offset = default, PctDxParams? p = null)
    {
        AddSprite((nint)textureId.Handle, worldPosition, screenSize, offset, p);
    }

    /// <summary>
    /// Draw a screen-sized camera-facing textured quad with center anchored at <paramref name="worldPosition"/>
    /// </summary>
    /// <param name="screenSize">Size in screen pixels.</param>
    /// <param name="offset">Screen-pixel offset from the projected anchor (+Y down).</param>
    public void AddSprite(nint nativePtr, Vector3 worldPosition, Vector2 screenSize, Vector2 offset = default, PctDxParams? p = null)
    {
        _renderer.DrawSprite(nativePtr, worldPosition, screenSize, offset, p ?? DefaultParams);
    }

    /// <inheritdoc cref="AddBillboard"/>
    public void AddBillboard(IDalamudTextureWrap textureWrap, Vector3 worldPosition, Vector2 worldSize, PctDxParams? p = null)
    {
        AddBillboard(textureWrap.Handle, worldPosition, worldSize, p);
    }

    /// <inheritdoc cref="AddBillboard"/>
    public void AddBillboard(ImTextureID textureId, Vector3 worldPosition, Vector2 worldSize, PctDxParams? p = null)
    {
        AddBillboard((nint)textureId.Handle, worldPosition, worldSize, p);
    }

    /// <summary>
    /// Draw a world-sized camera-facing textured quad with center anchored at <paramref name="worldPosition"/>.
    /// Size is in world meters and grows/shrinks with distance.
    /// </summary>
    /// <param name="worldSize">Size in world meters.</param>
    public void AddBillboard(nint nativePtr, Vector3 worldPosition, Vector2 worldSize, PctDxParams? p = null)
    {
        _renderer.DrawBillboard(nativePtr, worldPosition, worldSize, p ?? DefaultParams);
    }
}
