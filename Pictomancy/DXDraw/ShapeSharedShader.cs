namespace Pictomancy.DXDraw;
internal static class ShapeSharedShader
{
    public const string Preamble = """
        static const float PI = 3.14159265359;

        // Approximation for infinity in reverse Z.
        static const float SKY_DEPTH_EPS = 1e-6;
        // Threshold for when character pixels are slightly non-black in sceneInfo.
        static const float CHARACTER_MASK_THRESHOLD = 0.05;
        // Disable fade when fadeStop is at or beyond this.
        static const float NO_FADE_SENTINEL = 1e10;
        // For projected shapes, fraction of the half-extent that fades to zero at the edges.
        static const float HEIGHT_FADE_BAND = 0.2;
        // Divide-by-zero guard for fade / height / half-extent denominators.
        static const float DIVIDE_EPS = 1e-4;

        Texture2D<float4> _sceneDepth : register(t0);
        Texture2D<float4> _sceneInfo : register(t1);
        Texture2D<float4> _sceneNormal : register(t2);
        SamplerState _sceneSampler : register(s0);
    """;

    // Requires cbuffer fields: `viewProj`, `pixelToUv`, `nearPlane`.
    public const string Mixin = """
        float4 applyOcclusionFade(float4 color, float sceneNdcZ, float pixelNdcZ, float2 occlusionParams, float2 uv)
        {
            float pixelWorldZ = nearPlane / max(pixelNdcZ, SKY_DEPTH_EPS);
            float sceneWorldZ = nearPlane / max(sceneNdcZ, SKY_DEPTH_EPS);
            float occludedAlpha = occlusionParams.x;
            float occlusionTolerance = occlusionParams.y;

            // SceneInfo is black on character pixels and colored on world geometry.
            // Ground overlays z-fight with the floor at OccludedAlpha=0 unless world
            // samples get a larger tolerance; character pixels stay strict so the
            // player still occludes.
            float3 sceneInfo = _sceneInfo.Sample(_sceneSampler, uv).rgb;
            float isWorld = step(CHARACTER_MASK_THRESHOLD, max(sceneInfo.r, max(sceneInfo.g, sceneInfo.b)));
            float effectiveTol = lerp(occlusionTolerance, max(occlusionTolerance, 0.45), isWorld);

            float behindMeters = max(pixelWorldZ - sceneWorldZ, 0.0);
            float occlusionAlpha = behindMeters <= effectiveTol ? 1.0 : occludedAlpha;

            color.a *= occlusionAlpha;
            return color;
        }

        float4 applyDistanceFade(float4 color, float pixelNdcZ, float2 fadeParams)
        {
            float fadeStart = fadeParams.x;
            float fadeStop = fadeParams.y;
            if (fadeStop < NO_FADE_SENTINEL)
            {
                float pixelWorldZ = nearPlane / max(pixelNdcZ, SKY_DEPTH_EPS);
                float range = max(fadeStop - fadeStart, DIVIDE_EPS);
                color.a *= saturate((fadeStop - pixelWorldZ) / range);
            }
            return color;
        }

        float4 applyShared(float4 color, float3 projPos, float2 occlusionParams, float2 fadeParams)
        {
            float2 uv = projPos.xy * pixelToUv;
            float sceneNdcZ = _sceneDepth.Sample(_sceneSampler, uv).r;
            float pixelNdcZ = projPos.z;

            color = applyOcclusionFade(color, sceneNdcZ, pixelNdcZ, occlusionParams, uv);
            color = applyDistanceFade(color, pixelNdcZ, fadeParams);

            return color;
        }

        float4 applyFresnelRim(float4 color, float3 N, float3 V, float3 fresnelParams, float extraRim)
        {
            float spread = fresnelParams.x;
            float angular = (spread > 0.0) ? pow(1.0 - saturate(abs(dot(N, V))), 1.0 / spread) : 0.0;
            float rim = max(angular, extraRim);
            float rimAlpha = rim * fresnelParams.z;
            color.rgb += rimAlpha * fresnelParams.y;
            color.a = saturate(color.a + rimAlpha);
            return color;
        }
        """;

    // Requires cbuffer fields: `renderTargetSize`, `invViewProj`, `cameraPos`, plus Mixin's.
    public const string ProjectedMixin = """
        float sampleSceneNdcZ(float2 uv)
        {
            // Clip if the source pixel is character
            float3 sceneInfo = _sceneInfo.Sample(_sceneSampler, uv).rgb;
            clip(max(sceneInfo.r, max(sceneInfo.g, sceneInfo.b)) - CHARACTER_MASK_THRESHOLD);
            return _sceneDepth.Sample(_sceneSampler, uv).r;
        }

        float3 getWorldPos(float2 projPos, float sceneNdcZ)
        {
            float2 ndcXY;
            ndcXY.x = projPos.x / renderTargetSize.x * 2.0 - 1.0;
            ndcXY.y = 1.0 - projPos.y / renderTargetSize.y * 2.0;
            float4 worldH = mul(float4(ndcXY, sceneNdcZ, 1.0), invViewProj);
            return worldH.xyz / worldH.w;
        }

        // Scene-sampled wrapper for projected shapes: derives N from the scene normal buffer and V from cameraPos
        float4 applyFresnelRim(float4 color, float2 uv, float3 world, float3 fresnelParams)
        {
            float3 N = normalize(_sceneNormal.Sample(_sceneSampler, uv).rgb * 2.0 - 1.0);
            float3 V = normalize(cameraPos - world);
            return applyFresnelRim(color, N, V, fresnelParams, 0.0);
        }
        """;
}
