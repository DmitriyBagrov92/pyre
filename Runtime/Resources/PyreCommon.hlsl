#ifndef PYRE_COMMON
#define PYRE_COMMON
// Glow of burning soot by its heat: 0 just visible, 1 white-yellow. Linear, HDR.
float3 PyreGlow(float t)
{
    t = saturate(t);
    float3 c = float3(1.0, 0.10 + 0.62 * t * t + 0.12 * t, 0.012 + 0.34 * t * t * t * t);
    return c * (1.1 * t * smoothstep(0, 0.12, t) + 7.5 * t * t * t);
}
#endif
