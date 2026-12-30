#version 330 compatibility
// Shared by every scene. A scene file defines:  vec3 scene(vec2 p)
// p is the pixel position: (0,0) is the middle of the monitor and the height is 1.

layout(location = 0) out vec4 outA;
layout(location = 1) out vec4 outB;

uniform vec2 uRes;
uniform float uTime, uDt;
uniform float uFlow;                         // time that runs faster when the music is louder
uniform float uBass, uMid, uTreble, uLevel;  // about 0..1
uniform float uBeat;                         // jumps to 1 on a kick, then fades
uniform vec2 uMouse, uMouseVel;              // same space as p
uniform float uMouseOn;                      // 1 while the cursor is over the desktop
uniform vec4 uClicks[6];                     // x, y, age in seconds
uniform vec3 uC1, uC2, uC3;                  // palette, from the album cover when there is one
uniform sampler2D uSpec, uWave, uCover, uText, uSimA, uSimB;
uniform float uCoverMix, uTextMix, uFade;
uniform vec2 uTextSize;

#define PI 3.14159265
#define TAU 6.2831853

mat2 rot(float a) { float c = cos(a), s = sin(a); return mat2(c, -s, s, c); }
float hash(vec2 p) { p = fract(p * vec2(123.34, 456.21)); p += dot(p, p + 45.32); return fract(p.x * p.y); }
vec2 hash2(vec2 p) { return vec2(hash(p), hash(p + 17.17)); }

float noise(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
}
float fbm(vec2 p) {
    float s = 0.0, a = 0.5;
    for (int i = 0; i < 5; i++) { s += a * noise(p); p = rot(0.6) * p * 2.03 + 11.3; a *= 0.5; }
    return s;
}

// Loudness of a pitch, 0 = deep bass, 1 = highest treble. age 0 = now, 1 = two seconds ago.
float spec(float x) { return texture(uSpec, vec2(clamp(x, 0.004, 0.996), 0.004)).r; }
float specAt(float x, float age) { return texture(uSpec, vec2(clamp(x, 0.004, 0.996), clamp(age, 0.004, 0.996))).r; }
float wave(float x) { return texture(uWave, vec2(x, 0.5)).r; }

// The three palette colours as one smooth loop.
vec3 pal(float t) {
    t = fract(t) * 3.0;
    if (t < 1.0) return mix(uC1, uC2, smoothstep(0.0, 1.0, t));
    if (t < 2.0) return mix(uC2, uC3, smoothstep(0.0, 1.0, t - 1.0));
    return mix(uC3, uC1, smoothstep(0.0, 1.0, t - 2.0));
}

// Expanding rings from clicks. xy pushes the picture, z is the light on the ring.
vec3 clicks(vec2 p) {
    vec3 r = vec3(0);
    for (int i = 0; i < 6; i++) {
        float age = uClicks[i].z;
        if (age > 2.5) continue;
        vec2 d = p - uClicks[i].xy;
        float l = length(d) + 1e-4, x = (l - age * 0.55) * 16.0;
        float w = exp(-x * x) * exp(-age * 1.9);
        r += vec3(d / l * w * 0.05, w);
    }
    return r;
}

// Song title, bottom centre: clear of the taskbar and of icons kept at the sides.
vec3 title(vec3 c, vec2 p) {
    vec2 size = uTextSize / 1440.0;
    vec2 q = p - vec2(-0.5 * size.x, -0.5 + 0.068);
    vec2 uv = vec2(q.x / size.x, 1.0 - q.y / size.y);
    if (uTextMix > 0.003 && uv.x > 0.0 && uv.x < 1.0 && uv.y > 0.0 && uv.y < 1.0) {
        c *= 1.0 - 0.35 * uTextMix * smoothstep(0.5, 0.15, abs(uv.x - 0.5)) * pow(sin(uv.y * PI), 2.0);
        c = mix(c, vec3(0.97), texture(uText, uv).a * uTextMix * 0.9);
    }
    return c;
}

vec3 finish(vec3 c, vec2 p) {
    c *= 1.0 - 0.38 * smoothstep(0.45, 1.05, length(p * vec2(0.85, 1.0)));
    c = 1.0 - exp(-max(c, 0.0) * 1.35);
    c = title(c, p);
    c += (hash(gl_FragCoord.xy + fract(uTime) * 61.0) - 0.5) / 160.0; // hides banding in dark gradients
    return c * uFade;
}
