// Horizon: mountains made from the last two seconds of the song. New sound rises in front and rolls away.
// Mouse: look around, and the ground lifts under the cursor. Click: a shockwave across the land.

const float FAR = 22.0;
vec3 ro; mat2 tilt, yaw;
vec2 gMouse; float gMouseOn;
vec3 gClick[6];

vec3 ray(vec2 p) {
    vec3 d = normalize(vec3(p.x, p.y, 1.05));
    d.yz = tilt * d.yz; d.xz = yaw * d.xz;
    return d;
}

float height(vec2 g) {
    float x = abs(g.x), side = smoothstep(0.5, 4.5, x);
    float v = specAt(x / 9.0, g.y / FAR);
    float h = v * v * (0.18 + 1.9 * side) * (1.0 - 0.45 * g.y / FAR);
    h += noise(g * vec2(0.8, 0.8) + vec2(0, uTime * 0.25)) * 0.55 * side;
    vec2 d = g - gMouse;
    h += exp(-dot(d, d) * 0.9) * 0.55 * gMouseOn;
    for (int i = 0; i < 6; i++) if (gClick[i].z < 2.5) {
        float w = (length(g - gClick[i].xy) - gClick[i].z * 6.0) * 1.3;
        h += exp(-w * w) * 0.75 * exp(-gClick[i].z * 1.4);
    }
    return h;
}

vec3 sky(vec2 p, vec3 d) {
    float up = max(d.y, 0.0);
    vec3 c = mix(uC1 * 0.34, uC1 * 0.035, smoothstep(0.0, 0.42, up));
    c += uC3 * 0.30 * exp(-up * 15.0) * (0.6 + 0.8 * uBass);

    vec2 g = d.xy / max(d.z, 0.1) * 46.0, gi = floor(g), h = hash2(gi);
    float s = length(fract(g) - 0.2 - 0.6 * h);
    c += vec3(0.9, 0.95, 1.0) * smoothstep(0.07, 0.0, s) * step(0.80, h.y) * (0.25 + 0.75 * h.x)
       * (0.45 + 1.4 * uTreble * (0.5 + 0.5 * sin(uTime * 5.0 + h.x * 40.0))) * smoothstep(0.02, 0.2, up);

    // The sun wears the album cover
    vec2 o = d.xy / max(d.z, 0.1) - vec2(0, 0.205);
    float R = 0.165 + 0.014 * uBass + 0.008 * uBeat, r = length(o), px = 1.5 / uRes.y;
    vec3 sun = mix(uC2, uC3, smoothstep(-R, R, o.y)) * 1.15;
    vec2 cu = o / (2.0 * R) + 0.5;
    sun = mix(sun, pow(texture(uCover, vec2(cu.x, 1.0 - cu.y)).rgb, vec3(1.7)) * 1.1, 0.85 * uCoverMix);
    float y = o.y / R, cut = smoothstep(-0.03, 0.03, abs(fract(y * 5.0 - uTime * 0.12) - 0.5) - 0.5 * clamp(-y * 0.55 - 0.02, 0.0, 1.0) * 0.9);
    cut = y > 0.0 ? 1.0 : cut;
    c += mix(uC2, uC3, 0.6) * exp(-max(r - R, 0.0) * 9.0) * (0.12 + 0.30 * uBass + 0.15 * uBeat);
    return mix(c, sun, smoothstep(px, -px, r - R) * cut);
}

vec3 scene(vec2 p) {
    vec2 m = uMouse * uMouseOn;
    ro = vec3(0, 1.55, -1.2);
    tilt = rot(-0.03 - m.y * 0.05); yaw = rot(-m.x * 0.12);

    vec3 md = ray(uMouse);
    gMouseOn = md.y < -0.02 ? uMouseOn : 0.0;
    gMouse = ro.xz + md.xz * (ro.y / max(-md.y, 0.02));
    for (int i = 0; i < 6; i++) {
        vec3 k = ray(uClicks[i].xy);
        float t = ro.y / max(-k.y, 0.09);
        gClick[i] = vec3(ro.xz + k.xz * t, uClicks[i].z);
    }

    vec3 d = ray(p), c = sky(p, d);
    if (d.y > 0.16) return c;

    float t = 0.9, last = t; bool hit = false;
    for (int i = 0; i < 90; i++) {
        vec3 q = ro + d * t;
        if (q.z > FAR) break;
        float gap = q.y - height(q.xz);
        if (gap < 0.0) { hit = true; break; }
        last = t;
        t += max(0.03 + t * 0.012, gap * 0.42);
    }
    if (!hit && d.y > -0.03) return c;
    for (int i = 0; i < 6; i++) { float mid = 0.5 * (t + last); vec3 q = ro + d * mid; if (q.y < height(q.xz)) t = mid; else last = mid; }

    vec3 q = ro + d * t;
    float h = q.y, e = 0.03;
    vec3 n = normalize(vec3(height(q.xz - vec2(e, 0)) - height(q.xz + vec2(e, 0)), 2.0 * e, height(q.xz - vec2(0, e)) - height(q.xz + vec2(0, e))));

    vec2 g = vec2(q.x, q.z + uTime * 0.8) * 2.0;
    float thin = t * 1.6 / uRes.y;
    vec2 l = abs(fract(g - 0.5) - 0.5) / 2.0;
    vec2 line = smoothstep(vec2(thin * 1.6 + 0.006), vec2(0.0), l) * clamp(0.02 / vec2(thin * 1.6 + 0.004), 0.0, 1.0);
    float grid = max(line.x, line.y);

    vec3 tint = pal(clamp(h * 0.42, 0.0, 0.64));
    vec3 land = uC1 * 0.035 + tint * max(dot(n, normalize(vec3(0, 0.35, 1))), 0.0) * 0.30 + tint * 0.06 * h;
    land += tint * grid * (0.30 + 1.5 * smoothstep(0.1, 1.6, h) + 0.35 * uBeat);
    vec2 mdist = q.xz - gMouse;
    land += pal(uTime * 0.05) * exp(-dot(mdist, mdist) * 0.8) * gMouseOn * (0.10 + grid * 0.7);

    float fog = smoothstep(0.35, 1.0, q.z / FAR);
    return mix(land, uC3 * 0.30 * (0.6 + 0.8 * uBass) + uC1 * 0.34, fog);
}
