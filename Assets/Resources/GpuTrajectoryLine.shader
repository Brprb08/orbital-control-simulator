Shader "Custom/GpuTrajectoryLine"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 0.8)
        _LinePixelWidth ("Line Pixel Width", Float) = 3.5
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local _ DASHED_RING
            #include "GpuTrajectoryLine.hlsl"
            ENDHLSL
        }
    }
}
