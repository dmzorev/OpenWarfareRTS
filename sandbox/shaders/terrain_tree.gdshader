shader_type spatial;
render_mode unshaded, cull_back;

uniform sampler2D fog_states : filter_nearest, repeat_disable;
uniform sampler2D fog_mask : filter_linear, repeat_disable;
uniform vec2 map_size;
uniform bool fog_soft = false;
// Cell size in world units, number of columns and rows. A negative size awaits the first fog frame.
uniform vec3 fog_grid;
uniform bool fog_per_cell = false;
varying flat vec2 anchor;
varying vec2 world_point;

void vertex() {
    anchor = MODEL_MATRIX[3].xz;
    world_point = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
}

void fragment() {
    if (fog_grid.x < 0.0) {
        discard;
    }
    vec4 fog = vec4(0.0);
    // Sample the rock face continuously, but shade each tree from its base.
    vec2 point = fog_per_cell ? world_point : anchor;
    if (fog_grid.x > 0.0 && fog_soft) {
        fog = texture(fog_mask, point / map_size);
        if (fog.a >= 0.999) discard;
    } else if (fog_grid.x > 0.0) {
        vec2 cell = floor(point / fog_grid.x);
        float state = texture(fog_states, (cell + 0.5) / fog_grid.yz).r;
        if (state < 0.25) {
            discard;
        }
        fog.a = state < 0.75 ? 0.55 : 0.0;
    }
    vec3 color = COLOR.rgb;
    if (OUTPUT_IS_SRGB) {
        color = mix(12.92 * color, 1.055 * pow(color, vec3(1.0 / 2.4)) - 0.055,
                    step(vec3(0.0031308), color));
    }
    vec3 haze = OUTPUT_IS_SRGB ? fog.rgb : fog.rgb * fog.rgb;
    ALBEDO = color * (1.0 - fog.a) + haze;
}
