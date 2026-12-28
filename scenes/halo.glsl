// Halo: the album cover inside a ring of light, with ribbons of sound drifting through smoke.
// Mouse: the ring bends toward the cursor and the smoke glows under it. Click: a ripple.

vec3 scene(vec2 p) {
    vec3 ck = clicks(p);
    p -= ck.xy;
    vec2 m = uMouse * uMouseOn;
    float md = length(p - uMouse);
    float glow = exp(-md * md * 14.0) * uMouseOn;

    // Smoke
    vec2 q = p * 1.5 + m * 0.10;
    vec2 w = vec2(fbm(q + uFlow * 0.10), fbm(q + vec2(5.2, 1.3) - uFlow * 0.08));
    float f = fbm(q + 2.2 * w + vec2(uFlow * 0.05, 0));
    float d = smoothstep(0.24, 0.80, f);
    vec3 c = uC1 * 0.05 + mix(uC1 * 0.55, uC2 * 0.75, d) * d * (0.50 + 0.75 * uLevel);
    c += uC3 * pow(d, 3.0) * 0.8 * (0.3 + uBass);
    c += pal(f + uTime * 0.02) * glow * (0.10 + 0.5 * d);

    // Ribbons, each following its own part of the spectrum
    float edge = smoothstep(0.98, 0.25, abs(p.x));
    for (int i = 0; i < 5; i++) {
        float k = float(i), band = (k + 0.5) / 5.0;
        float amp = 0.035 + 0.16 * spec(band * 0.8);
        float y = sin(p.x * (2.2 + k * 0.55) + uFlow * (0.7 + k * 0.13) + k * 1.7) * amp
                + sin(p.x * (5.0 + k) - uFlow * 0.9 + k) * amp * 0.35
                + wave(clamp(p.x * 0.5 + 0.5, 0.0, 1.0)) * 0.022 * (k + 1.0) * edge;
        y += (uMouse.y - y) * exp(-pow((p.x - uMouse.x) * 4.0, 2.0)) * 0.35 * uMouseOn;
        float l = abs(p.y - y * edge);
        c += pal(band * 0.7 + uTime * 0.015) * edge * (0.0013 / (l + 0.0012) * 0.55 + exp(-l * 22.0) * 0.09) * (0.35 + 1.1 * spec(band * 0.8));
    }

    // Ring
    vec2 o = p - m * 0.035;
    float r = length(o), a = atan(o.x, -o.y);                 // bass at the bottom, treble at the top
    float R = 0.205 + 0.022 * uBass + 0.012 * uBeat;
    float pull = exp(-pow(length(o / max(r, 1e-4) * R - (uMouse - m * 0.035)) * 7.0, 2.0)) * uMouseOn;
    const float BARS = 168.0;
    float id = (floor(a / TAU * BARS) + 0.5) / BARS;
    float v = spec(abs(id) * 1.9);
    float len = min(0.006 + 0.19 * pow(v, 1.4) * (1.0 + 0.15 * uBeat) + 0.05 * pull, 0.27);
    float across = abs(fract(a / TAU * BARS) - 0.5) / BARS * TAU * r;
    float px = 1.2 / uRes.y;
    float start = R + 0.014;
    float bar = smoothstep(px, -px, across - 0.0021) * smoothstep(-px, px, r - start) * smoothstep(px, -px, r - start - len);
    vec3 rc = pal(abs(id) * 0.9 + uTime * 0.02);

    c *= mix(0.22, 1.0, smoothstep(R - 0.004, R + 0.16, r));  // darken behind the ring so it reads
    c += rc * bar * (1.1 + 1.6 * v);
    c += rc * exp(-abs(r - start) * 20.0) * (0.06 + 0.30 * v + 0.25 * uBeat) * smoothstep(R - 0.01, R + 0.02, r);

    // Cover, or a dark lens when there is none
    float inside = smoothstep(px, -px, r - R);
    vec2 cu = o / (R * 2.0) * rot(uTime * 0.04) + 0.5;
    vec3 art = texture(uCover, vec2(cu.x, 1.0 - cu.y)).rgb;
    vec3 lens = pal(f * 0.8 + uTime * 0.03) * (0.05 + 0.5 * pow(d, 2.0) + 0.35 * uBass * exp(-r * r * 60.0));
    vec3 disc = mix(lens, pow(art, vec3(1.35)) * (1.0 + 0.25 * uBeat), uCoverMix);
    c = mix(c, disc, inside);
    c += rc * smoothstep(px * 2.2, 0.0, abs(r - R)) * 0.9;

    // Sparks thrown off by the treble
    vec2 g = vec2(a * 9.0, r * 16.0 - uFlow * 1.6), gi = floor(g);
    vec2 h = hash2(gi);
    float s = length((fract(g) - 0.2 - 0.6 * h) * vec2(r * 16.0 / 9.0, 1.0));
    c += rc * smoothstep(0.075, 0.0, s) * step(0.72, h.x) * smoothstep(R + 0.05, R + 0.12, r) * smoothstep(0.62, 0.3, r) * uTreble * 2.4;

    return c + pal(uTime * 0.05) * ck.z * 0.35;
}
