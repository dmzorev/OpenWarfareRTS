// The visual apron shares world coordinates and lighting with the playfield.
// Only the inner rim inherits visibility from the closest point on the map.
uniform float backdrop_width = 0.0;

float outside_distance(vec2 p) {
    return backdrop_width > 0.0 ? length(p - clamp(p, vec2(0.0), map_size)) : 0.0;
}

vec4 landscape_fog(vec2 uv, float distance_out, sampler2D pattern) {
    vec4 fog = fog_enabled ? texture(fog_mask, uv) : vec4(0.0);
    if (distance_out > 0.0) {
        float t = distance_out / backdrop_width;
        if (fog_enabled) {
            // Replace the clamped edge texels with clouds, without repeating
            // the silhouettes of revealed areas or extending sight to the horizon.
            vec2 p = uv * map_size;
            vec2 q = mat2(vec2(0.038, 0.021), vec2(-0.021, 0.038)) * p;
            float bank = textureLod(pattern, q, 3.0).r;
            float curl = textureLod(pattern, p * 0.076 + bank * 0.2, 2.5).g;
            float wisp = smoothstep(0.13, 0.87, mix(bank, curl, 0.44));
            vec3 cloud = mix(vec3(0.06, 0.09, 0.12), vec3(0.13, 0.18, 0.22), wisp);
            fog.a = mix(fog.a, 1.0, smoothstep(0.0, 0.38 + 0.21 * wisp, t));
            fog.rgb = mix(fog.rgb, cloud * fog.a, smoothstep(0.0, 0.13, t));
        }
        float mist = 0.32 * smoothstep(0.0, 0.3, t) + 0.60 * smoothstep(0.1, 1.65, t)
                   + 0.08 * smoothstep(1.35, 4.5, t);
        vec3 sky = mix(vec3(0.11, 0.16, 0.18), vec3(0.24, 0.32, 0.36), smoothstep(0.28, 1.8, t));
        // Blend in linear space before the material's emission conversion.
        fog.rgb = sqrt(mix(fog.rgb * fog.rgb, sky * sky, mist));
        fog.a = mix(fog.a, 1.0, mist);
    }
    return fog;
}
