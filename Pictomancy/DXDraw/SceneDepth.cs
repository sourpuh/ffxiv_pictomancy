using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using Format = SharpDX.DXGI.Format;

namespace Pictomancy.DXDraw;

// Wrap the game's typeless depth stencil texture in a typed SRV
internal class SceneDepth : IDisposable
{
    public RenderContext RenderContext { get; init; } = new();

    private IntPtr _cachedTexPtr;
    private ShaderResourceView? _srv;
    private Texture2D? _passthroughTex;
    private ShaderResourceView? _passthroughSrv;
    private bool _loggedSrvFailure;

    internal ShaderResourceView? SRV => _srv ?? _passthroughSrv;
    public SharpDX.Vector2 UvScale { get; private set; } = new(1, 1);

    public void Dispose()
    {
        _srv?.Dispose();
        _srv = null;
        _passthroughSrv?.Dispose();
        _passthroughSrv = null;
        _passthroughTex?.Dispose();
        _passthroughTex = null;
        _cachedTexPtr = IntPtr.Zero;
        RenderContext.Dispose();
    }

    internal unsafe void Update()
    {
        var rtm = RenderTargetManager.Instance();
        var depthStencil = rtm != null ? rtm->DepthStencil : null;
        if (depthStencil == null || depthStencil->D3D11Texture2D == null)
        {
            EnsurePassthrough();
            PctService.Log.Warning("[Pictomancy] SceneDepth.Update: scene depth source unavailable.");
            return;
        }

        var texPtr = (IntPtr)depthStencil->D3D11Texture2D;
        if (texPtr != _cachedTexPtr)
        {
            _srv?.Dispose();
            _srv = null;
            _cachedTexPtr = texPtr;

            var tex = new Texture2D(texPtr);
            try
            {
                _srv = TryCreateSrv(tex, PreferredFormat(depthStencil->TextureFormat));
            }
            finally
            {
                // Zero the NativePointer before disposal so we don't Release a ref we don't own.
                tex.NativePointer = IntPtr.Zero;
            }

            if (_srv == null)
            {
                EnsurePassthrough();
                if (!_loggedSrvFailure)
                {
                    _loggedSrvFailure = true;
                    PctService.Log.Warning("[Pictomancy] SceneDepth: failed to create a typed SRV for the game depth buffer; occlusion is disabled.");
                }
            }
        }

        UvScale = new SharpDX.Vector2(
            depthStencil->AllocatedWidth > 0 ? (float)depthStencil->ActualWidth / depthStencil->AllocatedWidth : 1f,
            depthStencil->AllocatedHeight > 0 ? (float)depthStencil->ActualHeight / depthStencil->AllocatedHeight : 1f);
    }

    private ShaderResourceView? TryCreateSrv(Texture2D tex, Format preferred)
    {
        Format[] candidates = [preferred, Format.R24_UNorm_X8_Typeless, Format.R32_Float_X8X24_Typeless, Format.R32_Float, Format.R16_UNorm];
        foreach (var format in candidates.Distinct())
        {
            try
            {
                var srvDesc = new ShaderResourceViewDescription
                {
                    Format = format,
                    Dimension = ShaderResourceViewDimension.Texture2D,
                };
                srvDesc.Texture2D.MostDetailedMip = 0;
                srvDesc.Texture2D.MipLevels = 1;
                return new ShaderResourceView(RenderContext.Device, tex, srvDesc);
            }
            catch (SharpDXException)
            {
                // Try the next typed view of this typeless depth resource.
            }
        }
        return null;
    }

    private static Format PreferredFormat(TextureFormat format) => format switch
    {
        TextureFormat.D24_UNORM_S8_UINT or TextureFormat.D24_UNORM_S8_UINT_2 or TextureFormat.D24_UNORM_S8_UINT_3
            => Format.R24_UNorm_X8_Typeless,
        TextureFormat.D16_UNORM or TextureFormat.D16_UNORM_2 or TextureFormat.R16_UNORM
            => Format.R16_UNorm,
        TextureFormat.R32_FLOAT => Format.R32_Float,
        TextureFormat.R16_FLOAT => Format.R16_Float,
        _ => Format.R24_UNorm_X8_Typeless,
    };

    // Reverse-Z far (0.0): a missing depth buffer must not treat every overlay pixel as occluded.
    private void EnsurePassthrough()
    {
        if (_passthroughSrv != null) return;
        using var stream = new DataStream(sizeof(float), true, true);
        stream.Write(0f);
        stream.Position = 0;
        _passthroughTex = new Texture2D(RenderContext.Device, new Texture2DDescription
        {
            Width = 1,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R32_Float,
            SampleDescription = new(1, 0),
            Usage = ResourceUsage.Immutable,
            BindFlags = BindFlags.ShaderResource,
        }, [new DataRectangle(stream.DataPointer, sizeof(float))]);
        _passthroughSrv = new ShaderResourceView(RenderContext.Device, _passthroughTex);
        UvScale = new SharpDX.Vector2(1, 1);
    }
}
