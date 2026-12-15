shader_type spatial;
render_mode cull_disabled, diffuse_lambert, specular_disabled;

uniform vec3 green : source_color = vec3(0.39, 0.53, 0.19);
uniform vec3 straw : source_color = vec3(0.69, 0.59, 0.31);
uniform vec3 seed_head : source_color = vec3(0.83, 0.71, 0.43);
uniform vec3 foliage : source_color = vec3(0.28, 0.46, 0.18);
uniform vec3 blossom : source_color = vec3(0.95, 0.87, 0.68);
uniform vec3 heather : source_color = vec3(0.69, 0.57, 0.82);
uniform vec3 bark : source_color = vec3(0.35, 0.28, 0.21);
uniform vec3 needles : source_color = vec3(0.19, 0.33, 0.26);
uniform vec3 oak : source_color = vec3(0.38, 0.48, 0.19);
uniform vec2 map_size;
uniform sampler2D fog_mask : filter_linear, repeat_disable;
uniform sampler2D bark_pattern : filter_linear_mipmap, repeat_enable;
uniform bool fog_enabled = false;
#include "res://content/terrain/materials/backdrop.gdshaderinc"
#include "res://content/terrain/materials/terrain_light.gdshaderinc"
varying vec2 world_uv;
varying vec3 blade;

void vertex() {
    // Lean the upper branches independently of the rooted trunk. Vary the
    // spread of the crown along a single local axis before instance rotation.
    if (UV2.x >= 6.5 && UV2.x < 9.5) {
        float crown = smoothstep(0.38, 2.1, VERTEX.y);
        VERTEX.x *= 1.0 + (INSTANCE_CUSTOM.b - 0.5) * 0.44 * crown;
        VERTEX.xz += (INSTANCE_CUSTOM.rb - 0.5) * vec2(0.44, 0.26) * crown;
    }
    world_uv = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz / map_size;
    // Part indices come from TerrainNatureMeshes. All plants share the same fog material.
    float dry = smoothstep(0.36, 1.0, INSTANCE_CUSTOM.r);
    vec3 hue = mix(green, straw, dry);
    int part = int(UV2.x + 0.5);
    if (part == 1) hue = straw;
    if (part == 2) hue = seed_head;
    if (part == 3) hue = mix(foliage, green, 0.37);
    if (part == 4) hue = mix(blossom, heather, step(0.54, INSTANCE_CUSTOM.b));
    if (part == 5) hue = straw * (OUTPUT_IS_SRGB ? 0.61 : 0.33);
    if (part == 6) hue = mix(foliage, straw, 0.32 * dry + 0.12 * INSTANCE_CUSTOM.b);
    if (part == 7) hue = bark;
    if (part == 8) hue = mix(needles, foliage, 0.52 * INSTANCE_CUSTOM.b);
    if (part == 9) hue = mix(foliage, oak, 0.32 + 0.68 * INSTANCE_CUSTOM.b);
    if (part == 8 || part == 9) {
        float tips = smoothstep(0.7, 1.8, UV.y);
        hue = mix(hue, straw, (0.58 * dry + 0.42 * tips) * (part == 8 ? 0.08 : 0.18));
    }
    if (part == 10) hue = mix(bark, straw, 0.18 + 0.63 * INSTANCE_CUSTOM.r);
    if (part == 11) hue = mix(bark, straw, 0.12 + 0.35 * INSTANCE_CUSTOM.r);
    if (part == 12) hue = mix(bark, straw, 0.71);
    if (part == 13) hue = bark;
    float light = UV.y * INSTANCE_CUSTOM.g * mix(0.19, 1.58, UV.x);
    // Keep the roots close to the meadow in Compatibility, where a single dark
    // sample can dominate a subpixel blade against the brighter sRGB ground.
    blade = hue * (OUTPUT_IS_SRGB ? mix(0.69, 1.12, smoothstep(0.1, 1.5, light)) : light);
    if (part >= 7 && OUTPUT_IS_SRGB) blade = hue * sqrt(max(light, 0.0));
    if (terrain_occlusion.x > 0.0) {
        vec2 root = MODEL_MATRIX[3].xz;
        vec2 horizon = textureLod(rock_heights, root / map_size, 0.0).ba;
        float canopy = smoothstep(0.3, 2.4, VERTEX.y);
        blade *= terrain_light(horizon, 0.0, (1.0 - 0.75 * canopy) * (1.0 - smoothstep(0.0, 1.2, outside_distance(root))));
    }
}

void fragment() {
    // Upward lighting keeps both sides of the narrow ribbons readable at RTS zoom.
    if (UV2.x < 6.5) NORMAL = VIEW_MATRIX[1].xyz;
    else if (!FRONT_FACING) NORMAL = -NORMAL;
    vec4 fog = landscape_fog(world_uv, outside_distance(world_uv * map_size), bark_pattern);
    vec3 pigment = blade;
    if (UV2.x > 12.5) {
        vec2 p = world_uv * map_size;
        vec3 grain = texture(bark_pattern, p * 0.69).rgb;
        float moss = smoothstep(0.49, 0.71, grain.g + (grain.b - 0.5) * 0.46);
        pigment = mix(pigment, foliage * 0.73, moss * 0.82) * (0.62 + 0.75 * grain.r);
    }
    ALBEDO = pigment * (1.0 - fog.a);
    EMISSION = OUTPUT_IS_SRGB ? fog.rgb : fog.rgb * fog.rgb;
    ROUGHNESS = 1.0;
}
