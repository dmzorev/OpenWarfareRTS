// RG are the base and crest heights. BA store sky obstruction and sun shelter.
// The second weight enables the sun term only without directional shadows.
uniform sampler2D rock_heights : hint_default_black, filter_linear, repeat_disable;
uniform vec2 terrain_occlusion = vec2(0.0);

vec3 terrain_light(vec2 horizon, float cavity, float weight) {
    float ambient = min(0.66, 1.65 * horizon.x + 0.41 * cavity);
    float cast = terrain_occlusion.y * horizon.y;
    vec3 shade = (1.0 - vec3(1.0, 0.87, 0.71) * ambient)
               * (1.0 - vec3(0.62, 0.55, 0.43) * cast);
    return mix(vec3(1.0), shade, weight * terrain_occlusion.x * (OUTPUT_IS_SRGB ? 0.58 : 1.0));
}
