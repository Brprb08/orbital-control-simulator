#ifndef ORBITAL_EARTH_LIMB_INCLUDED
#define ORBITAL_EARTH_LIMB_INCLUDED

// Both the terrain and the sky evaluate the same ray. Use a point on
// the ray near Earth to retain precision even from a distant camera.
half4 EarthLimb(float3 positionWS, float3 view, float3 sun)
{
    float3 center = TransformObjectToWorld(float3(0, 0, 0));
    float3 camera = (_WorldSpaceCameraPos - center) / _PlanetRadius;
    float3 relative = (positionWS - center) / _PlanetRadius;
    // Convert to equatorial radii, including the WGS84 polar flattening.
    float3 scale = float3(1, 1.00336409, 1);
    float3 direction = normalize(view * scale);
    float3 foot = relative * scale;
    foot -= direction * dot(foot, direction);
    float r = length(foot);
    float3 normal = normalize(foot + direction * sqrt(saturate(1.0 - r * r)));
    half altitude = dot(normal, sun);
    half daylight = smoothstep(-0.16, 0.25, altitude);

    // A wider haze over the surface and a thin falloff into space.
    // Keep a subpixel edge when the entire planet is only a few pixels.
    float width = max(0.0032, min(0.022, 0.55 * fwidth(r)));
    half rim = exp2(-max((r - 1.0) / width, (1.0 - r) / 0.021));
    half air = exp2(-abs(r - 1.0) / (r < 1.0 ? 0.15 : 0.012));
    half opacity = _Strength * (rim + 0.12 * air) * lerp(0.16, 1.0, daylight);
    half3 blue = _LimbColor.rgb * lerp(half3(0.24, 0.36, 0.60), 1.0, rim);
    half dusk = saturate(1 - abs(altitude) * 6);
    blue = lerp(blue, half3(.92, .41, .16), .68 * dusk * rim);
    // Looking outward in low orbit, the closest point of the
    // infinite line is behind the camera. Fade that half-ray.
    opacity *= smoothstep(0, .14, dot(camera, view));
    return half4(blue, opacity);
}

#endif
