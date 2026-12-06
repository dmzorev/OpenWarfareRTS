shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never;
uniform sampler2D coast : filter_linear, repeat_disable;
uniform sampler2D fog_mask : filter_nearest, repeat_disable;
uniform bool fog_enabled = false;
uniform vec2 map_size;
uniform int pattern = 0;
varying vec2 world;
varying vec2 patch_uv;

void vertex() {
    world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
    patch_uv = VERTEX.xz + 0.5;
}

void fragment() {
    vec2 uv = world / map_size;
    float coast_distance = texture(coast, uv).a;
    float shore = pattern == 2 ? smoothstep(0.48, 0.515, coast_distance) : smoothstep(0.50, 0.53, coast_distance);
    float sight = fog_enabled ? 1.0 - smoothstep(0.15, 0.60, texture(fog_mask, uv).a) : 1.0;
    float opacity = COLOR.a * shore * sight;
    if (opacity < 0.005) discard;

    if (pattern == 0) {
        float radius = length((patch_uv - 0.5) * 2.0);
        float outward = sin(radius * 28.0 - TIME * 3.4);
        float broken = 0.74 + 0.26 * sin(world.x * 11.9 + world.y * 8.3 + TIME * 1.4);
        float ring = smoothstep(0.50, 0.89, outward) * smoothstep(0.46, 0.64, radius);
        opacity *= ring * (1.0 - smoothstep(0.81, 0.99, radius)) * broken;
        ALBEDO = vec3(0.55, 0.77, 0.76);
    } else if (pattern == 1) {
        float along = patch_uv.y;
        float across = abs(patch_uv.x - 0.5);
        float chop = sin(world.x * 8.6 - world.y * 7.1 + TIME * 2.3);
        float wing = across - (0.075 + 0.31 * along + 0.018 * chop);
        float edge = 1.0 - smoothstep(0.008, 0.052, abs(wing));
        float crest = 0.53 + 0.47 * sin(along * 29.0 - TIME * 5.2 + chop);
        float churn = (1.0 - smoothstep(0.015, 0.14, across)) *
                      (0.30 + 0.70 * smoothstep(0.0, 0.90, crest));
        opacity *= (edge * (0.34 + 0.66 * crest) + 0.33 * churn) *
                   smoothstep(0.0, 0.13, along) * (1.0 - smoothstep(0.31, 1.0, along));
        ALBEDO = vec3(0.77, 0.90, 0.86);
    } else {
        ALBEDO = vec3(0.83, 0.95, 0.93);
    }
    ALPHA = opacity;
}
