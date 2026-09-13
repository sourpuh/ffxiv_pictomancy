using FFXIVClientStructs.FFXIV.Client.Game.Control;
using SharpDX.Direct3D11;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Device = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device;

namespace Pictomancy.DXDraw;

internal class DXRenderer : IDisposable
{
    public RenderContext RenderContext { get; init; } = new();
    internal RenderTarget? RenderTarget { get; private set; }
    public TriFill TriFill { get; init; }
    public FanFill? FanFill { get; init; }
    public ProjectedFanFill? ProjectedFanFill { get; init; }
    public ProjectedTriFill? ProjectedTriFill { get; init; }
    public Stroke? Stroke { get; init; }
    public Sphere? Sphere { get; init; }
    public Image? Image { get; init; }
    public Sprite? Sprite { get; init; }
    public OverlayMarker? OverlayMarker { get; init; }
    public FullScreenPass FSP { get; init; }
    public ClipZone ClipZone { get; init; }

    private readonly DepthStencilState _clipZoneDSS;
    private readonly DepthStencilState _shapeDSS;

    // Runs of contiguous same-type projected Adds, in user submission order.
    // Used so projected objects of different types draw in the same order they are added.
    private enum ProjectionType
    {
        Default,
        Fan,
        Tri,
        Image,
    }
    private readonly List<(int Count, ProjectionType Type)> _projectedRuns = new();

    public SharpDX.Matrix ViewProj { get; private set; }
    public SharpDX.Vector2 ViewportSize { get; private set; }
    // Diagonal projection scale (M11, M22) from the active camera; used to convert pixel sizes to world units.
    public Vector2 ProjScale { get; private set; } = Vector2.One;
    public Vector3 CameraPos { get; private set; } = Vector3.Zero;
    public float NearPlane { get; private set; } = 0.1f;

    public bool FanDegraded => FanFill == null;

    public bool StrokeDegraded => Stroke == null;
    private UIMask mask;

    public DXRenderer(PctOptions options)
    {
        try
        {
            // uncomment to test linux fanfill fallback renderer
            //throw new Exception("test exception please ignore");
            FanFill = new(RenderContext, options.MaxFans);
        }
        catch (Exception e)
        {
            PctService.Log.Error("[Pictomancy] Failed to compile fan shader; starting in degraded mode.");
        }
        try
        {
            ProjectedFanFill = new(RenderContext, options.MaxFans);
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Failed to compile projected fan shader; projection-mode fans will fall back to flat draw.");
        }
        try
        {
            ProjectedTriFill = new(RenderContext, Math.Max(1, options.MaxTriangleVertices / 3));
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Failed to compile projected triangle shader; projection-mode triangles will fall back to flat draw.");
        }
        try
        {
            // uncomment to test linux imgui fallback renderer
            //throw new Exception("test exception please ignore");
            Stroke = new(RenderContext, options.MaxStrokeSegments);
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Failed to compile stroke shader; starting in degraded mode.");
        }
        try
        {
            Sphere = new(RenderContext, options.MaxSpheres);
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Failed to compile sphere shader; sphere draws will be skipped.");
        }
        try
        {
            Image = new(RenderContext, options.MaxImages);
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Failed to compile image shader; image draws will be skipped.");
        }
        try
        {
            Sprite = new(RenderContext, options.MaxSprites);
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Failed to compile sprite shader; sprite draws will be skipped.");
        }
        try
        {
            OverlayMarker = new(RenderContext, options.MaxOverlayMarkers);
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Failed to compile overlay marker shader; text/dot draws will be skipped.");
        }

        // TriFill's buffer doubles as the fan-fallback path's storage in degraded mode.
        TriFill = new(RenderContext, options.MaxTriangleVertices + (FanDegraded ? options.MaxFans * 360 : 0));

        FSP = new(RenderContext);
        ClipZone = new(RenderContext, options.MaxClipZones);

        var clipZoneDesc = DepthStencilStateDescription.Default();
        clipZoneDesc.IsDepthEnabled = false;
        clipZoneDesc.DepthWriteMask = DepthWriteMask.Zero;
        clipZoneDesc.IsStencilEnabled = true;
        clipZoneDesc.StencilReadMask = 0xFF;
        clipZoneDesc.StencilWriteMask = 0xFF;
        clipZoneDesc.FrontFace = new DepthStencilOperationDescription
        {
            FailOperation = StencilOperation.Keep,
            DepthFailOperation = StencilOperation.Keep,
            PassOperation = StencilOperation.Replace,
            Comparison = Comparison.Always,
        };
        clipZoneDesc.BackFace = clipZoneDesc.FrontFace;
        _clipZoneDSS = new(RenderContext.Device, clipZoneDesc);

        // Shape pass: no depth test (PS handles occlusion), stencil-equal-zero to skip clip zones.
        var shapeDesc = DepthStencilStateDescription.Default();
        shapeDesc.IsDepthEnabled = false;
        shapeDesc.DepthWriteMask = DepthWriteMask.Zero;
        shapeDesc.IsStencilEnabled = true;
        shapeDesc.StencilReadMask = 0xFF;
        shapeDesc.StencilWriteMask = 0;
        shapeDesc.FrontFace = new DepthStencilOperationDescription
        {
            FailOperation = StencilOperation.Keep,
            DepthFailOperation = StencilOperation.Keep,
            PassOperation = StencilOperation.Keep,
            Comparison = Comparison.Equal,
        };
        shapeDesc.BackFace = shapeDesc.FrontFace;
        _shapeDSS = new(RenderContext.Device, shapeDesc);
    }

    public void Dispose()
    {
        RenderTarget?.Dispose();
        TriFill.Dispose();
        FanFill?.Dispose();
        ProjectedFanFill?.Dispose();
        ProjectedTriFill?.Dispose();
        Stroke?.Dispose();
        Sphere?.Dispose();
        Image?.Dispose();
        Sprite?.Dispose();
        OverlayMarker?.Dispose();
        ClipZone.Dispose();
        FSP.Dispose();
        _clipZoneDSS.Dispose();
        _shapeDSS.Dispose();
        RenderContext.Dispose();
    }

    internal unsafe void BeginFrame(UIMask mask)
    {
        this.mask = mask;
        RenderContext.BeginFrame();

        var device = Device.Instance();
        ViewportSize = new(device->Width, device->Height);
        ViewProj = *(SharpDX.Matrix*)&Control.Instance()->ViewProjectionMatrix;

        var sceneCamera = Control.Instance()->CameraManager.GetActiveCamera();
        var renderCam = sceneCamera != null ? sceneCamera->SceneCamera.RenderCamera : null;
        if (renderCam != null)
        {
            var proj = renderCam->ProjectionMatrix;
            ProjScale = new Vector2(proj.M11, proj.M22);
            CameraPos = renderCam->Origin;
            NearPlane = renderCam->NearPlane > 0f ? renderCam->NearPlane : 0.1f;
        }

        bool useMask = mask is UIMask.BackbufferAlpha;

        FSP.UpdateConstants(RenderContext, new()
        {
            MaxAlpha = PctService.Hints.MaxAlphaFraction,
            UseMask = useMask ? 1f : 0f,
        });

        if (RenderTarget == null || RenderTarget.Size != ViewportSize)
        {
            RenderTarget?.Dispose();
            RenderTarget = new(RenderContext, (int)ViewportSize.X, (int)ViewportSize.Y, PctService.Hints.AlphaBlendMode);
        }
        RenderTarget.Bind(RenderContext);
    }

    internal unsafe RenderTarget EndFrame(ShaderResourceView? sceneDepthSRV, SharpDX.Vector2 sceneDepthUvScale, ShaderResourceView? sceneInfoSRV, ShaderResourceView? sceneNormalSRV)
    {
        var rtSize = new Vector2(ViewportSize.X, ViewportSize.Y);
        var pixelToUv = new Vector2(sceneDepthUvScale.X, sceneDepthUvScale.Y) / rtSize;
        TriFill.UpdateConstants(new() { ViewProj = ViewProj, PixelToUv = pixelToUv, NearPlane = NearPlane });
        FanFill?.UpdateConstants(new() { ViewProj = ViewProj, PixelToUv = pixelToUv, NearPlane = NearPlane });
        Stroke?.UpdateConstants(new() { ViewProj = ViewProj, RenderTargetSize = rtSize, PixelToUv = pixelToUv, NearPlane = NearPlane });

        if (Sprite?.HasPending == true || OverlayMarker?.HasPending == true)
        {
            var overlayConsts = new Sprite.Constants
            {
                ViewProj = ViewProj,
                RenderTargetSize = rtSize,
                PixelToUv = pixelToUv,
                NearPlane = NearPlane,
            };
            if (Sprite?.HasPending == true)
                Sprite.UpdateConstants(overlayConsts);
            if (OverlayMarker?.HasPending == true)
            {
                OverlayMarker.UpdateConstants(new OverlayMarker.Constants
                {
                    ViewProj = ViewProj,
                    RenderTargetSize = rtSize,
                    PixelToUv = pixelToUv,
                    NearPlane = NearPlane,
                });
            }
        }

        if (ProjectedFanFill?.HasPending == true || ProjectedTriFill?.HasPending == true || Sphere?.HasPending == true || Image?.HasPending == true)
        {
            var invViewProj = ViewProj;
            invViewProj.Invert();
            var sceneCamera = Control.Instance()->CameraManager.GetActiveCamera();
            var renderCam = sceneCamera != null ? sceneCamera->SceneCamera.RenderCamera : null;
            var cameraPos = renderCam != null ? renderCam->Origin : default;
            if (ProjectedFanFill?.HasPending == true)
            {
                ProjectedFanFill.UpdateConstants(new()
                {
                    ViewProj = ViewProj,
                    InvViewProj = invViewProj,
                    RenderTargetSize = rtSize,
                    PixelToUv = pixelToUv,
                    CameraPos = CameraPos,
                    NearPlane = NearPlane,
                });
            }
            if (ProjectedTriFill?.HasPending == true)
            {
                ProjectedTriFill.UpdateConstants(new()
                {
                    ViewProj = ViewProj,
                    InvViewProj = invViewProj,
                    RenderTargetSize = rtSize,
                    PixelToUv = pixelToUv,
                    CameraPos = CameraPos,
                    NearPlane = NearPlane,
                });
            }
            if (Sphere?.HasPending == true)
            {
                Sphere.UpdateConstants(new()
                {
                    ViewProj = ViewProj,
                    InvViewProj = invViewProj,
                    RenderTargetSize = rtSize,
                    PixelToUv = pixelToUv,
                    CameraPos = CameraPos,
                    NearPlane = NearPlane,
                });
            }
            if (Image?.HasPending == true)
            {
                Image.UpdateConstants(new()
                {
                    ViewProj = ViewProj,
                    InvViewProj = invViewProj,
                    RenderTargetSize = rtSize,
                    PixelToUv = pixelToUv,
                    NearPlane = NearPlane,
                });
            }
        }

        bool hasShapes = TriFill.HasPending || FanFill?.HasPending == true || ProjectedFanFill?.HasPending == true || ProjectedTriFill?.HasPending == true || Stroke?.HasPending == true || Sphere?.HasPending == true || Image?.HasPending == true || Sprite?.HasPending == true || OverlayMarker?.HasPending == true;
        if (hasShapes && sceneDepthSRV != null)
        {
            // DSV-only target with cleared stencil for the clip-zone pass.
            RenderContext.Context.OutputMerger.SetTargets(RenderTarget!.ClipStencilDSV);
            RenderContext.Context.ClearDepthStencilView(RenderTarget.ClipStencilDSV, DepthStencilClearFlags.Stencil, 0f, 0);

            if (ClipZone.HasPending)
            {
                ClipZone.UpdateConstants(new() { ViewportSize = rtSize });
                RenderContext.Context.OutputMerger.SetDepthStencilState(_clipZoneDSS, 1);
                ClipZone.Flush();
            }

            // Bind RTV+DSV; shape pass uses stencil-equal-zero, no depth test.
            RenderContext.Context.OutputMerger.SetTargets(RenderTarget.ClipStencilDSV, RenderTarget.BaseRTV);
            RenderContext.Context.OutputMerger.SetDepthStencilState(_shapeDSS, 0);

            RenderContext.Context.PixelShader.SetShaderResource(0, sceneDepthSRV);
            RenderContext.Context.PixelShader.SetShaderResource(1, sceneInfoSRV);
            RenderContext.Context.PixelShader.SetShaderResource(2, sceneNormalSRV);
            RenderContext.BindSceneSampler();
        }
        else
        {
            ClipZone.Discard();
        }

        FlushProjectedInOrder();
        TriFill.Flush();
        FanFill?.Flush();
        Sphere?.Flush();
        Image?.FlushFlat(CameraPos);
        Sprite?.Flush(CameraPos);
        OverlayMarker?.Flush(CameraPos);
        Stroke?.Flush();

        bool composited = false;
        if (mask is UIMask.BackbufferAlpha)
        {
            var device = Device.Instance();
            if (device != null &&
                device->SwapChain != null &&
                device->SwapChain->BackBuffer != null &&
                device->SwapChain->BackBuffer->D3D11Texture2D != null)
            {
                nint bbPtr = (IntPtr)device->SwapChain->BackBuffer->D3D11Texture2D;
                Marshal.AddRef(bbPtr);
                using var backBuffer = new Texture2D(bbPtr);

                try
                {
                    RenderTarget!.ExecuteFSP(RenderContext, backBuffer, FSP);
                    composited = true;
                }
                catch (Exception ex)
                {
                    PctService.Log.Warning(ex, "[Pictomancy] DXRenderer.EndFrame: backbuffer composite failed; drawing unmasked.");
                }
            }
        }
        if (!composited)
            RenderTarget!.ExecuteUnmaskedFSP(RenderContext, FSP);

        RenderContext.Execute();
        return RenderTarget;
    }
    public void DrawText(Vector2 position, string text)
    {
        throw new NotImplementedException("try again later");
        //RenderContext.Context2.BeginDraw();
        //RenderContext.Context2.DrawText(text, position);
        //RenderContext.Context2.EndDraw();
    }

    private void FlushProjectedInOrder()
    {
        ProjectedFanFill?.EndBuilder();
        ProjectedTriFill?.EndBuilder();
        Image?.EndProjectedBuilder();

        int fanStart = 0;
        int triStart = 0;
        int imageStart = 0;
        foreach (var (count, type) in _projectedRuns)
        {
            switch (type)
            {
                case ProjectionType.Fan:
                    ProjectedFanFill!.FlushRange(fanStart, count);
                    fanStart += count;
                    break;
                case ProjectionType.Tri:
                    ProjectedTriFill!.FlushRange(triStart, count);
                    triStart += count;
                    break;
                case ProjectionType.Image:
                    Image!.FlushProjectedRange(imageStart, count);
                    imageStart += count;
                    break;
            }
        }
        _projectedRuns.Clear();
    }

    private void AppendProjectedRun(ProjectionType type)
    {
        var lastProjection = _projectedRuns.ElementAtOrDefault(_projectedRuns.Count - 1);
        if (lastProjection.Type == type)
        {
            _projectedRuns[^1] = (lastProjection.Count + 1, type);
        }
        else
        {
            _projectedRuns.Add((1, type));
        }
    }

    public void DrawTriangle(Vector3 a, Vector3 b, Vector3 c, uint colorA, uint colorB, uint colorC, Vector3 aaMask, PctDxParams p)
    {
        if (p.ProjectionHeight > 0 && ProjectedTriFill != null)
        {
            ProjectedTriFill.Add(a, b, c, colorA, colorB, colorC, aaMask, p);
            AppendProjectedRun(ProjectionType.Tri);
        }
        else
        {
            // Non-projected TriFill has no edge AA; aaMask is ignored on this path.
            TriFill.Add(a, b, c, colorA, colorB, colorC, p);
        }
    }

    public void AddClipZone(Vector2 min, Vector2 max) => ClipZone.Add(min, max);

    private void DrawTriangleFan(Vector3 center, float innerRadius, float outerRadius, float minAngle, float maxAngle, uint innerColor, uint outerColor, uint numSegments, PctDxParams p)
    {
        float totalAngle = maxAngle - minAngle;
        if (numSegments == 0) numSegments = (uint)(MathF.Abs(totalAngle) * 8);

        float angleStep = totalAngle / numSegments;

        Vector3 prev = new();
        for (int step = 0; step <= numSegments; step++)
        {
            float angle = MathF.PI / 2 + minAngle + step * angleStep;
            Vector3 offset = new(MathF.Cos(angle), 0, MathF.Sin(angle));

            if (step > 0)
            {
                if (innerRadius > 0)
                {
                    // Fan fallback: shared edges between adjacent segment triangles get hard cuts
                    // (Vector3.Zero) so the ring doesn't show seams. Real edge AA would require
                    // per-triangle masks; this fallback path is degraded-mode only, so we keep it
                    // simple and accept slightly aliased perimeter edges.
                    DrawTriangle(center + innerRadius * prev, center + outerRadius * prev, center + outerRadius * offset, innerColor, outerColor, outerColor, Vector3.Zero, p);
                    DrawTriangle(center + outerRadius * offset, center + innerRadius * offset, center + innerRadius * prev, outerColor, innerColor, innerColor, Vector3.Zero, p);
                }
                else
                {
                    DrawTriangle(center, center + outerRadius * prev, center + outerRadius * offset, innerColor, outerColor, outerColor, Vector3.Zero, p);
                }
            }
            prev = offset;
        }
    }
    public void DrawFan(Vector3 center, float innerRadius, float outerRadius, float minAngle, float maxAngle, uint innerColor, uint outerColor, uint numSegments, PctDxParams p)
    {
        bool project = p.ProjectionHeight > 0;
        if (project && ProjectedFanFill != null && numSegments == 0)
        {
            ProjectedFanFill.Add(center, innerRadius, outerRadius, minAngle, maxAngle, innerColor, outerColor, p);
            AppendProjectedRun(ProjectionType.Fan);
        }
        else if (!project && !FanDegraded && numSegments == 0)
        {
            FanFill!.Add(center, innerRadius, outerRadius, minAngle, maxAngle, innerColor, outerColor, p);
        }
        else
        {
            DrawTriangleFan(center, innerRadius, outerRadius, minAngle, maxAngle, innerColor, outerColor, numSegments, p);
        }
    }

    public void DrawStroke(IEnumerable<Vector3> world, float thickness, uint color, bool closed, PctDxParams p)
    {
        Stroke?.Add(world.ToArray(), thickness, color, closed, p);
    }

    public void DrawSphere(Vector3 center, float radius, uint color, PctDxParams p)
    {
        Sphere?.Add(center, radius, color, p);
    }

    public void DrawImage(IntPtr nativePtr, Vector3 center, Vector3 right, Vector3 down, PctDxParams p)
    {
        if (Image == null) return;
        Image.Add(nativePtr, center, right, down, p);
        if (p.ProjectionHeight > 0f)
            AppendProjectedRun(ProjectionType.Image);
    }

    public bool DrawDot(Vector3 worldPosition, float radiusPixels, uint color, PctDxParams p)
    {
        if (OverlayMarker == null) return false;
        OverlayMarker.AddDot(worldPosition, radiusPixels, color, p);
        return true;
    }

    public bool DrawWorldText(Vector3 worldPosition, uint color, string text, float scale, PctDxParams p)
    {
        return OverlayMarker?.AddText(worldPosition, color, text, scale, p) == true;
    }

    public void DrawSprite(IntPtr nativePtr, Vector3 worldPosition, Vector2 screenSize, Vector2 offset, PctDxParams p)
    {
        Sprite?.Add(nativePtr, worldPosition, screenSize, offset, p);
    }

    public void DrawBillboard(IntPtr nativePtr, Vector3 worldPosition, Vector2 worldSize, PctDxParams p)
    {
        if (Sprite == null) return;
        float w = worldPosition.X * ViewProj.M14 + worldPosition.Y * ViewProj.M24 + worldPosition.Z * ViewProj.M34 + ViewProj.M44;
        if (w <= 0f) return;
        var scale = new Vector2(ProjScale.X * ViewportSize.X, ProjScale.Y * ViewportSize.Y) * 0.5f / w;
        Sprite.Add(nativePtr, worldPosition, worldSize * scale, Vector2.Zero, p);
    }

    private static unsafe SharpDX.Matrix ReadMatrix(IntPtr address)
    {
        var p = (float*)address;
        SharpDX.Matrix mtx = new();
        for (var i = 0; i < 16; i++)
            mtx[i] = *p++;
        return mtx;
    }

    internal static int AlignTo16<T>() where T : unmanaged => ((Unsafe.SizeOf<T>() + 15) & ~15);
}
