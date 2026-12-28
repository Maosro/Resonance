// Ink, the liquid itself. Runs before ink.glsl on a small grid, several passes per frame:
//   uPass 0: move the liquid and add the music and mouse     1: measure where it is being squeezed
//   uPass 2: work out the pressure (repeated)                3: apply it, so the liquid swirls instead of piling up
// uSimA: velocity in cells per step (xy), pressure (z), squeeze (w).   uSimB: ink colour (rgb).

uniform int uPass;

void main() {
    vec2 e = 1.0 / uRes, uv = gl_FragCoord.xy * e;
    vec4 L = texture(uSimA, uv - vec2(e.x, 0)), R = texture(uSimA, uv + vec2(e.x, 0));
    vec4 B = texture(uSimA, uv - vec2(0, e.y)), T = texture(uSimA, uv + vec2(0, e.y));
    vec4 a = texture(uSimA, uv);
    outB = texture(uSimB, uv);

    if (uPass == 1) { a.w = 0.5 * (R.x - L.x + T.y - B.y); a.z *= 0.8; outA = a; return; }
    if (uPass == 2) { a.z = 0.25 * (L.z + R.z + B.z + T.z - a.w); outA = a; return; }
    if (uPass == 3) { a.xy -= 0.5 * vec2(R.z - L.z, T.z - B.z); outA = a; return; }

    vec2 p = (gl_FragCoord.xy - 0.5 * uRes) / uRes.y;
    float k60 = uDt * 60.0, cells = uRes.y / 480.0;
    vec2 back = uv - a.xy * k60 * e;
    vec2 v = texture(uSimA, back).xy;
    vec3 ink = texture(uSimB, back).rgb;

    // Keep small swirls alive
    float d = 2.0;
    #define VEL(o) texture(uSimA, uv + (o) * e).xy
    #define CURL(o) (VEL((o) + vec2(1, 0)).y - VEL((o) - vec2(1, 0)).y - VEL((o) + vec2(0, 1)).x + VEL((o) - vec2(0, 1)).x)
    float w = CURL(vec2(0));
    vec2 n = vec2(abs(CURL(vec2(0, d))) - abs(CURL(vec2(0, -d))), abs(CURL(vec2(-d, 0))) - abs(CURL(vec2(d, 0))));
    v += n / (length(n) + 1e-2) * w * 0.07 * k60;

    // Seven jets circle the middle, one per part of the spectrum
    for (int i = 0; i < 7; i++) {
        float k = float(i), band = (k + 0.4) / 7.0, s = 0.10 + spec(band * 0.85);
        float ang = k / 7.0 * TAU + uTime * 0.17 + 0.5 * sin(uTime * 0.21 + k);
        vec2 at = vec2(cos(ang) * 0.58, sin(ang) * 0.29);
        vec2 dir = rot(1.0 + 0.9 * sin(uFlow * 0.7 + k * 2.0)) * -normalize(at);
        float g = exp(-dot(p - at, p - at) * 900.0);
        v += dir * g * s * (0.7 + 0.8 * uBeat) * 1.7 * cells * k60;
        ink += pal(k / 7.0 + uTime * 0.02) * g * s * 0.20 * k60;
    }
    // Kicks spin the middle, one way and then the other
    float r = length(p) + 1e-4;
    v += vec2(-p.y, p.x) / r * exp(-pow((r - 0.13) * 9.0, 2.0)) * uBeat * uBeat * 0.35 * cells * sign(sin(uTime * 0.9)) * k60;

    // Stir with the mouse
    vec2 md = p - uMouse, mv = uMouseVel * uRes.y / 60.0;
    float mg = exp(-dot(md, md) * 500.0) * uMouseOn;
    v += (clamp(mv, -12.0, 12.0) - v) * mg * min(1.0, length(mv) * 0.3);
    ink += pal(uTime * 0.07) * mg * min(1.0, length(mv) * 0.2) * 0.10 * k60;

    // Clicks drop ink with a twist
    for (int i = 0; i < 6; i++) {
        float age = uClicks[i].z;
        if (age > 0.2) continue;
        vec2 c = p - uClicks[i].xy;
        float g = exp(-dot(c, c) * 500.0);
        v += vec2(-c.y, c.x) * g * 26.0 * cells * k60;
        ink += pal(uTime * 0.3 + float(i) * 0.33) * g * 0.11 * k60;
    }

    vec2 wall = smoothstep(vec2(0.0), e * 6.0, uv) * smoothstep(vec2(0.0), e * 6.0, 1.0 - uv);
    v = clamp(v * wall.x * wall.y * exp(-uDt * 0.35), -14.0, 14.0);
    outA = vec4(v, a.z, 0.0);
    outB = vec4(min(ink * exp(-uDt * 0.42), vec3(2.2)), 1.0);
}
