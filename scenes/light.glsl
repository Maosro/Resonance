// Light mode: a scene is drawn at half size, and this enlarges it (it is in uSimA). The song title goes on
// top at full size, so it stays sharp. The lyrics and the queue circle are drawn after this, at full size too.
void main() {
    vec2 p = (gl_FragCoord.xy - 0.5 * uRes) / uRes.y;
    vec3 c = title(texture(uSimA, gl_FragCoord.xy / uRes).rgb, p);
    c += (hash(gl_FragCoord.xy + fract(uTime) * 61.0) - 0.5) / 160.0;
    outA = vec4(c * uFade, 1.0);
}
