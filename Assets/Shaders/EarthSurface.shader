Shader "Orbital/Earth Surface"
{
    Properties
    {
        [MainTexture] _BaseMap ("Day map", 2D) = "white" {}
        _EmissionMap ("Night lights", 2D) = "black" {}
        [Normal] _BumpMap ("Terrain normals", 2D) = "bump" {}
        _CloudMap ("Cloud cover", 2D) = "black" {}
        [HideInInspector] _CloudDrift ("Cloud longitude offsets", Vector) = (0, 0, 0, 0)
        _CloudOpacity ("Cloud contrast", Range(0, 1)) = 0.76
        _PlanetRadius ("Planet radius (simulation units)", Float) = 637.81
        _LimbColor ("Sunlit limb", Color) = (0.40, 0.71, 1.0, 1)
        _Strength ("Limb opacity", Range(0, 1)) = 0.67
        _Lights ("City lights", Range(0, 1)) = 0.46
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "Earth"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURE2D(_EmissionMap); SAMPLER(sampler_EmissionMap);
            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
            TEXTURE2D(_CloudMap); SAMPLER(sampler_CloudMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _CloudDrift;
                half _CloudOpacity;
                half _Lights;
                half4 _LimbColor;
                float _PlanetRadius;
                half _Strength;
            CBUFFER_END

            #include "EarthLimb.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float4 tangent : TEXCOORD2;
                float2 uv : TEXCOORD3;
                half westerlies : TEXCOORD4;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normal = TransformObjectToWorldNormal(v.normalOS);
                o.tangent = float4(TransformObjectToWorldDir(v.tangentOS.xyz), v.tangentOS.w * GetOddNegativeScale());
                o.uv = v.uv;
                float latitude = abs(v.uv.y - .5) * 180;
                o.westerlies = smoothstep(22, 38, latitude) * (1 - smoothstep(52, 68, latitude));
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 up = normalize(i.normal);
                float3 view = GetWorldSpaceNormalizeViewDir(i.positionWS);
                float3 sun = GetMainLight().direction;
                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb;
                half3 lights = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, i.uv).rgb;
                half3 relief = UnpackNormal(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, i.uv));
                half3 across = cross(up, i.tangent.xyz) * i.tangent.w;
                half3 normal = normalize(up + .32 * (relief.x * i.tangent.xyz + relief.y * across));

                // Keep the limb and terminator fixed to the ellipsoid. Relief only
                // affects local shading and never moves the edge of night.
                half altitude = dot(up, sun);
                half daylight = smoothstep(-.085, .115, altitude);
                half direct = saturate(dot(normal, sun));
                half oblique = 1 - saturate(dot(view, up));
                half ocean = smoothstep(.008, .07, albedo.b - max(albedo.r, albedo.g));
                half sparkle = pow(saturate(dot(reflect(-sun, up), view)), 56) * ocean;
                half3 ground = albedo * lerp(half3(1.1, 1.06, 1.03), half3(.55, 1.04, .88), ocean);
                ground *= .095 + 1.12 * direct;
                ground += sparkle * half3(.28, .24, .19);
                half3 sky = half3(.04, .155, .356);
                half3 haze = sky * (.029 + .47 * pow(oblique, 3.2));
                // Blend coverage, never longitudes. Mixing UVs would shear the map
                // more every day and jump when either offset wraps a full turn.
                float2 westUV = i.uv + float2(_CloudDrift.x, 0);
                float2 eastUV = i.uv + float2(_CloudDrift.y, 0);
                half west = sqrt(SAMPLE_TEXTURE2D(_CloudMap, sampler_CloudMap, westUV).r);
                half east = sqrt(SAMPLE_TEXTURE2D(_CloudMap, sampler_CloudMap, eastUV).r);
                half cloud = lerp(west, east, i.westerlies);
                half cover = _CloudOpacity * smoothstep(.08, .92, cloud);
                half3 bright = lerp(ground, half3(.89, .95, 1) * (.16 + .79 * saturate(altitude)), cover);
                bright += haze;
                bright *= lerp(half3(1.18, .58, .32), 1.0, smoothstep(-.085, .18, altitude));

                half3 dark = half3(.0008, .002, .005) + albedo * .012 + cover * half3(.006, .009, .018);
                dark += lights * _Lights * (1 - .64 * cover) * (1 - .58 * oblique);

                // Opaque terrain blocks the sky pass, so shade its side of
                // the horizon here at every altitude.
                half4 limb = EarthLimb(i.positionWS, view, sun);
                return half4(lerp(lerp(dark, bright, daylight), limb.rgb, limb.a), 1);
            }
            ENDHLSL
        }
    }
}
