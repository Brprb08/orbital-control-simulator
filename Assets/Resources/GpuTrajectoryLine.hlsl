#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

// Centerline samples only: no uploaded vertices, normals, tangents, UVs, or indices.
StructuredBuffer<float3> _LinePoints;
int _PointCount, _Subdivisions, _ClosedLoop, _CurveInterpolation;
float _TargetSegmentLength, _MaxCurveDeviation;
CBUFFER_START(UnityPerMaterial)
    half4 _Color;
    float _LinePixelWidth;
CBUFFER_END

float3 CurvePoint(int index)
{
    if (_ClosedLoop != 0)
    {
        int uniqueCount = _PointCount - 1;
        // Callers access at most one neighbor outside either end.
        if (index < 0) index += uniqueCount;
        if (index >= uniqueCount) index -= uniqueCount;
    }
    else index = clamp(index, 0, _PointCount - 1);
    return _LinePoints[index];
}

int SegmentSteps(int segment)
{
    if (_Subdivisions <= 1 || _TargetSegmentLength <= 0) return 1;
    float span = length(_LinePoints[segment + 1] - _LinePoints[segment]);
    return (int)clamp(floor(span / _TargetSegmentLength), 1.0, (float)_Subdivisions);
}

float3 SampleSegment(int segment, float t)
{
    float3 p1 = _LinePoints[segment], p2 = _LinePoints[segment + 1];
    float3 linearPoint = lerp(p1, p2, t);
    // Preserve original samples exactly and never curve a two-point guide line.
    if (_CurveInterpolation == 0 || t <= 0 || t >= 1) return linearPoint;
    float3 p0 = CurvePoint(segment - 1), p3 = CurvePoint(segment + 2);
    float t2 = t*t, t3 = t2*t;
    float3 curve = 0.5 * (2*p1 + (-p0+p2)*t + (2*p0-5*p1+4*p2-p3)*t2 + (-p0+3*p1-3*p2+p3)*t3);
    if (_MaxCurveDeviation > 0)
    {
        float3 ab = p2-p1;
        float denominator = dot(ab,ab);
        float projection = denominator > 1e-8 ? saturate(dot(curve-p1,ab)/denominator) : 0;
        if (length(curve-(p1+projection*ab)) > _MaxCurveDeviation) return linearPoint;
    }
    return curve;
}

struct Varyings { float4 positionCS : SV_POSITION; };
Varyings vert(uint vertexID : SV_VertexID)
{
    Varyings output;
    uint triangleVertex = vertexID % 6;
    uint slot = vertexID / 6;
    int segment = (int)(slot / (uint)_Subdivisions);
    int subdivision = (int)(slot % (uint)_Subdivisions);
    int steps = SegmentSteps(segment);
    if (subdivision >= steps)
    {
        // Every unused triangle collapses to one offscreen point.
        output.positionCS = float4(2,2,0,1);
        return output;
    }
    // Same winding and side pairing as the existing two-vertex ribbon.
    int endpoint = (triangleVertex == 2 || triangleVertex == 3 || triangleVertex == 4) ? 1 : 0;
    float side = (triangleVertex == 1 || triangleVertex == 4 || triangleVertex == 5) ? 1 : -1;
    int sample = subdivision + endpoint;
    float t = sample / (float)steps;
    float3 center = SampleSegment(segment,t);
    float3 previous, next;
    if (sample > 0) previous = SampleSegment(segment,(sample-1)/(float)steps);
    else if (segment > 0)
        previous = SampleSegment(segment-1,1.0-1.0/SegmentSteps(segment-1));
    else if (_ClosedLoop != 0)
        previous = SampleSegment(_PointCount-2,1.0-1.0/SegmentSteps(_PointCount-2));
    else previous = center;
    if (sample < steps) next = SampleSegment(segment,(sample+1)/(float)steps);
    else if (segment < _PointCount-2)
        next = SampleSegment(segment+1,1.0/SegmentSteps(segment+1));
    else if (_ClosedLoop != 0) next = SampleSegment(0,1.0/SegmentSteps(0));
    else next = center;

    float4 centerCS = TransformWorldToHClip(center);
    float4 previousCS = TransformWorldToHClip(previous);
    float4 nextCS = TransformWorldToHClip(next);
    float2 previousNdc = previousCS.xy / max(abs(previousCS.w),1e-5);
    float2 nextNdc = nextCS.xy / max(abs(nextCS.w),1e-5);
    // Calculate the perpendicular in pixels so aspect ratio does not skew thickness.
    float2 direction = (nextNdc-previousNdc)*_ScreenParams.xy;
    if (dot(direction,direction) < 1e-8) direction = float2(1,0);
    direction = normalize(direction);
    float2 perpendicular = float2(-direction.y,direction.x);
    centerCS.xy += perpendicular * side * (_LinePixelWidth*0.5) * (2.0/_ScreenParams.xy) * centerCS.w;
    output.positionCS = centerCS;
    return output;
}
half4 frag(Varyings input) : SV_Target { return _Color; }
