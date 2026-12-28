// Ink: a real liquid simulation (ink.sim.glsl) that the music stirs.
// Mouse: drag through it. Click: drop ink.

float lum(vec2 uv) { return dot(texture(uSimB, uv).rgb, vec3(0.4, 0.4, 0.4)); }

vec3 scene(vec2 p) {
    vec2 uv = p * vec2(uRes.y / uRes.x, 1.0) + 0.5;
    vec2 e = vec2(uRes.y / uRes.x, 1.0) / 600.0;
    vec3 ink = texture(uSimB, uv).rgb;

    // Light it like a glossy surface
    float gx = lum(uv + vec2(e.x, 0)) - lum(uv - vec2(e.x, 0)), gy = lum(uv + vec2(0, e.y)) - lum(uv - vec2(0, e.y));
    vec3 n = normalize(vec3(-gx, -gy, 0.22));
    vec3 light = normalize(vec3(mix(vec2(-0.4, 0.6), (uMouse - p) * 1.6, 0.6 * uMouseOn), 0.75));
    float diff = max(dot(n, light), 0.0);
    float shine = pow(max(dot(reflect(-light, n), vec3(0, 0, 1)), 0.0), 26.0);
    float body = smoothstep(0.02, 0.5, dot(ink, vec3(0.4)));

    vec3 c = ink * (0.25 + 0.75 * diff * diff) * (0.70 + 0.45 * uLevel);
    c += shine * body * mix(vec3(1), pal(uTime * 0.02), 0.4) * (0.16 + 0.35 * uTreble);
    c += uC1 * 0.030 * (1.0 + uBass) * (1.0 - length(p) * 0.7);
    return c;
}
