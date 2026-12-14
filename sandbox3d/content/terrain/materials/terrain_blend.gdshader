shader_type spatial;
render_mode cull_disabled, diffuse_burley, specular_schlick_ggx;

// The paint texture records rock, scree, and compacted ground in RGB and cliff cells in A.
uniform sampler2D paint : filter_linear, repeat_disable;
uniform sampler2D rock_heights : hint_default_black, filter_linear, repeat_disable;
uniform sampler2D rock_contact : hint_default_black, filter_linear, repeat_disable;
uniform vec2 map_size;
uniform sampler2D fog_mask : filter_linear, repeat_disable;
uniform bool fog_enabled = false;
uniform sampler2D soil : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D stone : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_cap : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gravel : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D ground_cover : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
// Linear data. Red controls coverage, green varies the tint, blue breaks up patch edges.
uniform sampler2D cover_pattern : filter_linear_mipmap, repeat_enable;
uniform float cover_density : hint_range(0.0, 1.0) = 0.0;
uniform float meadow_variation : hint_range(0.0, 1.0) = 0.0;
uniform float soil_variation : hint_range(0.0, 1.0) = 0.0;
uniform float slope_wash : hint_range(0.0, 1.0) = 0.0;
uniform float edge_warp : hint_range(0.0, 0.6) = 0.42;
uniform float relief_strength : hint_range(0.0, 0.2) = 0.021;
uniform float mineral_strength : hint_range(0.0, 1.0) = 0.65;
uniform vec3 mineral_tint : source_color = vec3(0.86, 0.70, 0.55);
uniform float sediment : hint_range(0.0, 1.0) = 0.7;

varying vec3 world_position;
varying float chip_height;

void vertex() {
    world_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    chip_height = VERTEX.y;
}

// Keep both projections fixed in world space. Blending their weights lets
// the direction change along a ramp without dragging or stretching its grain.
vec3 runoff(vec2 p, vec2 downhill, vec2 bend) {
    vec2 freq = vec2(0.54, 0.088);
    vec3 along_z = texture(cover_pattern, p * freq + bend).rgb;
    vec3 along_x = texture(cover_pattern, p.yx * freq - bend).gbr;
    vec2 weight = downhill * downhill;
    return mix(along_z, along_x, weight.x / max(weight.x + weight.y, 0.0001));
}

void fragment() {
    vec3 n = normalize(mat3(INV_VIEW_MATRIX) * NORMAL);
    vec2 p = world_position.xz;
    vec4 drift = texture(soil, p.yx * 0.31 + vec2(0.43, 0.18));
    vec2 warp = vec2(texture(soil, p * 0.32).a, drift.a) - 0.45;
    vec2 detail_uv = mat2(vec2(0.13, 0.08), vec2(-0.08, 0.13)) * p;
    vec3 broad = texture(cover_pattern, p * 0.036 + warp * 0.03).rgb;
    vec3 detail = texture(cover_pattern, detail_uv).bgr;
    vec3 patch_field = mix(broad, detail, 0.32);
    warp += (patch_field.gb - 0.5) * 0.56;
    vec4 brush = texture(paint, (p + warp * edge_warp * 3.0) / map_size);

    vec4 ground = texture(soil, p * vec2(0.45, 0.37));
    vec2 gravel_uv = mat2(vec2(0.47, 0.22), vec2(-0.22, 0.47)) * p + warp * 0.16;
    vec4 gravel_sample = texture(gravel, gravel_uv);
    vec4 loose = mix(ground, gravel_sample, smoothstep(0.12, 0.64, ground.a + warp.x * 0.38));
    vec3 projection = pow(abs(n), vec3(3.0));
    projection /= dot(projection, vec3(1.0));
    // Give the exposed bedding a common dip around corners and break up the repeating grain.
    float vein = ground.a - 0.48;
    float bed = world_position.y + 0.14 * sin(dot(p, vec2(0.57, 0.31))) + 0.095 * vein + 0.17 * warp.y;
    vec2 slip = p * 0.39 + 0.09 * world_position.y + warp * 0.16;
    // Overlap two skewed sets of joints. The coarser one survives only in patches.
    vec2 cap_uv = mat2(vec2(0.27, -0.07), vec2(0.13, 0.37)) * p + warp * 0.24;
    vec4 cap = texture(rock_cap, cap_uv);
    vec4 flakes = texture(rock_cap, mat2(vec2(0.43, 0.58), vec2(-0.71, 0.32)) * p - warp * 0.13);
    cap = mix(cap, flakes, smoothstep(0.16, 0.77, patch_field.b + flakes.a - cap.a) * 0.8);
    vec4 rock = texture(stone, vec2(slip.y, bed * 0.35)) * projection.x
              + cap * projection.y
              + texture(stone, vec2(slip.x, bed * 0.35)) * projection.z;
    // The finer grain crosses projection boundaries and follows the dipping beds.
    vec2 grain_uv = vec2(dot(p, vec2(0.81, -0.68)), bed * 0.93 + dot(p, vec2(0.32, 0.41)));
    float grain = mix(texture(stone, grain_uv + warp * 0.08).a, flakes.a, projection.y);
    float split = smoothstep(0.32, 0.59, grain);
    float band = sin(bed * 5.3 + dot(p, vec2(0.19, -0.21)) + grain * 2.4);
    float mineral = smoothstep(0.2, 0.85, patch_field.g + (grain - 0.48) * 1.6 + band * 0.26);
    vec3 minerals = mix(vec3(0.69, 0.79, 0.94), mineral_tint * 1.78, mineral);
    // Compatibility applies the tint in sRGB, where the same gain looks harsher.
    float contrast = (OUTPUT_IS_SRGB ? 0.48 : 1.0) * (1.0 - 0.56 * projection.y);
    rock.rgb *= mix(vec3(1.0), minerals, mineral_strength * contrast);
    rock.rgb *= 1.0 + (0.59 * split + 0.22 * ground.a + 0.12 * (loose.a - 0.3) - 0.38) * contrast;
    rock.a += (grain - 0.5) * 0.44 * (1.0 - projection.y);

    // Bias mixed pixels by micro-relief. Preserve solid paint and keep stone on the actual cliff faces.
    float stone_edge = 4.0 * brush.r * (1.0 - brush.r);
    float scree_edge = 4.0 * brush.g * (1.0 - brush.g);
    float rock_amount = smoothstep(0.12, 0.88, brush.r + (rock.a - ground.a) * stone_edge * 0.83);
    float scree_amount = smoothstep(0.1, 0.9, brush.g + (loose.a - ground.a) * scree_edge * 0.55);
    rock_amount = max(rock_amount, 1.0 - smoothstep(0.24, 0.68, abs(n.y)));
    float solid = 1.0 - COLOR.a;
    rock_amount = max(rock_amount, solid);
    rock.rgb *= mix(1.0, COLOR.r, solid);
    float track = smoothstep(0.03, 0.85, brush.b);
    // Let broad, wind-scoured patches interrupt the repeating soil tile.
    // Reuse the crosswise sample that displaces the painted edges.
    float soil_patch = smoothstep(0.19, 0.83, broad.b + (detail.g - 0.5) * 0.55 + drift.a - ground.a);
    float color_gain = OUTPUT_IS_SRGB ? 0.52 : 1.0;
    ground = mix(ground, drift, soil_patch * soil_variation);
    ground.rgb *= 1.0 + soil_variation * color_gain * (0.32 * (soil_patch - 0.5) + 0.31 * (broad.r - 0.5));
    ground.rgb *= mix(1.0, 1.19, track);
    ground.a = mix(ground.a, 0.48, track * 0.62);

    float slope = smoothstep(0.025, 0.22, length(n.xz)) * smoothstep(0.78, 0.96, n.y);
    float wash = slope_wash * slope * (1.0 - solid) * (1.0 - rock_amount);
    vec3 flow = runoff(p, n.xz, (detail.gb - 0.5) * 0.072 + warp * 0.045);
    float channel = smoothstep(0.49, 0.85, flow.r + (flow.g - 0.5) * 0.38);
    float grit = smoothstep(0.42, 0.8, detail.r + 0.5 * (flow.b - 0.5) - 0.16 * track);
    // Fine material washes out of the hollows, leaving dark streaks and
    // patches of coarse gravel. Keep the compacted centre comparatively light.
    float worn = wash * (0.42 + 0.58 * track);
    float fines = smoothstep(0.28, 0.81, flow.g + vein + 0.27 * (detail.b - 0.5));
    vec3 dust = mix(vec3(0.74, 0.71, 0.67), vec3(1.52, 1.61, 1.56), fines);
    ground.rgb *= mix(vec3(1.0), dust * (1.0 - channel * 0.4), worn * color_gain);
    ground.a += worn * (0.09 * fines - 0.19 * channel);
    float pebbles = smoothstep(0.39, 0.59, gravel_sample.a);
    ground = mix(ground, gravel_sample, wash * grit * (0.54 + 0.46 * pebbles));

    // Height data uses unwarped coordinates. Only move the edges of deposits.
    vec2 levels = texture(rock_heights, p / map_size).rg;
    float wall = smoothstep(0.02, 0.48, levels.y - levels.x);
    float chip = solid * (1.0 - COLOR.b);
    float shadow = texture(rock_contact, p / map_size).r * (1.0 - solid);
    shadow *= 1.0 - smoothstep(0.06, 0.32, world_position.y - levels.x) * wall;
    float dirt = vein * 0.82 + (patch_field.b - 0.5) * 0.62 + (0.5 - rock.a) * 0.8;
    float foot = wall * (1.0 - smoothstep(-0.08, 0.45, world_position.y - levels.x - dirt));
    foot = mix(foot, 1.0 - smoothstep(0.0, 0.52, chip_height - dirt * 0.5), chip);
    float shelf = smoothstep(0.55, 0.96, n.y) * (1.0 - chip);
    float pockets = shelf * smoothstep(0.04, 0.44, dirt + patch_field.r * 0.32);
    // Soil collects on upward faces. On steep walls, stain the stone instead
    // of stretching the horizontal soil and gravel projection up the face.
    float deposit = sediment * max(foot * smoothstep(0.28, 0.83, n.y), pockets) * (1.0 - track);
    float stain = foot * sediment * (1.0 - shelf) * (1.0 - split * 0.64);
    rock.rgb *= mix(vec3(1.0), mineral_tint * 1.35, stain * contrast);
    rock_amount *= 1.0 - deposit;
    scree_amount = max(scree_amount, max(foot * 0.84, shadow) * sediment * (1.0 - track));
    vec4 surface = mix(mix(ground, loose, scree_amount), rock, rock_amount);

    if (cover_density > 0.0) {
        vec4 cover = texture(ground_cover, (p + warp * 0.08) * 0.28);
        // Broad swathes of dry grass break into smaller clumps and short turf.
        // Rotate the second blade texture independently of the colour pattern.
        vec2 tuft_uv = mat2(vec2(0.081, -0.126), vec2(0.156, 0.062)) * p;
        vec4 blades = texture(ground_cover, tuft_uv + warp * 0.021);
        vec3 clumps = texture(cover_pattern, tuft_uv * 2.37 + warp * 0.047).rgb;
        float tuft = smoothstep(0.27, 0.77, clumps.g + (detail.g - 0.5) * 0.46);
        cover = mix(cover, blades, tuft * meadow_variation * 0.87);
        float moisture = broad.r * 0.55 + detail.b * 0.25 + clumps.r * 0.20
                       - slope * 0.11 - dot(n.xz, vec2(0.31, 0.19));
        float dry = patch_field.g + (0.5 - patch_field.r) * 0.32;
        dry += meadow_variation * ((0.5 - moisture) * 0.59 + (clumps.b - 0.5) * 0.34 + 0.15 * track);
        vec3 grass = mix(vec3(0.52, 0.73, 0.93), vec3(1.84, 1.23, 0.74), smoothstep(0.14, 0.88, dry));
        vec3 straw = mix(vec3(0.6, 0.73, 0.88), vec3(1.35, 1.04, 0.83), smoothstep(0.11, 0.65, dry));
        straw = mix(straw, vec3(2.84, 1.42, 1.29), smoothstep(0.49, 0.91, dry));
        float tips = smoothstep(0.44, 0.6, cover.a);
        straw *= 0.8 + 0.26 * tuft + 0.25 * tips;
        vec3 meadow = mix(grass, straw, meadow_variation);
        cover.rgb *= mix(vec3(1.0), meadow, mix(1.0, color_gain, meadow_variation));
        // Thin out on compacted soil and talus. Only shallow, weathered rock retains turf.
        float exposure = max(track * 0.96, max(rock_amount * 0.57, scree_amount * 0.47));
        float growth = patch_field.r + (cover.a - 0.44) * 1.5 + (patch_field.b - 0.5) * 0.42;
        float sward = 0.60 + 0.53 * (moisture - 0.5) + 0.19 * (tuft - 0.5)
                    + 0.28 * (clumps.b - 0.5) + 0.28 * (detail.r - 0.5) + (cover.a - 0.44);
        growth = mix(growth, sward, meadow_variation * (1.0 - rock_amount));
        growth -= wash * (0.15 * channel + 0.11 * grit);
        float density = growth + cover_density - exposure;
        float coverage = smoothstep(0.72, 1.10, density) * smoothstep(0.0, 0.5, cover_density);
        coverage *= shelf * mix(1.0, deposit, solid);
        // Dry litter softens the transition from broken turf to bare soil.
        float margin = 1.0 - smoothstep(0.77, 1.37, density);
        vec3 hay = OUTPUT_IS_SRGB ? vec3(0.63, 0.54, 0.35) : vec3(0.36, 0.25, 0.102);
        vec3 litter = mix(ground.rgb, hay, 0.42 + 0.35 * tips);
        cover.rgb = mix(cover.rgb, litter, meadow_variation * margin * 0.7);
        surface = mix(surface, cover, coverage);
    }

    // Darken the recessed fill between slabs and the loose gravel against the wall.
    float contact = smoothstep(0.0, 0.58, brush.a) * (1.0 - solid);
    surface.rgb *= 1.0 - contact * mix(0.42, 0.15, smoothstep(0.62, 0.99, abs(n.y)));
    surface.rgb *= (1.0 - (OUTPUT_IS_SRGB ? 0.4 : 0.64) * shadow) * (1.0 - 0.28 * foot);

    float large_scale = texture(soil, (p + vec2(p.y * 0.41, 0.0)) * 0.071).r;
    vec4 fog = fog_enabled ? texture(fog_mask, world_position.xz / map_size) : vec4(0.0);
    float visibility = 1.0 - fog.a;
    EMISSION = OUTPUT_IS_SRGB ? fog.rgb : fog.rgb * fog.rgb;
    ALBEDO = surface.rgb * mix(0.83, 1.12, smoothstep(0.16, 0.65, large_scale)) * visibility;
    ROUGHNESS = mix(0.94, 0.8, rock_amount);
    SPECULAR = 0.22 * visibility;

    // Surface-gradient bump mapping works on both the ground and the projected cliff material.
    vec3 dx = dFdx(VERTEX);
    vec3 dy = dFdy(VERTEX);
    vec3 rx = cross(dy, NORMAL);
    vec3 ry = cross(NORMAL, dx);
    float determinant = dot(dx, rx);
    vec3 gradient = (dFdx(surface.a) * rx + dFdy(surface.a) * ry) * sign(determinant);
    NORMAL = normalize(NORMAL * max(abs(determinant), 0.000001) - gradient * relief_strength);
}
