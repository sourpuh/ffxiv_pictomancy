using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using System.Runtime.InteropServices;

namespace Pictomancy.DXDraw;

/**
 * Full screen pass shader for alpha correction and Game UI masking.
 * 
 * The main RenderTarget uses alpha blending when rendering.
 * Imgui uses alpha blending when rendering the main RenderTarget's output.
 * The result of both of these combined is the color is multiplied by the
 * alpha twice which results in an output that is too dark.
 * 
 * This shader corrects for this extra multiplication by dividing the main
 * RenderTarget's output by the alpha. This second RenderTarget is then used
 * for Imgui rendering.
 */
internal class FullScreenPass : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Constants
    {
        public float MaxAlpha;
        public float UseMask; // 0 = ignore maskTexture (UIClip.None), 1 = sample backbuffer alpha (UIClip.BackbufferAlpha)
    }

    private readonly SharpDX.Direct3D11.Buffer _constantBuffer;
    private readonly VertexShader _vs;
    private readonly PixelShader _ps;
    private readonly DepthStencilState _dss;
    public FullScreenPass(RenderContext ctx)
    {
        var shader = """
            cbuffer Constants : register(b0)
            {
                float maxAlpha;
                float useMask;
            };

            Texture2D<float4> inputTexture : register(t0);
            Texture2D<float4> maskTexture  : register(t1);
            SamplerState TextureSampler : register(s0);

            struct VSOutput
            {
                float4 pos : SV_POSITION;
                float2 uv: TEXCOORD;
            };
            
            VSOutput vs(uint id : SV_VertexID)
            {
                VSOutput output;
            	float2 uv = float2((id << 1) & 2, id & 2);
            	output.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
                output.uv = uv;
                return output;
            }

            float4 ps(VSOutput input) : SV_Target
            {
                float4 color = inputTexture[uint2(input.pos.xy)];
                if (color.a > 0)
                {
                    color.rgb /= color.a;
                }

                float maskAlpha = 1.0;
                if (useMask > 0.5)
                {
                    float4 mask = maskTexture.Sample(TextureSampler, input.uv);
                    maskAlpha = pow(1.0 - mask.a, 2.0);
                }
                color.a = min(color.a, maxAlpha) * maskAlpha;
                return color;
            }
            """;

        var vs = ShaderBytecode.Compile(shader, "vs", "vs_5_0");
        PctService.Log.Debug($"FSP VS compile: {vs.Message}");
        _vs = new(ctx.Device, vs.Bytecode);

        var ps = ShaderBytecode.Compile(shader, "ps", "ps_5_0");
        PctService.Log.Debug($"FSP PS compile: {ps.Message}");
        _ps = new(ctx.Device, ps.Bytecode);

        _constantBuffer = new(ctx.Device, 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);

        var dssDesc = DepthStencilStateDescription.Default();
        dssDesc.IsDepthEnabled = false;
        dssDesc.DepthWriteMask = DepthWriteMask.Zero;
        dssDesc.IsStencilEnabled = false;
        _dss = new(ctx.Device, dssDesc);
    }

    public void Dispose()
    {
        _constantBuffer.Dispose();
        _vs.Dispose();
        _ps.Dispose();
        _dss.Dispose();
    }

    public void UpdateConstants(RenderContext ctx, Constants consts)
    {
        ctx.Context.UpdateSubresource(ref consts, _constantBuffer);
    }

    public void Bind(RenderContext ctx)
    {
        ctx.Context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
        ctx.Context.VertexShader.Set(_vs);
        ctx.Context.PixelShader.Set(_ps);
        ctx.Context.PixelShader.SetConstantBuffer(0, _constantBuffer);
        ctx.Context.PixelShader.SetSampler(0, ctx.PointClamp);
        ctx.Context.GeometryShader.Set(null);
        ctx.Context.OutputMerger.SetDepthStencilState(_dss, 0);
    }

    public void Draw(RenderContext ctx, ShaderResourceView baseSRV, ShaderResourceView maskSRV)
    {
        ctx.Context.PixelShader.SetShaderResource(0, baseSRV);
        ctx.Context.PixelShader.SetShaderResource(1, maskSRV);
        Bind(ctx);
        ctx.Context.Draw(3, 0);
        ctx.Context.PixelShader.SetShaderResource(0, null);
        ctx.Context.PixelShader.SetShaderResource(1, null);
    }
}
