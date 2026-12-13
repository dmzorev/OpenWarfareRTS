shader_type spatial;
render_mode cull_disabled, diffuse_burley, specular_schlick_ggx;

// The paint texture records rock, scree, and compacted ground in RGB and cliff cells in A.
uniform sampler2D paint : filter_linear, repeat_disable;
uniform vec2 map_size;
uniform sampler2D soil : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D stone : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_cap : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gravel : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D ground_cover : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
// Linear data. Red controls coverage, green varies the tint, blue breaks up patch edges.
uniform sampler2D cover_pattern : filter_linear_mipmap, repeat_enable;
uniform float cover_density : hint_range(0.0, 1.0) = 0.0;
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
    vec3 patch_field = vec3(0.5);
    if (cover_density > 0.0) {
        vec2 detail_uv = mat2(vec2(0.13, 0.08), vec2(-0.08, 0.13)) * p;
        patch_field = mix(texture(cover_pattern, p * 0.036 + warp * 0.03).rgb,
                          texture(cover_pattern, detail_uv).bgr, 0.32);
        warp += (patch_field.gb - 0.5) * 0.56;
    }
    vec4 brush = texture(paint, (p + warp * edge_warp * 3.0) / map_size);

    vec4 ground = texture(soil, p * vec2(0.45, 0.37));
    vec4 loose = texture(gravel, p * 0.42);
    vec3 projection = pow(abs(n), vec3(4.0));
    projection /= dot(projection, vec3(1.0));
    // Give the exposed bedding a common dip around corners and break up the repeating grain.
    float vein = ground.a - 0.48;
    float bed = world_position.y + 0.14 * sin(dot(p, vec2(0.57, 0.31))) + 0.095 * vein;
    vec2 slip = p * 0.39 + 0.09 * world_position.y + warp * 0.12;
    vec4 rock = texture(stone, vec2(slip.y, bed * 0.35)) * projection.x
              + texture(rock_cap, (p + vec2(p.y * 0.31, p.x * -0.22)) * 0.35) * projection.y
              + texture(stone, vec2(slip.x, bed * 0.35)) * projection.z;

    // Bias mixed pixels by micro-relief. Preserve solid paint and keep stone on the actual cliff faces.
    float stone_edge = 4.0 * brush.r * (1.0 - brush.r);
    float scree_edge = 4.0 * brush.g * (1.0 - brush.g);
    float rock_amount = clamp(brush.r + (rock.a - ground.a) * stone_edge * 0.47, 0.0, 1.0);
    float scree_amount = clamp(brush.g + (loose.a - ground.a) * scree_edge * 0.4, 0.0, 1.0);
    rock_amount = max(rock_amount, 1.0 - smoothstep(0.24, 0.68, abs(n.y)));
    float solid = 1.0 - COLOR.a;
    rock_amount = max(rock_amount, solid);
    rock.rgb *= mix(1.0, COLOR.r, solid);
    float mineral = smoothstep(-0.55, 0.76, sin(bed * 5.3 + dot(p, vec2(0.19, -0.21))) + vein);
    rock.rgb *= mix(vec3(0.81, 0.84, 0.89), vec3(1.12, 1.05, 0.99), mineral) * (1.0 - projection.y) + projection.y;
    rock.rgb *= 0.79 + 0.37 * ground.a + 0.24 * (loose.a - 0.3);
    float track = smoothstep(0.03, 0.85, brush.b);
    ground.rgb *= mix(1.0, 1.19, track);
    ground.a = mix(ground.a, 0.48, track * 0.62);
    vec4 surface = mix(mix(ground, loose, scree_amount), rock, rock_amount);

    if (cover_density > 0.0) {
        vec4 cover = texture(ground_cover, (p + warp * 0.08) * 0.28);
        float dry = smoothstep(0.14, 0.88, patch_field.g + (0.5 - patch_field.r) * 0.32);
        cover.rgb *= mix(vec3(0.52, 0.73, 0.93), vec3(1.84, 1.23, 0.74), dry);
        // Thin out on compacted soil and talus. Only shallow, weathered rock retains turf.
        float exposure = max(track * 0.96, max(rock_amount * 0.57, scree_amount * 0.47));
        float growth = patch_field.r + (cover.a - 0.44) * 1.5 + (patch_field.b - 0.5) * 0.42;
        float coverage = smoothstep(0.72, 1.10, growth + cover_density - exposure) * smoothstep(0.0, 0.5, cover_density);
        coverage *= smoothstep(0.63, 0.94, n.y) * (1.0 - solid);
        surface = mix(surface, cover, coverage);
    }

    // Darken the recessed fill between slabs and the loose gravel against the wall.
    float contact = smoothstep(0.0, 0.58, brush.a) * (1.0 - solid);
    surface.rgb *= 1.0 - contact * mix(0.42, 0.15, smoothstep(0.62, 0.99, abs(n.y)));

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
