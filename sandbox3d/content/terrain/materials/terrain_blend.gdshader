shader_type spatial;
render_mode cull_disabled, diffuse_burley, specular_schlick_ggx;

// The paint texture records rock, scree, and compacted ground in RGB.
uniform sampler2D paint : filter_linear, repeat_disable;
uniform vec2 map_size;
uniform sampler2D soil : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D stone : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_cap : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gravel : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float edge_warp : hint_range(0.0, 0.6) = 0.42;
uniform float relief_strength : hint_range(0.0, 0.2) = 0.021;

varying vec3 world_position;

void vertex() {
    world_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    vec3 n = normalize(mat3(INV_VIEW_MATRIX) * NORMAL);
    vec2 p = world_position.xz;
    vec2 warp = vec2(texture(soil, p * 0.32).a, texture(soil, p.yx * 0.31 + vec2(0.43, 0.18)).a) - 0.45;
    vec3 brush = texture(paint, (p + warp * edge_warp * 3.0) / map_size).rgb;

    vec4 ground = texture(soil, p * vec2(0.45, 0.37));
    vec4 loose = texture(gravel, p * 0.42);
    vec3 projection = pow(abs(n), vec3(4.0));
    projection /= dot(projection, vec3(1.0));
    vec4 rock = texture(stone, world_position.zy * vec2(0.37, 0.29)) * projection.x
              + texture(rock_cap, (p + vec2(p.y * 0.31, p.x * -0.22)) * 0.35) * projection.y
              + texture(stone, world_position.xy * vec2(0.37, 0.29)) * projection.z;

    // Bias mixed pixels by micro-relief. Preserve solid paint and keep stone on the actual cliff faces.
    float stone_edge = 4.0 * brush.r * (1.0 - brush.r);
    float scree_edge = 4.0 * brush.g * (1.0 - brush.g);
    float rock_amount = clamp(brush.r + (rock.a - ground.a) * stone_edge * 0.47, 0.0, 1.0);
    float scree_amount = clamp(brush.g + (loose.a - ground.a) * scree_edge * 0.4, 0.0, 1.0);
    rock_amount = max(rock_amount, 1.0 - smoothstep(0.24, 0.68, abs(n.y)));
    float track = smoothstep(0.03, 0.85, brush.b);
    ground.rgb *= mix(1.0, 1.19, track);
    ground.a = mix(ground.a, 0.48, track * 0.62);
    vec4 surface = mix(mix(ground, loose, scree_amount), rock, rock_amount);

    float large_scale = texture(soil, (p + vec2(p.y * 0.41, 0.0)) * 0.071).r;
    ALBEDO = surface.rgb * mix(0.83, 1.12, smoothstep(0.16, 0.65, large_scale));
    ROUGHNESS = mix(0.94, 0.8, rock_amount);
    SPECULAR = 0.22;

    // Surface-gradient bump mapping works on both the ground and the projected cliff material.
    vec3 dx = dFdx(VERTEX);
    vec3 dy = dFdy(VERTEX);
    vec3 rx = cross(dy, NORMAL);
    vec3 ry = cross(NORMAL, dx);
    float determinant = dot(dx, rx);
    vec3 gradient = (dFdx(surface.a) * rx + dFdy(surface.a) * ry) * sign(determinant);
    NORMAL = normalize(NORMAL * max(abs(determinant), 0.000001) - gradient * relief_strength);
}
