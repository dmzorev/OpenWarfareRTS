shader_type spatial;
render_mode unshaded, cull_back;

uniform sampler2D fog_states : filter_nearest, repeat_disable;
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
    float light = 1.0;
    if (fog_grid.x > 0.0) {
        vec2 cell = floor((fog_per_cell ? world_point : anchor) / fog_grid.x);
        float state = texture(fog_states, (cell + 0.5) / fog_grid.yz).r;
        if (state < 0.25) {
            discard;
        }
        light = state < 0.75 ? 0.45 : 1.0;
    }
    vec3 color = COLOR.rgb;
    if (OUTPUT_IS_SRGB) {
        color = mix(12.92 * color, 1.055 * pow(color, vec3(1.0 / 2.4)) - 0.055,
                    step(vec3(0.0031308), color));
    }
    ALBEDO = color * light;
}
