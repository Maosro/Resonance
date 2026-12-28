// Orb: a drop of liquid metal that swells with the bass and bristles with the treble, in a field of dust.
// Mouse: the orb leans toward the cursor and the dust parts around it. Click: a wave through the dust.

vec3 lean;

float map(vec3 q) {
    float l = length(q);
    vec3 n = q / max(l, 1e-4);
    n.xz = rot(uFlow * 0.12) * n.xz;
    float f = uFlow;
    // Slow swell, then finer ripples: smooth waves only, so it stays liquid
    float slow = 0.6 * sin(dot(n, vec3(1.9, 1.3, -0.8)) + f * 0.7) + 0.5 * sin(dot(n, vec3(-1.1, 2.4, 1.7)) - f * 0.5)
               + 0.35 * sin(dot(n, vec3(3.1, -2.2, 2.6)) + f * 0.9);
    float fast = sin(n.x * 9.0 + f + 3.0 * n.z) * sin(n.y * 10.0 - f * 0.9) * sin(n.z * 9.0 + f * 0.7);
    float R = 0.215 + 0.040 * uBass + 0.018 * uBeat;
    float bump = slow * (0.030 + 0.045 * uBass) + fast * (0.004 + 0.024 * uMid);
    // Magnetic-looking spikes, loudest where that pitch is loudest
    vec3 k = abs(sin(n * 11.0 + vec3(0.0, 1.0, 2.0)));
    float spike = pow(k.x * k.y * k.z, 1.6);
    bump += spike * (0.012 * uLevel + 0.055 * uTreble + 0.030 * uBeat);
    n.xz = rot(-uFlow * 0.12) * n.xz;
    bump += pow(max(dot(n, normalize(lean + vec3(0, 0, -1e-3))), 0.0), 5.0) * length(lean) * 0.09;
    return (l - R - bump) * 0.55;
}

vec3 env(vec3 d) { // soft studio lights in the palette colours
    vec3 c = uC1 * 0.10 * (1.0 + d.y);
    c += uC2 * smoothstep(0.35, 1.0, dot(d, normalize(vec3(-0.7, 0.5, -0.4)))) * 1.1;
    c += uC3 * smoothstep(0.55, 1.0, dot(d, normalize(vec3(0.8, 0.25, -0.2)))) * 1.3;
    c += uC1 * smoothstep(0.45, 1.0, dot(d, normalize(vec3(0.1, -0.9, -0.1)))) * 0.9;
    c += vec3(1) * smoothstep(0.93, 1.0, dot(d, normalize(vec3(-0.35, 0.75, -0.6)))) * 0.9;
    return c;
}

vec3 scene(vec2 p) {
    vec3 ck = clicks(p);
    vec2 m = uMouse * uMouseOn;
    float r = length(p);

    vec3 c = uC1 * 0.10 * exp(-r * r * 2.2) * (0.7 + uLevel) + uC1 * 0.012;
    c += mix(uC1, uC2, 0.5) * exp(-max(r - 0.24, 0.0) * 8.0) * (0.05 + 0.30 * uBass + 0.12 * uBeat);

    // Rings pushed outward by the recent bass
    float age = (r - 0.27) / 0.75;
    if (age > 0.0 && age < 1.0) {
        float past = specAt(0.06, age);
        c += pal(age * 0.6) * pow(past, 3.0) * 0.16 * (1.0 - age) * (0.55 + 0.45 * sin(r * 260.0));
    }

    // Dust in three depths
    for (int i = 0; i < 3; i++) {
        float k = float(i), z = 9.0 + k * 7.0;
        vec2 q = p - ck.xy * (2.2 - 0.5 * k);
        vec2 away = q - uMouse;
        q -= away * exp(-dot(away, away) * 26.0) * 0.55 * uMouseOn;
        q = rot(uFlow * (0.055 - 0.013 * k) + 0.5 * specAt(0.1, clamp(r, 0.0, 1.0)) * 0.10) * q * z + k * 7.7;
        vec2 gi = floor(q), h = hash2(gi);
        float v = spec(h.x * 0.95);
        float s = length(fract(q) - 0.25 - 0.5 * h);
        float size = 0.035 + 0.10 * v * v;
        c += pal(h.y) * (smoothstep(size, size * 0.3, s) + exp(-s * 13.0) * 0.16 * v) * (0.22 + 1.5 * v * v) * smoothstep(0.22, 0.42, r);
    }

    // The orb
    lean = vec3(m * 1.4, -0.35) * uMouseOn;
    if (r < 0.60) {
        vec3 ro = vec3(p, -1.0), d = vec3(0, 0, 1);
        float t = 0.35, near = 1.0; bool hit = false;
        for (int i = 0; i < 64; i++) {
            float s = map(ro + d * t);
            near = min(near, s);
            if (s < 0.0008) { hit = true; break; }
            t += s;
            if (t > 1.7) break;
        }
        if (hit) {
            vec3 q = ro + d * t; vec2 e = vec2(0.0022, 0);
            vec3 n = normalize(vec3(map(q + e.xyy) - map(q - e.xyy), map(q + e.yxy) - map(q - e.yxy), map(q + e.yyx) - map(q - e.yyx)));
            float fres = pow(1.0 - max(dot(n, -d), 0.0), 2.6);
            vec3 body = env(reflect(d, n)) * (0.55 + 0.6 * fres);
            body += pal(dot(n, vec3(0.3, 0.45, 0.2)) * 0.5 + 0.35 + uTime * 0.02) * fres * (0.55 + 0.8 * uLevel);
            vec3 l = normalize(vec3(uMouse - p, -0.35));
            body += pal(uTime * 0.05) * pow(max(dot(n, l), 0.0), 7.0) * 0.55 * uMouseOn;
            c = body;
        } else c += mix(uC2, uC3, 0.4) * exp(-near * 60.0) * 0.35;
    }
    return c + pal(uTime * 0.05) * ck.z * 0.25;
}
