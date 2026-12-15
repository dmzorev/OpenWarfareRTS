shader_type spatial;
render_mode cull_disabled, diffuse_lambert, specular_disabled;

uniform vec3 green : source_color = vec3(0.39, 0.53, 0.19);
uniform vec3 straw : source_color = vec3(0.69, 0.59, 0.31);
uniform vec2 map_size;
uniform sampler2D fog_mask : filter_linear, repeat_disable;
uniform bool fog_enabled = false;
varying vec2 world_uv;
varying vec3 blade;

void vertex() {
    world_uv = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz / map_size;
    vec3 hue = mix(green, straw, smoothstep(0.36, 1.0, INSTANCE_CUSTOM.r));
    float light = UV.y * INSTANCE_CUSTOM.g * mix(0.19, 1.58, UV.x);
    // Keep the roots close to the meadow in Compatibility, where a single dark
    // sample can dominate a subpixel blade against the brighter sRGB ground.
    blade = hue * (OUTPUT_IS_SRGB ? mix(0.69, 1.12, smoothstep(0.1, 1.5, light)) : light);
}

void fragment() {
    // Upward lighting keeps both sides of the narrow ribbons readable at RTS zoom.
    NORMAL = VIEW_MATRIX[1].xyz;
    vec4 fog = fog_enabled ? texture(fog_mask, world_uv) : vec4(0.0);
    ALBEDO = blade * (1.0 - fog.a);
    EMISSION = OUTPUT_IS_SRGB ? fog.rgb : fog.rgb * fog.rgb;
    ROUGHNESS = 1.0;
}
