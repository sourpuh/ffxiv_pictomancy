using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using System.Runtime.InteropServices;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace Pictomancy.DXDraw;

// Screen-space dots and text glyphs anchored to a world position. Same occlusion/clip path as other DX shapes.
internal unsafe class OverlayMarker : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Constants
    {
        public Matrix ViewProj;
        public Vector2 RenderTargetSize;
        public Vector2 PixelToUv;
        public float NearPlane;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Instance
    {
        public Vector3 WorldPosition;
        public Vector2 Size;
        public Vector2 Offset;
        public float OccludedAlpha;
        public float OcclusionTolerance;
        public float FadeStart;
        public float FadeStop;
        public Vector4 Tint;
        public Vector2 UvMin;
        public Vector2 UvMax;
        public float Mode; // 0 = textured glyph/quad, 1 = filled circle
    }

    private struct Submission
    {
        public Instance Inst;
        public IntPtr NativePtr;
    }

    private class Data : IDisposable
    {
        public class Builder : IDisposable
        {
            private RenderBuffer<Instance>.Builder _inner;
            internal Builder(RenderContext ctx, Data data) { _inner = data._buffer.Map(ctx); }
            public void Dispose() => _inner.Dispose();
            public void Add(Instance inst) => _inner.Add(ref inst);
        }

        private readonly RenderBuffer<Instance> _buffer;

        public Data(RenderContext ctx, int maxCount)
        {
            _buffer = new("OverlayMarker", ctx, maxCount, BindFlags.VertexBuffer, true);
        }

        public void Dispose() => _buffer.Dispose();
        public Builder Map(RenderContext ctx) => new(ctx, this);

        public void BindVertexBuffer(RenderContext ctx)
        {
            ctx.Context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_buffer.Buffer, _buffer.ElementSize, 0));
        }
    }

    private readonly List<Submission> _markers = new();
    private readonly RenderContext _ctx;
    private readonly Data _data;
    private readonly SharpDX.Direct3D11.Buffer _constantBuffer;
    private readonly InputLayout _il;
    private readonly VertexShader _vs;
    private readonly PixelShader _ps;
    private readonly RasterizerState _rs;

    public bool HasPending => _markers.Count > 0;

    public OverlayMarker(RenderContext ctx, int maxMarkers)
    {
        _ctx = ctx;
        _data = new(ctx, maxMarkers);
        var shader = ShapeSharedShader.Preamble + """
            cbuffer Constants : register(b0)
            {
                float4x4 viewProj;
                float2 renderTargetSize;
                float2 pixelToUv;
                float nearPlane;
            };

            Texture2D<float4> _userTex : register(t3);
            SamplerState _userSampler : register(s3);

            struct MarkerInstance
            {
                float3 worldPosition : WORLD;
                float2 size : SIZE;
                float2 offset : OFFSET;
                float2 occlusionParams : OCCLUSIONPARAMS;
                float2 fadeParams : FADEPARAMS;
                float4 tint : TINT;
                float2 uvMin : UVMIN;
                float2 uvMax : UVMAX;
                float mode : MODE;
            };
            """ + ShapeSharedShader.Mixin + """
            struct VSOutput
            {
                float4 projPos : SV_POSITION;
                float2 uv : TEXCOORD0;
                nointerpolation float2 occlusionParams : OCCLUSIONPARAMS;
                nointerpolation float2 fadeParams : FADEPARAMS;
                nointerpolation float4 tint : TINT;
                nointerpolation float2 uvMin : UVMIN;
                nointerpolation float2 uvMax : UVMAX;
                nointerpolation float mode : MODE;
            };

            VSOutput vs(in MarkerInstance inst, uint vertexId : SV_VERTEXID)
            {
                float2 corner = float2(vertexId & 1u, (vertexId >> 1u) & 1u);
                float2 signedCorner = corner * 2.0 - 1.0;
                float2 halfSize = inst.size * 0.5;
                float2 pixelOffset = inst.offset + signedCorner * halfSize;

                float4 clipCenter = mul(float4(inst.worldPosition, 1.0), viewProj);

                VSOutput o;
                o.uv = corner;
                o.occlusionParams = inst.occlusionParams;
                o.fadeParams = inst.fadeParams;
                o.tint = inst.tint;
                o.uvMin = inst.uvMin;
                o.uvMax = inst.uvMax;
                o.mode = inst.mode;
                if (clipCenter.w <= 0.0)
                {
                    o.projPos = float4(0.0, 0.0, -2.0, 1.0);
                    return o;
                }

                float2 ndcOffset = pixelOffset / renderTargetSize * float2(2.0, -2.0);
                float4 clipPos = clipCenter;
                clipPos.xy += ndcOffset * clipCenter.w;
                o.projPos = clipPos;
                return o;
            }

            float4 ps(VSOutput input) : SV_TARGET
            {
                float4 tex = float4(1.0, 1.0, 1.0, 1.0);
                if (input.mode < 0.5)
                {
                    float2 uv = lerp(input.uvMin, input.uvMax, input.uv);
                    tex = _userTex.Sample(_userSampler, uv);
                }
                else
                {
                    float2 p = input.uv * 2.0 - 1.0;
                    float r = length(p);
                    float aa = max(fwidth(r), 1e-4);
                    tex.a = saturate((1.0 - r) / aa);
                }
                return applyShared(tex * input.tint, input.projPos.xyz, input.occlusionParams, input.fadeParams);
            }
            """;

        var vs = ShaderBytecode.Compile(shader, "vs", "vs_5_0");
        if (vs.HasErrors || vs.Bytecode == null)
            throw new InvalidOperationException($"OverlayMarker VS compile failed:\n{vs.Message}");
        PctService.Log.Debug($"OverlayMarker VS compile: {vs.Message}");
        _vs = new(ctx.Device, vs.Bytecode);

        var ps = ShaderBytecode.Compile(shader, "ps", "ps_5_0");
        if (ps.HasErrors || ps.Bytecode == null)
            throw new InvalidOperationException($"OverlayMarker PS compile failed:\n{ps.Message}");
        PctService.Log.Debug($"OverlayMarker PS compile: {ps.Message}");
        _ps = new(ctx.Device, ps.Bytecode);

        _constantBuffer = new(ctx.Device, DXRenderer.AlignTo16<Constants>(), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);

        _il = new(ctx.Device, vs.Bytecode,
        [
            new InputElement("WORLD", 0, Format.R32G32B32_Float, -1, 0, InputClassification.PerInstanceData, 1),
            new InputElement("SIZE", 0, Format.R32G32_Float, -1, 0, InputClassification.PerInstanceData, 1),
            new InputElement("OFFSET", 0, Format.R32G32_Float, -1, 0, InputClassification.PerInstanceData, 1),
            new InputElement("OCCLUSIONPARAMS", 0, Format.R32G32_Float, -1, 0, InputClassification.PerInstanceData, 1),
            new InputElement("FADEPARAMS", 0, Format.R32G32_Float, -1, 0, InputClassification.PerInstanceData, 1),
            new InputElement("TINT", 0, Format.R32G32B32A32_Float, -1, 0, InputClassification.PerInstanceData, 1),
            new InputElement("UVMIN", 0, Format.R32G32_Float, -1, 0, InputClassification.PerInstanceData, 1),
            new InputElement("UVMAX", 0, Format.R32G32_Float, -1, 0, InputClassification.PerInstanceData, 1),
            new InputElement("MODE", 0, Format.R32_Float, -1, 0, InputClassification.PerInstanceData, 1),
        ]);

        var rsDesc = RasterizerStateDescription.Default();
        rsDesc.CullMode = CullMode.None;
        _rs = new(ctx.Device, rsDesc);
    }

    public void Dispose()
    {
        _data.Dispose();
        _constantBuffer.Dispose();
        _il.Dispose();
        _vs.Dispose();
        _ps.Dispose();
        _rs.Dispose();
    }

    public void UpdateConstants(Constants consts)
    {
        consts.ViewProj.Transpose();
        _ctx.Context.UpdateSubresource(ref consts, _constantBuffer);
    }

    public void AddDot(Vector3 worldPosition, float radiusPixels, uint color, PctDxParams p)
    {
        float d = MathF.Max(radiusPixels, 0.5f) * 2f;
        _markers.Add(new Submission
        {
            Inst = MakeInstance(worldPosition, new Vector2(d, d), Vector2.Zero, color.ToVector4(), Vector2.Zero, Vector2.One, 1f, p),
            NativePtr = IntPtr.Zero,
        });
    }

    public bool AddText(Vector3 worldPosition, uint color, string text, float scale, PctDxParams p)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var font = ImGui.GetFont();
        if (font.IsNull) return false;
        var atlas = font.ContainerAtlas;
        if (atlas.IsNull) return false;

        int before = _markers.Count;
        float s = MathF.Max(scale, 0.01f);
        var tint = color.ToVector4();
        var textSize = ImGui.CalcTextSize(text) * s;
        float penX = -textSize.X * 0.5f;
        float penY = -textSize.Y * 0.5f;
        float lineStart = penX;

        foreach (var rune in text.EnumerateRunes())
        {
            int cp = rune.Value;
            if (cp == '\n')
            {
                penX = lineStart;
                penY += ImGui.GetFontSize() * s;
                continue;
            }

            ImFontGlyphPtr glyph = font.FindGlyph((ushort)Math.Clamp(cp, 0, ushort.MaxValue));
            if (glyph.IsNull) continue;

            var textures = atlas.Textures;
            int texIndex = (int)glyph.TextureIndex;
            if (texIndex < 0 || texIndex >= textures.Size) continue;
            nint fontTex = (nint)textures[texIndex].TexID.Handle;
            if (fontTex == IntPtr.Zero) continue;

            float x0 = glyph.X0 * s;
            float y0 = glyph.Y0 * s;
            float x1 = glyph.X1 * s;
            float y1 = glyph.Y1 * s;
            float w = x1 - x0;
            float h = y1 - y0;
            if (w > 0 && h > 0)
            {
                var size = new Vector2(w, h);
                var offset = new Vector2(penX + x0 + w * 0.5f, penY + y0 + h * 0.5f);
                _markers.Add(new Submission
                {
                    Inst = MakeInstance(worldPosition, size, offset, tint, new Vector2(glyph.U0, glyph.V0), new Vector2(glyph.U1, glyph.V1), 0f, p),
                    NativePtr = fontTex,
                });
            }
            penX += glyph.AdvanceX * s;
        }
        return _markers.Count > before;
    }

    public void Flush(Vector3 cameraPos)
    {
        if (_markers.Count == 0) return;
        _markers.Sort((a, b) =>
        {
            float da = Vector3.DistanceSquared(a.Inst.WorldPosition, cameraPos);
            float db = Vector3.DistanceSquared(b.Inst.WorldPosition, cameraPos);
            return db.CompareTo(da);
        });

        using (var b = _data.Map(_ctx))
        {
            for (int i = 0; i < _markers.Count; i++)
                b.Add(_markers[i].Inst);
        }

        _data.BindVertexBuffer(_ctx);
        Bind();

        for (int i = 0; i < _markers.Count; i++)
        {
            var ptr = _markers[i].NativePtr;
            if (ptr != IntPtr.Zero)
                _ctx.Context.PixelShader.SetShaderResource(3, _ctx.GetUserSrv(ptr));
            else
                _ctx.Context.PixelShader.SetShaderResource(3, null);
            _ctx.Context.DrawInstanced(4, 1, 0, i);
        }

        _ctx.Context.PixelShader.SetShaderResource(3, null);
        _markers.Clear();
    }

    private void Bind()
    {
        _ctx.Context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleStrip;
        _ctx.Context.InputAssembler.InputLayout = _il;
        _ctx.Context.VertexShader.Set(_vs);
        _ctx.Context.VertexShader.SetConstantBuffer(0, _constantBuffer);
        _ctx.Context.PixelShader.Set(_ps);
        _ctx.Context.PixelShader.SetConstantBuffer(0, _constantBuffer);
        _ctx.Context.GeometryShader.Set(null);
        _ctx.Context.Rasterizer.State = _rs;
        _ctx.BindSceneSampler();
        _ctx.BindUserSampler();
    }

    private static Instance MakeInstance(Vector3 world, Vector2 size, Vector2 offset, Vector4 tint, Vector2 uvMin, Vector2 uvMax, float mode, PctDxParams p) => new()
    {
        WorldPosition = world,
        Size = size,
        Offset = offset,
        OccludedAlpha = p.OccludedAlpha,
        OcclusionTolerance = p.OcclusionTolerance,
        FadeStart = p.FadeStart,
        FadeStop = p.FadeStop,
        Tint = tint,
        UvMin = uvMin,
        UvMax = uvMax,
        Mode = mode,
    };
}
