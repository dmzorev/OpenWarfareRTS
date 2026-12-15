shader_type spatial;
render_mode diffuse_burley;

uniform sampler2D gravel : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D fog_mask : filter_linear, repeat_disable;
uniform bool fog_enabled = false;
uniform vec2 map_size;
varying vec3 world_position;

// Fallback for ground without terrain_blend.gdshader.
uniform bool overlay = false;
uniform sampler2D soil : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D foundation_mask : hint_default_black, filter_linear, repeat_disable;
uniform bool has_foundations = false;

void vertex() {
    world_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    vec2 p = world_position.xz;
    vec4 chips = texture(gravel, p.yx * 1.36 + world_position.y * 0.32);
    vec3 color;
    if (overlay) {
        vec2 pad = texture(foundation_mask, p / map_size).rg;
        if (!has_foundations || pad.r + (chips.a - 0.5) * 0.75 < 0.51) discard;
        vec3 dust = texture(soil, p * vec2(0.45, 0.37)).rgb;
        color = mix(dust, chips.rgb, clamp(0.35 + chips.a, 0.0, 1.0)) * (OUTPUT_IS_SRGB ? 1.21 : 1.42);
        color *= 1.0 - 0.56 * smoothstep(0.09, 0.58, pad.g);
    } else if (UV.x > 0.5) {
        // Original asphalt, paving and painted stripes. Dust is continuous across the cut cells.
        vec4 dirt = texture(soil, p * 0.54 + world_position.y * 0.27);
        float grit = chips.a - 0.46;
        float dust = smoothstep(0.30, 0.63, dirt.a + grit * 0.32);
        float wear = step(2.5, UV.x) * (0.24 + 0.54 * dust);
        vec3 base = OUTPUT_IS_SRGB ? COLOR.rgb : COLOR.rgb * COLOR.rgb;
        vec3 ash = mix(dirt.rgb, chips.rgb, 0.52);
        vec3 worn = mix(base, ash, 0.10 + dust * 0.41);
        worn = mix(worn, ash * 0.67, wear);
        float contact = texture(foundation_mask, p / map_size).g;
        color = worn * (0.88 + grit * 0.31) * (1.0 - 0.67 * smoothstep(0.09, 0.58, contact));
    } else {
        float grain = (OUTPUT_IS_SRGB ? chips.r : sqrt(chips.r)) - 0.45;
        color = (OUTPUT_IS_SRGB ? COLOR.rgb : COLOR.rgb * COLOR.rgb) * (0.86 + grain * 1.18);
    }
    vec4 fog = fog_enabled ? texture(fog_mask, p / map_size) : vec4(0.0);
    EMISSION = OUTPUT_IS_SRGB ? fog.rgb : fog.rgb * fog.rgb;
    ALBEDO = color * (1.0 - fog.a);
    ROUGHNESS = 0.94;
    SPECULAR = 0.16 * (1.0 - fog.a);
}
