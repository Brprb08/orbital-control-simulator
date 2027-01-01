#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

StructuredBuffer<float3> _LinePoints;
int _PointCount, _Subdivisions, _ClosedLoop;
float _MaxCurveDeviation;
CBUFFER_START(UnityPerMaterial)
    half4 _Color;
    float _LinePixelWidth;
    float3 _LineOffset;
CBUFFER_END

float3 Point(int index)
{
    if (_ClosedLoop != 0)
    {
        int count = _PointCount - 1;
        if (index < 0) index += count;
        if (index >= count) index -= count;
    }
    return _LinePoints[clamp(index, 0, _PointCount - 1)];
}

struct Varyings
{
    float4 positionCS : SV_POSITION;
    noperspective float edgePixels : TEXCOORD0;
#if defined(DASHED_RING)
    float ringPhase : TEXCOORD1;
#endif
};

Varyings vert(uint vertexID : SV_VertexID)
{
    Varyings output;
    int pointIndex = (int)(vertexID >> 1);
    int i = (int)((uint)pointIndex / (uint)_Subdivisions);
    int slot = pointIndex - i * _Subdivisions;
    float side = (vertexID & 1u) ? 1.0 : -1.0;

    float3 p = Point(i);
    float3 before = p - Point(i - 1);
    float3 chord = Point(i + 1) - p;
    float3 tangent = 0.5 * (before + chord);
    if (slot != 0)
    {
        // Hermite form in local offsets avoids cancellation at large world coordinates.
        float3 endTangent = 0.5 * (Point(i + 2) - p);
        float3 a = tangent + endTangent - 2.0 * chord;
        float3 b = chord - tangent - a;
        float t = slot / (float)_Subdivisions;
        float3 offset = t * (tangent + t * (b + t * a));
        tangent += t * (2.0 * b + 3.0 * t * a);
        if (_MaxCurveDeviation > 0)
        {
            float projection = saturate(dot(offset,chord) / max(dot(chord,chord),1e-16));
            float3 error = offset - projection * chord;
            if (dot(error,error) > _MaxCurveDeviation * _MaxCurveDeviation)
            {
                offset = t * chord;
                tangent = chord;
            }
        }
        p += offset;
    }

    float4 center = TransformWorldToHClip(p + _LineOffset);
    // Quotient rule for projected tangent. No projection of a behind-camera neighbor.
    float4 delta = mul(UNITY_MATRIX_VP, float4(tangent,0));
    float2 direction = (delta.xy * center.w - center.xy * delta.w) * _ScaledScreenParams.xy;
    float norm = dot(direction,direction);
    direction = norm > 1e-20 ? direction * rsqrt(norm) : float2(1,0);
    float edge = side * (0.5 * _LinePixelWidth + 0.75);
    center.xy += float2(-direction.y,direction.x) * edge * (2.0 / _ScaledScreenParams.xy) * center.w;
    output.positionCS = center;
    output.edgePixels = edge;
#if defined(DASHED_RING)
    // Anchor each dash to the ring even as the subdivision count changes.
    output.ringPhase = 64.0 * pointIndex / ((_PointCount - 1) * _Subdivisions);
#endif
    return output;
}

half4 frag(Varyings input) : SV_Target
{
    float feather = clamp(fwidth(input.edgePixels), 1.0, 1.5);
    float halfWidth = 0.5 * _LinePixelWidth;
    float coverage = saturate((halfWidth - abs(input.edgePixels)) / feather + 0.5);
#if defined(DASHED_RING)
    clip(0.60 - frac(input.ringPhase));
#endif
    return half4(_Color.rgb, _Color.a * coverage);
}
