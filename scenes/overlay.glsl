// Drawn over the scene on the monitors that show lyrics or the queue. Output is colour with see-through (premultiplied).

uniform sampler2D uLyric, uRows;
uniform float uGlowSteps;                      // samples for the glow of new words; fewer in light mode
uniform float uLyricOn, uWord, uSince, uLeft;   // word progress 0..1, seconds since the line began and until it ends
uniform vec2 uLyricAt;
uniform float uLyricSize, uRowLit[6];          // rows of the queue light up under the mouse
uniform float uReveal, uFloor, uButtonsOn, uPlaying;
uniform vec3 uButtons, uPressed;                // first button and the gap between them; light after a click
uniform sampler2D uClock, uVolText;
uniform float uVolOn, uVol, uMuted, uVolLit;
uniform vec3 uVolAt;                            // speaker, start of the track, length of the track
uniform float uKnob;                            // 1 while the mouse is on the progress ring
uniform float uQueueOn, uCount, uShift, uProgress;

vec4 over(vec4 top, vec4 below) { return top + below * (1.0 - top.a); }

// The palette colour at full strength. A grey cover has no colour to show, so it gets a warm gold.
vec3 vivid(vec3 c) {
    float hi = max(c.r, max(c.g, c.b)), lo = min(c.r, min(c.g, c.b));
    float colour = smoothstep(0.12, 0.35, (hi - lo) / max(hi, 0.01));
    c /= max(hi, 0.01);
    c = clamp(mix(vec3(dot(c, vec3(0.3, 0.6, 0.1))), c, 1.45), 0.0, 1.0);
    return mix(vec3(1.0, 0.70, 0.26), mix(c, vec3(1), 0.08), colour);
}
// How visible the lettering is at a point, counting only words that have been sung
float shown(vec2 uv) {
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) return 0.0;
    vec4 t = texture(uLyric, uv);
    return t.a * smoothstep(0.0, 0.10, (uWord - t.r) * uReveal);
}

vec4 lyric(vec2 p) {
    float gone = smoothstep(0.0, 0.28, uLeft), born = 1.0 - exp(-uSince * 7.0);
    vec2 q = p - uLyricAt + (uMouse * uMouseOn) * 0.012;
    float shade = exp(-dot(q * vec2(1.25, 2.6), q * vec2(1.25, 2.6)) * 3.0) * 0.55 * gone * min(uSince * 3.0, 1.0);
    vec4 o = vec4(0, 0, 0, shade);
    q /= (0.90 + 0.10 * born) * (1.0 + 0.012 * uBeat) * (1.0 + 0.10 * (1.0 - gone));
    vec2 uv = q / (vec2(1700.0, 760.0) / 1440.0 * uLyricSize) + 0.5;
    uv.y = 1.0 - uv.y;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) return o;
    vec4 t = texture(uLyric, uv);
    float age = (uWord - t.r) * uReveal, on = smoothstep(0.0, 0.10, age); // in seconds
    vec3 hot = vivid(uC2), cool = vivid(uC3), third = vivid(uC1) * 0.85; // new words in one cover colour, echoes in the others

    // On a kick the words throw off two coloured copies of themselves, which spread and fade
    vec2 m = uv - 0.5;
    float kick = uBeat, far = 1.0 - kick; // kick falls from 1 to 0, so the copies travel outward as it fades
    float e1 = shown(m / (1.020 + 0.050 * far) + 0.5), e2 = shown(m / (1.045 + 0.115 * far) + 0.5);
    float a1 = e1 * gone * (0.10 + 0.70 * kick), a2 = e2 * gone * 0.50 * kick;
    o = over(vec4(third * a2, a2), o);
    o = over(vec4(cool * a1, a1), o);

    // A new word lands in full colour with a glow around it, then settles to white. Kicks tint all the words a little.
    float glow = 0.0;
    for (int i = 0; i < 24; i++) {
        if (float(i) >= uGlowSteps) break;
        float an = float(i) * 2.39996, r = 0.0022 * sqrt((float(i) + 0.5) * 24.0 / uGlowSteps);
        vec4 g = texture(uLyric, uv + vec2(cos(an), sin(an) * 2.24) * r);
        float ga = (uWord - g.r) * uReveal;
        glow += g.a * smoothstep(0.0, 0.10, ga) * exp(-max(ga - 0.135, 0.0) * 2.44);
    }
    glow = min(glow / uGlowSteps * 1.3, 1.0) * gone * 0.75;
    o = over(vec4(hot * glow, glow * 0.7), o);
    float flash = exp(-max(age - 0.135, 0.0) * 1.89);
    vec3 ink = mix(vec3(0.97), hot, clamp(max(flash, 0.40 * kick), 0.0, 1.0));
    float a = t.a * on * gone;
    return over(vec4(ink * a, a), o);
}

vec4 queue(vec2 p) {
    vec2 c = vec2(0.5 * uRes.x / uRes.y - 0.186, uFloor + 0.186) - (uMouse * uMouseOn) * 0.006; // snug in the corner
    float R = 0.150 + 0.006 * uBass, r = length(p - c), px = 1.5 / uRes.y;
    vec2 o = (p - c) / R;

    vec4 res = vec4(0, 0, 0, 0.62 * exp(-pow(length((p - c - vec2(-0.16, 0.05)) * vec2(0.8, 1.1)) * 2.6, 2.0)));
    // Light around the circle, in the cover's colours
    float glow = exp(-max(r - R, 0.0) * (26.0 - 10.0 * uBass)) * (0.35 + 0.55 * uBeat + 0.30 * uBass);
    res = over(vec4(mix(uC1, uC2, 0.5 + 0.5 * o.y) * glow, glow * 0.4), res);

    if (r < R + px) { // the cover, bulging like a glass ball
        float z = sqrt(max(1.0 - dot(o, o), 0.0));
        vec2 uv = o * (0.72 + 0.28 * (1.0 - z)) * 0.5 * rot(uTime * 0.04) + 0.5; // turns together with the cover in halo.glsl
        vec3 art = texture(uCover, vec2(uv.x, 1.0 - uv.y)).rgb;
        art *= 0.42 + 0.68 * z;
        art += pow(1.0 - z, 3.0) * mix(uC2, uC3, 0.5) * 0.55;
        art += vec3(1) * pow(max(dot(normalize(vec3(o, z)), normalize(vec3(-0.45, 0.65, 0.65))), 0.0), 40.0) * 0.30;
        float a = smoothstep(px, -px, r - R);
        res = over(vec4(art * a, a), res);
    }
    if (r < R + 0.25) { // further out nothing of these can be seen
    // The time, low on the ball; a little bigger while moving through the song
    vec2 tq = (p - c - vec2(0.0, -0.092)) / (1.0 + 0.28 * uKnob);
    float dark = 0.62 * exp(-dot(tq * vec2(11.0, 26.0), tq * vec2(11.0, 26.0))) * smoothstep(R, R - 0.02, r);
    res = over(vec4(0, 0, 0, dark), res);
    vec2 tuv = tq / (vec2(360.0, 64.0) / 1440.0 * 0.78) + 0.5;
    if (tuv.x > 0.0 && tuv.x < 1.0 && tuv.y > 0.0 && tuv.y < 1.0) { float ta = texture(uClock, vec2(tuv.x, 1.0 - tuv.y)).a * 0.95; res = over(vec4(vec3(ta), ta), res); }

    // How far the song is
    float ring = smoothstep(px, 0.0, abs(r - R - 0.012) - mix(0.0016, 0.0026, uKnob));
    float ang = fract(atan(p.x - c.x, p.y - c.y) / TAU);
    float done = step(ang, uProgress), ra = ring * (0.16 + 0.74 * done);
    res = over(vec4(mix(vec3(1), uC3, 0.6 * done) * ra, ra), res);
    // The handle: drag it to move through the song
    float kd = length(p - c - vec2(sin(uProgress * TAU), cos(uProgress * TAU)) * (R + 0.012)), kr = mix(0.0068, 0.0110, uKnob);
    float kg = exp(-max(kd - kr, 0.0) * 110.0) * (0.35 + 0.45 * uKnob), ka = smoothstep(px, -px, kd - kr);
    res = over(vec4(mix(uC3, vec3(1), 0.3) * kg, kg * 0.6), res);
    res = over(vec4(vec3(ka), ka), res);
    }

    // Songs fan out to the left. Each row leans away from the next, so long titles never meet.
    if (p.x < c.x - 0.82 || p.y > c.y + 0.50) return res; // beyond the longest row
    for (int i = 0; i < 6; i++) {
        float n = float(i) + uShift;
        if (float(i) >= uCount || n > 6.0) continue;
        float s = mix(0.94, 0.62, clamp(n / 5.0, 0.0, 1.0)); // the row places are also in Renderer.cs (RowAt)
        float y = 0.186 - 0.0745 * n + 0.0020 * n * n;
        float x = -sqrt(max(0.0462 - y * y, 0.0));                // hug the circle
        vec2 at = c + vec2(x, y);
        float tilt = 0.36 - 0.105 * n;
        vec2 dir = vec2(-cos(tilt), sin(tilt)), up = vec2(sin(tilt), cos(tilt));
        float near = uRowLit[i];
        vec2 q = vec2(dot(p - at, dir), dot(p - at, up)) + vec2(-0.012 * near, 0.0);
        vec2 size = vec2(820.0, 120.0) / 1440.0 * s;
        vec2 uv = vec2(1.0 - q.x / size.x, q.y / size.y + 0.5);
        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) continue;
        vec4 t = texture(uRows, vec2(uv.x, (float(i) + clamp(1.0 - uv.y, 0.005, 0.995)) / 6.0));
        float al = t.a * mix(clamp(1.0 - n * 0.14, 0.25, 1.0), 1.0, near) * smoothstep(6.0, 5.0, n);
        res = over(vec4(mix(t.rgb, t.rgb * vivid(uC2), 0.55 * near * step(uv.x, 0.885) * step(1.0, float(i))) * al, al), res);
    }
    return res;
}

float tri(vec2 q, float r) { // exact distance to a triangle pointing right
    vec2 p = vec2(abs(q.y) - r, q.x + r / 1.7320508);
    if (p.x + 1.7320508 * p.y > 0.0) p = vec2(p.x - 1.7320508 * p.y, -1.7320508 * p.x - p.y) * 0.5;
    p.x -= clamp(p.x, -2.0 * r, 0.0);
    return -length(p) * sign(p.y);
}
float bar(vec2 q, vec2 b) { vec2 d = abs(q) - b; return length(max(d, 0.0)) + min(max(d.x, d.y), 0.0); }

// Previous, play or pause, next: soft rounded shapes, faint until the mouse comes close
vec4 buttons(vec2 p) {
    vec4 res = vec4(0);
    if (abs(p.y - uButtons.y) > 0.12 || p.x > uButtons.x + 2.0 * uButtons.z + 0.12) return res; // too far to see any of it
    float px = 1.1 / uRes.y;
    for (int i = 0; i < 3; i++) {
        vec2 c = uButtons.xy + vec2(uButtons.z * float(i), 0.0), q = p - c;
        float far = length(uMouse - c), near = exp(-far * far * 70.0) * uMouseOn, hover = smoothstep(0.042, 0.030, far) * uMouseOn;
        float hit = uPressed[i], lit = clamp(near * 0.7 + hover * 0.3 + hit, 0.0, 1.0);
        q /= 1.0 + 0.16 * hover - 0.20 * hit * hit;
        float d;
        if (i == 1) {
            float play = tri(q + vec2(0.0010, 0), 0.0135) - 0.0050;
            float pause = bar(vec2(abs(q.x) - 0.0082, q.y), vec2(0.0005, 0.0120)) - 0.0042;
            d = mix(play, pause, smoothstep(0.0, 1.0, uPlaying));
        } else {
            q.x *= i == 0 ? -1.0 : 1.0;
            float body = tri(q + vec2(0.0042, 0), 0.0098) - 0.0042, stop = bar(q - vec2(0.0128, 0), vec2(0.0001, 0.0098)) - 0.0028;
            d = min(body, stop);
        }
        vec3 tint = mix(vec3(1), min(pal(0.35 + float(i) * 0.2) * 1.2 + 0.25, vec3(1)), 0.6 * lit);
        float icon = smoothstep(px, -px, d) * mix(0.34, 1.0, lit);
        float glow = exp(-max(d, 0.0) * 85.0) * lit * 0.45, shade = exp(-max(d, 0.0) * 120.0) * 0.30;
        res = over(vec4(tint * glow, max(shade, glow * 0.6)), res);
        res = over(vec4(tint * icon, icon), res);
    }
    return res;
}

// A piece of a circle facing right, with round ends
float arc(vec2 q, float r, float w) {
    q.y = abs(q.y);
    const vec2 end = vec2(0.777, 0.629); // 39 degrees either way
    return (q.y * end.x < q.x * end.y ? abs(length(q) - r) : length(q - end * r)) - w;
}

// Volume: a speaker to click for mute, and a track to drag
vec4 volume(vec2 p) {
    float px = 1.1 / uRes.y, lit = uVolLit, y = uButtons.y;
    if (abs(p.y - y) > 0.12 || p.x < uVolAt.x - 0.14 || p.x > uVolAt.y + uVolAt.z + 0.20) return vec4(0);
    vec3 hot = vivid(uC2);
    vec2 q = p - vec2(uVolAt.x, y);
    float d = min(bar(q + vec2(0.0098, 0), vec2(0.0030, 0.0036)) - 0.0018, tri(vec2(-(q.x + 0.0012), q.y), 0.0088) - 0.0024);
    // Two waves, the outer one only when loud; a cross when muted
    vec2 w = q - vec2(0.0015, 0);
    float near = arc(w, 0.0128, 0.0014), far = arc(w, 0.0188, 0.0014);
    float waves = max(smoothstep(px, -px, near) * smoothstep(0.0, 0.06, uVol), smoothstep(px, -px, far) * smoothstep(0.42, 0.55, uVol)) * (1.0 - uMuted);
    vec2 k = rot(0.7853982) * (q - vec2(0.0160, 0));
    float cross_ = smoothstep(px, -px, min(bar(k, vec2(0.0058, 0.0001)), bar(k, vec2(0.0001, 0.0058))) - 0.0013) * uMuted;
    float icon = max(max(smoothstep(px, -px, d), waves), cross_) * mix(0.34, 1.0, lit);
    vec4 res = vec4(0, 0, 0, exp(-max(d, 0.0) * 120.0) * 0.30);
    res = over(vec4(mix(vec3(1), hot, 0.35 * lit) * icon, icon), res);

    vec2 t = p - vec2(uVolAt.y, y);
    float L = uVolAt.z, at = L * uVol, h = mix(0.0011, 0.0019, lit);
    float track = bar(t - vec2(L * 0.5, 0), vec2(L * 0.5, 0.0001)) - h, done = bar(t - vec2(at * 0.5, 0), vec2(at * 0.5, 0.0001)) - h;
    float ta = smoothstep(px, -px, track) * mix(0.15, 0.32, lit), da = smoothstep(px, -px, done) * mix(0.40, 1.0, lit) * (1.0 - 0.6 * uMuted);
    float knob = length(t - vec2(at, 0)), kr = mix(0.0050, 0.0088, lit), ka = smoothstep(px, -px, knob - kr) * mix(0.55, 1.0, lit);
    float glow = exp(-max(knob - kr, 0.0) * 110.0) * 0.65 * lit;
    res = over(vec4(0, 0, 0, exp(-max(track, 0.0) * 120.0) * 0.25), res);
    res = over(vec4(vec3(ta), ta), res);
    res = over(vec4(mix(vec3(1), hot, lit) * da, da), res);
    res = over(vec4(hot * glow, glow * 0.6), res);
    res = over(vec4(vec3(ka), ka), res);
    // The number, only while the mouse is close
    vec2 uv = (t - vec2(L + 0.018, 0)) / (vec2(360.0, 64.0) / 1440.0 * 0.62) + vec2(0.0, 0.5);
    if (uv.x > 0.0 && uv.x < 1.0 && uv.y > 0.0 && uv.y < 1.0) { float a = texture(uVolText, vec2(uv.x, 1.0 - uv.y)).a * smoothstep(0.5, 1.0, lit); res = over(vec4(vec3(a), a), res); }
    return res;
}

void main() {
    vec2 p = (gl_FragCoord.xy - 0.5 * uRes) / uRes.y;
    vec4 o = vec4(0);
    if (uLyricOn > 0.003) o = lyric(p) * uLyricOn;
    if (uQueueOn > 0.003) o = over(queue(p) * uQueueOn, o);
    if (uButtonsOn > 0.003) o = over(buttons(p) * uButtonsOn, o);
    if (uVolOn > 0.5) o = over(volume(p), o);
    outA = o * uFade;
}
