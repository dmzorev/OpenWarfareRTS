shader_type spatial;
render_mode unshaded, cull_disabled;
uniform sampler2D sprite_texture : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D height_atlas : filter_nearest, repeat_disable;
uniform vec4 uv_rect = vec4(0.0, 0.0, 1.0, 1.0);
uniform bool team_paint = true;
uniform bool geometric_waterline = false;
uniform float height_range = 2.0;
varying vec4 team;
varying float waterline;
varying float floating_body;
varying float dive;
void vertex() {
    team = INSTANCE_CUSTOM;
    dive = MODEL_MATRIX[1].x;
    floating_body = step(1.5, MODEL_MATRIX[1].y);
    waterline = MODEL_MATRIX[1].y - 5.0;
    if (floating_body > 0.5 && !geometric_waterline)
        waterline += (VIEW_MATRIX * MODEL_MATRIX[3]).y;
}
void fragment() {
    vec2 atlas_uv = uv_rect.xy + UV * uv_rect.zw;
    float above_water = VERTEX.y - waterline;
    if (floating_body > 0.5 && geometric_waterline) {
        float encoded = texture(height_atlas, atlas_uv).r;
        above_water = (encoded * 255.0 - 1.0) * (height_range / 254.0) - waterline;
    }
    if (floating_body > 0.5 && above_water < 0.0 && dive == 0.0) discard;
    vec4 sample_color = texture(sprite_texture, atlas_uv);
    float mask = team_paint ? smoothstep(0.12, 0.35, (min(sample_color.r, sample_color.b) - sample_color.g) / max(max(sample_color.r, sample_color.b), 0.001)) : 0.0;
    float paint_light = mix(0.52, 1.08, max(sample_color.r, sample_color.b));
    vec3 paint = team.rgb * paint_light;
    vec3 color = mix(sample_color.rgb, paint, mask) * COLOR.rgb;
    float visibility = 1.0;
    if (floating_body > 0.5)
        color = mix(color * vec3(0.69, 0.83, 0.84), color, smoothstep(0.0, 0.12, above_water));
    if (dive > 0.0) {
        float exposed = smoothstep(-0.02, 0.10, above_water);
        color = mix(color * vec3(0.55, 0.80, 0.92), color, exposed);
        visibility = mix(dive, 1.0, exposed);
    }
    ALBEDO = mix(color, vec3(1.0, 0.82, 0.40), team.a);
    ALPHA = sample_color.a * COLOR.a * visibility;
    ALPHA_SCISSOR_THRESHOLD = 0.08;
}
