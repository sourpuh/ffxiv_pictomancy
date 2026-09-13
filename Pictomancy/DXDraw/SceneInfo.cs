using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Format = SharpDX.DXGI.Format;

namespace Pictomancy.DXDraw;

// Borrow the game's scene info SRV on gbuffer[3]
// black character pixels & sky; magenta/red scene geometry; blue models
internal class SceneInfo : IDisposable
{
    public RenderContext RenderContext { get; init; } = new();

    private IntPtr _cachedSrvPtr;
    private ShaderResourceView? _srv;
    private Texture2D? _passthroughTex;
    private ShaderResourceView? _passthroughSrv;

    internal ShaderResourceView? SRV => _srv ?? _passthroughSrv;
    public SharpDX.Vector2 UvScale { get; private set; } = new(1, 1);

    public void Dispose()
    {
        DropSrv();
        _passthroughSrv?.Dispose();
        _passthroughSrv = null;
        _passthroughTex?.Dispose();
        _passthroughTex = null;
        RenderContext.Dispose();
    }

    // Zero the wrapper's NativePointer before disposal so we don't Release a ref we don't own.
    private void DropSrv()
    {
        if (_srv != null)
        {
            _srv.NativePointer = IntPtr.Zero;
            _srv.Dispose();
            _srv = null;
        }
        _cachedSrvPtr = IntPtr.Zero;
    }

    internal unsafe void Update()
    {
        var rtm = RenderTargetManager.Instance();
        if (rtm == null)
        {
            EnsurePassthrough();
            return;
        }

        
        var sceneTexPtr = rtm->GBuffers[3].Value;
        if (sceneTexPtr == null || sceneTexPtr->D3D11ShaderResourceView == null)
        {
            DropSrv();
            EnsurePassthrough();
            PctService.Log.Warning("[Pictomancy] SceneInfo.Update: source unavailable.");
            return;
        }

        var srvPtr = (IntPtr)sceneTexPtr->D3D11ShaderResourceView;
        if (srvPtr != _cachedSrvPtr)
        {
            DropSrv();
            _cachedSrvPtr = srvPtr;
            _srv = new ShaderResourceView(srvPtr);
        }

        UvScale = new SharpDX.Vector2(
            sceneTexPtr->AllocatedWidth > 0 ? (float)sceneTexPtr->ActualWidth / sceneTexPtr->AllocatedWidth : 1f,
            sceneTexPtr->AllocatedHeight > 0 ? (float)sceneTexPtr->ActualHeight / sceneTexPtr->AllocatedHeight : 1f);
    }

    // Magenta = world geometry, so missing gbuffer[3] does not classify every pixel as a character.
    private void EnsurePassthrough()
    {
        if (_passthroughSrv != null) return;
        uint magenta = 0xFFFF00FF;
        using var stream = new DataStream(sizeof(uint), true, true);
        stream.Write(magenta);
        stream.Position = 0;
        _passthroughTex = new Texture2D(RenderContext.Device, new Texture2DDescription
        {
            Width = 1,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new(1, 0),
            Usage = ResourceUsage.Immutable,
            BindFlags = BindFlags.ShaderResource,
        }, [new DataRectangle(stream.DataPointer, sizeof(uint))]);
        _passthroughSrv = new ShaderResourceView(RenderContext.Device, _passthroughTex);
        UvScale = new SharpDX.Vector2(1, 1);
    }
}
