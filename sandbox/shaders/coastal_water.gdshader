shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never;
uniform sampler2D coast : filter_linear, repeat_disable;
uniform sampler2D bed_depth : hint_default_black, filter_linear, repeat_disable;
uniform sampler2D sand : source_color, filter_linear_mipmap, repeat_enable;
uniform sampler2D scene_color : hint_screen_texture, filter_linear, repeat_disable;
uniform sampler2D scene_depth : hint_depth_texture, filter_nearest, repeat_disable;
uniform sampler2D fog_mask : filter_linear, repeat_disable;
uniform bool fog_enabled = false;
uniform bool bathymetric = false;
uniform vec2 map_size;
varying vec2 world;

void vertex() {
    world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
}

float view_z(vec2 uv, mat4 inverse_projection) {
    float depth = texture(scene_depth, uv).r;
#if CURRENT_RENDERER == RENDERER_COMPATIBILITY
    vec3 ndc = vec3(uv, depth) * 2.0 - 1.0;
#else
    vec3 ndc = vec3(uv * 2.0 - 1.0, depth);
#endif
    vec4 point = inverse_projection * vec4(ndc, 1.0);
    return point.z / point.w;
}

void fragment() {
    vec2 uv = world / map_size;
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) discard;
    vec4 bank = texture(coast, uv);
    float hard = 1.0 - bank.r - bank.g;
    float grain = sin(world.x * 5.3 + world.y * 4.7) * sin(world.x * 2.7 - world.y * 6.1);
    float distance = (bank.a - 0.5) * 10.0 + grain * mix(0.13, 0.026, hard);
    if (distance < -1.6) discard;

    vec4 mask = fog_enabled ? texture(fog_mask, uv) : vec4(0.0);
    float fog = mask.a;
    // Leave opaque haze on the seabed undisturbed by shoreline refraction.
    if (fog >= 1.0) discard;
    // The screen texture already includes haze on the terrain below the water.
    vec3 haze = OUTPUT_IS_SRGB ? mask.rgb : mask.rgb * mask.rgb;
    vec3 original = texture(scene_color, SCREEN_UV).rgb;
    float sand_edge = sin(world.x * 2.8 + world.y * 1.6) * 0.18 + grain * 0.12;
    float beach = smoothstep(0.08, 0.88, bank.r) * smoothstep(-1.5, -0.38, distance + sand_edge);
    original = mix(original, texture(sand, world * 0.82).rgb * (1.0 - fog) + haze, beach);
    float shore_width = dot(bank.rgb, vec3(0.70, 0.52, 0.25)) + (1.0 - dot(bank.rgb, vec3(1.0))) * 0.35;
    float wet_bank = (1.0 - smoothstep(0.0, shore_width, -distance)) * 0.21;
    vec3 shore = mix(original, haze, wet_bank);
    shore += bank.r * vec3(0.075, 0.076, 0.057) * wet_bank * (1.0 - fog);

    vec2 swell = vec2(0.0);
    if (bathymetric) swell = vec2(sin(world.x * 0.23 + world.y * 0.17 + TIME * 0.28),
                                 cos(world.y * 0.29 - world.x * 0.13 - TIME * 0.19));
    vec2 ripple = vec2(sin(world.x * 2.7 + world.y * 4.2 + TIME * 1.7 + swell.x * 1.5),
                       cos(world.y * 4.3 - world.x * 2.0 - TIME * 1.2 + swell.y * 1.3));
    float crest = sin(world.x * 3.2 + world.y * 1.7 + TIME * 1.05 + ripple.y * 1.25 + swell.x) * 0.65 + ripple.x * 0.35;
    vec2 refracted_uv = SCREEN_UV + ripple * (0.8 / VIEWPORT_SIZE);
    float visible_depth = VERTEX.z - view_z(refracted_uv, INV_PROJECTION_MATRIX);
    vec3 backdrop = visible_depth > 0.0 ? texture(scene_color, refracted_uv).rgb : original;
    float depth = max(distance, 0.0);
    if (bathymetric) depth = texture(bed_depth, uv).r * 5.0;
    float shallow = exp(-0.74 * depth);
    vec3 open_water = vec3(0.064, 0.28, 0.34);
    if (bathymetric) open_water = mix(vec3(0.037, 0.23, 0.31), vec3(0.019, 0.094, 0.18), smoothstep(2.0, 4.8, depth));
    vec3 bank_water = vec3(0.12, 0.40, 0.38) + vec3(0.12, 0.05, -0.03) * bank.r
                     + vec3(0.04, -0.038, -0.064) * bank.g;
    vec3 water = mix(open_water, bank_water, shallow);
    water += vec3(0.021, 0.035, 0.030) * (crest * 0.5 + 0.5);
    float bed = mix(0.09, 0.52, shallow);
    if (bathymetric) {
        vec2 bed_uv = world * 2.6 + ripple * 0.23;
        float rays = sin(bed_uv.x + bed_uv.y * 0.58 + TIME * 0.61)
                   + sin(bed_uv.y - bed_uv.x * 0.67 - TIME * 0.53);
        float caustics = pow(1.0 - clamp(abs(rays) * 1.65, 0.0, 1.0), 4.0);
        backdrop += vec3(0.15, 0.21, 0.17) * caustics * exp(-1.35 * depth) * smoothstep(0.15, 0.65, distance) * (1.0 - fog);
        water += vec3(0.035, 0.050, 0.053) * smoothstep(0.57, 0.96, crest);
        bed = mix(0.035, 0.61, shallow);
    }
    water = mix(water * (1.0 - fog) + haze, backdrop, bed);
    float foam_band = 1.0 - smoothstep(0.045, 0.15, abs(distance - 0.15 - ripple.x * 0.05));
    float foam = foam_band * smoothstep(-0.20, 0.72, crest) * (0.28 + bank.b * 0.20);
    water = mix(water, vec3(0.67, 0.79, 0.71) * (1.0 - fog) + haze, foam);
    ALBEDO = mix(shore, water, smoothstep(-0.13, 0.17, distance));
}
