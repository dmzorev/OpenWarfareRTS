// GroundTracks packs eight nearby strip addresses per bin, then two texels per strip.
// Evaluate the tread analytically so detail survives zooming and follows sloping ground.
uniform sampler2D track_data : filter_nearest, repeat_disable;
uniform vec4 track_grid = vec4(0.0); // columns, bin size, match seconds, lifetime
uniform float sandy_ground : hint_range(0.0, 1.0) = 0.0;

vec4 track_fetch(int index) {
    return texelFetch(track_data, ivec2(index % 512, index / 512), 0);
}

// X depression, Y narrow lip of displaced earth. Take the strongest impression at
// intersections so traffic never burns a black line into the ground.
vec2 tread_profile(vec2 p, float pixel, float lifetime) {
    ivec2 cell = ivec2(floor(p / track_grid.y));
    int offset = 2 * (cell.y * int(track_grid.x) + cell.x);
    vec2 result = vec2(0.0);
    for (int row = 0; row < 2; row++) {
        vec4 ids = track_fetch(offset + row);
        for (int j = 0; j < 4; j++) {
            int id = int(ids[j]);
            if (id == 0) return result;
            vec4 segment = track_fetch(id);
            vec4 mark = track_fetch(id + 1);
            vec2 axis = segment.zw - segment.xy;
            float len = length(axis);
            axis /= len;
            vec2 delta = p - segment.xy;
            float travel = dot(delta, axis);
            float across = dot(delta, vec2(axis.y, -axis.x));
            float width = abs(mark.x);
            float edge = max(0.0, max(-travel, travel - len));
            float dist = length(vec2(across, edge * 1.65)) / width;
            float fade = 1.0 - smoothstep(0.15, 1.0, (track_grid.z - mark.z) / lifetime);
            if (dist > 0.82 || fade <= 0.0) continue;
            float aa = min(0.24, pixel / width * 0.55);
            float core = 1.0 - smoothstep(0.41 - aa, 0.51 + aa, dist);
            float lip = 1.0 - smoothstep(0.02, 0.13 + aa, abs(dist - 0.56));
            float pitch = width * 0.64;
            float phase = (mark.y + travel) / pitch;
            float side = abs(across) / width;
            bool tyre = mark.x < 0.0;
            // Tyres leave swept V-shaped lugs with two fine circumferential grooves.
            // Steel links have broad transverse bars and a recessed centre pad.
            phase += tyre ? side * 1.18 : smoothstep(0.23, 0.34, side) * 0.13;
            float bar = abs(fract(phase) - 0.5);
            float tread = 1.0 - smoothstep(0.13 - aa, (tyre ? 0.32 : 0.42) + aa, bar);
            float groove = 1.0 - smoothstep(0.018, 0.065 + aa, abs(side - 0.17));
            float cut = tyre ? (0.32 + 0.62 * tread) * (1.0 - 0.61 * groove)
                             : 0.41 + 0.57 * tread - 0.12 * (1.0 - smoothstep(0.13, 0.21, side));
            cut = mix(cut, tyre ? 0.50 : 0.69, smoothstep(0.14, 0.55, pixel / pitch));
            result = max(result, vec2(core * cut, lip * (1.0 - core)) * fade);
        }
    }
    return result;
}

void impress_ground(vec2 p, vec2 extent, vec3 shore, float moisture, float loose_soil,
                    vec2 grain, inout vec3 base, inout float height, inout float rough) {
    float pixel = max(length(dFdx(p)), length(dFdy(p)));
    if (track_grid.x == 0.0 || loose_soil <= 0.0 || pixel > 0.19 ||
        any(lessThan(p, vec2(0.0))) || any(greaterThanEqual(p, extent))) return;

    float sand = max(sandy_ground, shore.x);
    float damp = max(smoothstep(0.28, 0.82, moisture), shore.y);
    float softness = clamp(0.35 + 0.38 * damp + 0.36 * sand + 0.27 * shore.y, 0.0, 1.0);
    float life = track_grid.w * (0.43 + 0.57 * softness);
    // Let individual stones and soil grains interrupt the lip and soften the outline.
    vec2 mark = tread_profile(p + (grain - 0.48) * 0.045, pixel, life);
    mark *= loose_soil * softness * (1.0 - shore.z) * (1.0 - smoothstep(0.08, 0.19, pixel));
    mark *= clamp(0.94 + (grain - 0.48) * vec2(2.6, 3.2), 0.28, 1.2);
    float gain = OUTPUT_IS_SRGB ? 0.55 : 1.0;
    base *= 1.0 + gain * ((0.22 + 0.15 * sand) * mark.y - vec3(0.72, 0.77, 0.79) * mark.x);
    height += 0.007 * mark.y - 0.017 * mark.x;
    rough = mix(rough, 0.75 - 0.34 * damp, mark.x);
}
