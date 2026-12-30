Shader "Custom/Atmosphere"
{
    Properties
    {
        _PlanetRadius ("Planet radius (simulation units)", Float) = 637.81
        _LimbColor ("Sunlit limb", Color) = (0.40, 0.71, 1.0, 1)
        _Strength ("Limb opacity", Range(0, 1)) = 0.67
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "Atmosphere"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            // The exit face covers the sky even when the camera crosses
            // a facet of the shell. Opaque Earth and satellites occlude it.
            Cull Front

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _LimbColor;
                float _PlanetRadius;
                half _Strength;
            CBUFFER_END


            #include "EarthLimb.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings Vert(float3 positionOS : POSITION)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(positionOS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 view = GetWorldSpaceNormalizeViewDir(i.positionWS);
                return EarthLimb(i.positionWS, view, GetMainLight().direction);
            }
            ENDHLSL
        }
    }
}
