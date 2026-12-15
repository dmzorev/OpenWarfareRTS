shader_type spatial;
render_mode cull_disabled, diffuse_burley, specular_schlick_ggx;

// The paint texture records rock, scree, and compacted ground in RGB and cliff cells in A.
uniform bool has_water = false;
uniform sampler2D river_depth : hint_default_black, filter_linear, repeat_disable;
uniform sampler2D paint : filter_linear, repeat_disable;
#include "res://content/terrain/materials/terrain_light.gdshaderinc"
uniform sampler2D rock_contact : hint_default_black, filter_linear, repeat_disable;
// R shallow depressions, G runoff, B talus, A exposed bedding.
uniform sampler2D erosion_mask : filter_linear_mipmap, repeat_disable;
uniform bool has_erosion = false;
// Moisture, rocky slopes, woodland edges and alluvial fans in map coordinates.
uniform sampler2D nature_map : filter_linear_mipmap, repeat_disable;
uniform bool has_regions = false;
uniform bool preview_moisture = false;
// R is deciduous litter, G is the deeper mat of dry pine needles.
uniform sampler2D forest_floor : hint_default_black, filter_linear, repeat_disable;
uniform sampler2D road_mask : hint_default_black, filter_linear, repeat_disable;
uniform bool has_roads = false;
uniform sampler2D foundation_mask : hint_default_black, filter_linear, repeat_disable;
uniform bool has_foundations = false;
uniform vec2 map_size;
uniform sampler2D fog_mask : filter_linear, repeat_disable;
uniform bool fog_enabled = false;
// Focus in viewport UV, radius as a fraction of viewport height, opacity.
uniform vec4 boundary_hint = vec4(0.0);
#include "res://content/terrain/materials/backdrop.gdshaderinc"
// OpenGL has 16 fragment texture units including the engine's lighting.
// Keep the four editable source textures, but sample one array there.
#if CURRENT_RENDERER == RENDERER_COMPATIBILITY
uniform sampler2DArray surface_layers : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
#define LAYER(tex, layer, coord) texture(surface_layers, vec3(coord, layer))
#else
#define LAYER(tex, layer, coord) texture(tex, coord)
#endif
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
    vec4 drift = LAYER(soil, 0.0, p.yx * 0.31 + vec2(0.43, 0.18));
    vec2 warp = vec2(LAYER(soil, 0.0, p * 0.32).a, drift.a) - 0.45;
    vec2 detail_uv = mat2(vec2(0.13, 0.08), vec2(-0.08, 0.13)) * p;
    vec3 broad = texture(cover_pattern, p * 0.036 + warp * 0.03).rgb;
    vec3 detail = texture(cover_pattern, detail_uv).bgr;
    vec3 patch_field = mix(broad, detail, 0.32);
    warp += (patch_field.gb - 0.5) * 0.56;
    vec4 brush = texture(paint, (p + warp * edge_warp * 3.0) / map_size);

    // Stop edge texels of roads, foundations and cliffs stretching across the apron.
    float distance_out = outside_distance(p);
    float apron = smoothstep(0.0, 1.2, distance_out);
    brush = mix(brush, vec4(COLOR.r, 0.0, 0.0, 0.0), apron);

    vec4 ground = LAYER(soil, 0.0, p * vec2(0.45, 0.37));
    vec2 gravel_uv = mat2(vec2(0.47, 0.22), vec2(-0.22, 0.47)) * p + warp * 0.16;
    vec4 gravel_sample = LAYER(gravel, 3.0, gravel_uv);
    vec4 loose = mix(ground, gravel_sample, smoothstep(0.12, 0.64, ground.a + warp.x * 0.38));
    vec3 projection = pow(abs(n), vec3(3.0));
    projection /= dot(projection, vec3(1.0));
    // Give the exposed bedding a common dip around corners and break up the repeating grain.
    float vein = ground.a - 0.48;
    float bed = world_position.y + 0.14 * sin(dot(p, vec2(0.57, 0.31))) + 0.095 * vein + 0.17 * warp.y;
    vec2 slip = p * 0.39 + 0.09 * world_position.y + warp * 0.16;
    // Overlap two skewed sets of joints. The coarser one survives only in patches.
    vec2 cap_uv = mat2(vec2(0.27, -0.07), vec2(0.13, 0.37)) * p + warp * 0.24;
    vec4 cap = LAYER(rock_cap, 2.0, cap_uv);
    vec4 flakes = LAYER(rock_cap, 2.0, mat2(vec2(0.43, 0.58), vec2(-0.71, 0.32)) * p - warp * 0.13);
    cap = mix(cap, flakes, smoothstep(0.16, 0.77, patch_field.b + flakes.a - cap.a) * 0.8);
    vec4 rock = LAYER(stone, 1.0, vec2(slip.y, bed * 0.35)) * projection.x
              + cap * projection.y
              + LAYER(stone, 1.0, vec2(slip.x, bed * 0.35)) * projection.z;
    // The finer grain crosses projection boundaries and follows the dipping beds.
    vec2 grain_uv = vec2(dot(p, vec2(0.81, -0.68)), bed * 0.93 + dot(p, vec2(0.32, 0.41)));
    float grain = mix(LAYER(stone, 1.0, grain_uv + warp * 0.08).a, flakes.a, projection.y);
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
    // On maps with authored roads the broad brush is the older, faded trail underneath.
    if (has_roads) track *= 0.48;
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
    vec4 relief_map = texture(rock_heights, p / map_size);
    vec2 levels = relief_map.rg;
    float wall = smoothstep(0.02, 0.48, levels.y - levels.x) * (1.0 - apron);
    float chip = solid * (1.0 - COLOR.b);
    float shadow = texture(rock_contact, p / map_size).r * (1.0 - solid);
    shadow = mix(shadow, 1.0 - COLOR.g, apron);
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
    rock_amount = max(rock_amount, apron * (1.0 - smoothstep(0.65, 0.94, abs(n.y))));
    scree_amount = max(scree_amount, max(foot * 0.84, shadow) * sediment * (1.0 - track));
    vec4 road = vec4(0.0);
    float encroach = 0.0;
    vec2 foundation = vec2(0.0);
    if (has_roads || has_foundations) {
        vec2 road_uv = (p + warp * 0.25 + (detail.rb - 0.5) * 0.15) / map_size;
        if (has_roads) road = texture(road_mask, road_uv) * (1.0 - apron);
        if (has_foundations) {
            foundation = texture(foundation_mask, road_uv).rg * (1.0 - apron);
            road.b = max(road.b, foundation.r);
        }
        // Broken ribbons of turf on the outer edge, thinning towards wheel marks.
        float fringe = smoothstep(0.01, 0.23, road.r) * (1.0 - smoothstep(0.32, 0.56, road.r));
        float growth = detail.g + (broad.r - 0.5) * 0.52 + (drift.a - 0.47) * 1.15;
        encroach = fringe * smoothstep(0.36, 0.66, growth) * (1.0 - smoothstep(0.0, 0.2, road.g + road.a + road.b));
    }

    float relief = 0.0;
    float hollow = 0.0;
    float scour = 0.0;
    if (has_erosion) {
        float clear = 1.0 - smoothstep(0.025, 0.42, max(road.r, road.b));
        float natural = clear * (1.0 - solid) * shelf * (1.0 - apron) * (1.0 - wall);
        vec2 shift = (detail.bg - 0.5) * 0.17 + warp * 0.17 + (broad.gr - 0.5) * 0.36;
        vec4 marks = texture(erosion_mask, (p + shift) / map_size) * natural;
        hollow = marks.r;
        float cut = marks.g * smoothstep(0.05, 0.65, 0.15 + detail.b * 0.72 + vein * 0.72);
        float talus = smoothstep(0.04, 0.76, marks.b * (1.12 + vein + 0.68 * (detail.g - 0.5)));
        float ledge = smoothstep(0.09, 0.77, marks.a * (0.92 + (cap.a - 0.45) * 2.2 + (grain - 0.5) * 1.2));
        // Cut into the broad grassy fold. Pale gravel settles on the banks,
        // leaving the narrow dark floor of the channel exposed.
        float banks = 2.5 * cut * (1.0 - cut) * smoothstep(0.24, 0.7, detail.g + vein);
        float bedrock = ledge * (1.0 - cut);
        rock_amount = max(rock_amount, bedrock);
        scree_amount = max(scree_amount, max(talus, banks * 0.76));
        loose = mix(loose, gravel_sample, max(talus, banks) * 0.86);
        loose.rgb *= 1.0 + color_gain * (0.18 * talus + 0.17 * banks);
        ground.rgb *= 1.0 - color_gain * (0.12 * hollow + 0.37 * cut);
        scour = max(cut * 0.97, max(talus * 0.73, bedrock * 0.82));
        relief = -0.215 * hollow - 0.083 * marks.g + 0.11 * marks.b + 0.065 * bedrock;
    }

    vec4 habitat = vec4(0.5, 0.0, 0.0, 0.0);
    float influence = 0.0;
    if (has_regions) {
        habitat = texture(nature_map, p / map_size);
        influence = (1.0 - smoothstep(0.0, 4.0, distance_out)) * (1.0 - solid) * shelf
                  * (1.0 - smoothstep(0.05, 0.52, max(road.r, road.b)));
        habitat.gba *= influence;
        // Outcrops interrupt turf. On the canyon floor, smaller gravel
        // follows the streaks of silt without obscuring the road surface.
        float exposed = habitat.g * smoothstep(0.32, 0.73, detail.g + 0.85 * (cap.a - 0.5) + vein);
        float fans = habitat.a * smoothstep(0.26, 0.72, flow.g + 0.46 * (detail.b - 0.5) + vein);
        rock_amount = max(rock_amount, exposed * 0.85);
        scree_amount = max(scree_amount, max(habitat.g * grit, fans) * 0.85);
        loose = mix(loose, gravel_sample, 0.74 * fans);
        ground.rgb *= 1.0 + color_gain * (0.50 - habitat.r) * 0.43 * influence;
        scour = max(scour, max(exposed, fans) * 0.77);
    }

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
                       - slope * 0.11 - dot(n.xz, vec2(0.31, 0.19)) + hollow * 0.32;
        moisture = mix(moisture, habitat.r, influence);
        float dry = patch_field.g + (0.5 - patch_field.r) * 0.32;
        dry = mix(dry, 0.50 + (dry - 0.5) * 0.55 + (0.5 - moisture) * 0.44, influence);
        dry += meadow_variation * ((0.5 - moisture) * 0.59 + (clumps.b - 0.5) * 0.34 + 0.15 * track);
        vec3 grass = mix(vec3(0.52, 0.73, 0.93), vec3(1.84, 1.23, 0.74), smoothstep(0.14, 0.88, dry));
        vec3 straw = mix(vec3(0.6, 0.73, 0.88), vec3(1.35, 1.04, 0.83), smoothstep(0.11, 0.65, dry));
        straw = mix(straw, vec3(2.84, 1.42, 1.29), smoothstep(0.49, 0.91, dry));
        float tips = smoothstep(0.44, 0.6, cover.a);
        straw *= 0.8 + 0.26 * tuft + 0.25 * tips;
        vec3 meadow = mix(grass, straw, meadow_variation);
        cover.rgb *= mix(vec3(1.0), meadow, mix(1.0, color_gain, meadow_variation));
        // A drier lip gives way to deeper green in the sheltered trough.
        float lip = hollow * (1.0 - smoothstep(0.13, 0.52, hollow));
        cover.rgb *= 1.0 + color_gain * (lip * vec3(0.64, 0.31, 0.04) - hollow * vec3(0.34, 0.18, 0.12));
        // Thin out on compacted soil and talus. Only shallow, weathered rock retains turf.
        float exposure = max(track * 0.96, max(rock_amount * 0.57, scree_amount * 0.47));
        float growth = patch_field.r + (cover.a - 0.44) * 1.5 + (patch_field.b - 0.5) * 0.42;
        float sward = 0.60 + 0.53 * (moisture - 0.5) + 0.19 * (tuft - 0.5)
                    + 0.28 * (clumps.b - 0.5) + 0.28 * (detail.r - 0.5) + (cover.a - 0.44);
        growth = mix(growth, sward, meadow_variation * (1.0 - rock_amount));
        growth -= wash * (0.15 * channel + 0.11 * grit);
        float density = growth + cover_density - max(exposure, scour) + 0.62 * encroach;
        float coverage = smoothstep(0.72, 1.10, density) * smoothstep(0.0, 0.5, cover_density);
        coverage *= shelf * mix(1.0, deposit, solid);
        // Dry litter softens the transition from broken turf to bare soil.
        float margin = 1.0 - smoothstep(0.77, 1.37, density);
        vec3 hay = OUTPUT_IS_SRGB ? vec3(0.63, 0.54, 0.35) : vec3(0.36, 0.25, 0.102);
        vec3 litter = mix(ground.rgb, hay, 0.42 + 0.35 * tips);
        cover.rgb = mix(cover.rgb, litter, meadow_variation * margin * 0.7);
        surface = mix(surface, cover, coverage);
        // Let the two deposits run together in mixed groves. Moss favours
        // shaded pockets, with turf still showing through the thinner edges.
        // The apron carries the two litter weights in the mesh UV channels.
        vec2 fall = mix(texture(forest_floor, (p + warp * 0.53) / map_size).rg, UV, apron);
        float shade = max(fall.r, fall.g);
        shade = max(shade, habitat.b * smoothstep(0.29, 0.76, clumps.g + vein) * 0.68);
        float mat = smoothstep(0.06, 0.72, shade + (clumps.b - 0.5) * 0.44 + (blades.a - 0.48) * 1.48);
        mat *= smoothstep(0.0, 0.18, shade) * (1.0 - solid) * shelf * (1.0 - track);
        float pine = fall.g / max(fall.r + fall.g, 0.001);
        vec3 mulch = mix(ground.rgb, hay, 0.14) * mix(vec3(0.86, 0.77, 0.47), vec3(0.65, 0.57, 0.35), pine);
        float moss = smoothstep(0.34, 0.67, clumps.r * 0.6 + moisture * 0.4 + (cover.a - 0.44) * 1.45);
        vec3 velvet = mix(blades.rgb, cover.rgb, 0.38) * vec3(0.76, 0.99, 0.7);
        surface = mix(surface, vec4(mix(mulch, velvet, moss * 0.88), blades.a + moss * 0.09), mat * 0.87);
    }

    if (has_roads || has_foundations) {
        // The narrow wheel grooves follow the bend closely. Erosion works on a
        // wider scale at the verges, exposing scattered gravel through grass.
        vec4 chips = LAYER(gravel, 3.0, p.yx * 1.36 + warp * 0.075);
        float erosion = (patch_field.g - 0.5) * 0.51 + (drift.a - 0.45) * 0.74 + (chips.a - 0.48) * 0.39;
        float lane = smoothstep(0.10, 0.51, road.r + erosion * 0.85) * smoothstep(0.0, 0.15, road.r);
        float yard = smoothstep(0.10, 0.88, road.b + erosion * 1.45) * smoothstep(0.0, 0.2, road.b);
        float shoulder = 1.0 - smoothstep(0.37, 0.59, road.r + erosion * 0.46);
        float rut = smoothstep(0.13, 0.81, road.g + (detail.r - 0.5) * 0.17);
        float wear = smoothstep(0.36, 0.65, detail.b + (broad.g - 0.5) * 0.63 + (ground.a - 0.5) * 0.68);
        float rim = smoothstep(0.02, 0.35, road.g) * (1.0 - rut);
        rut *= 0.42 + 0.58 * wear;
        // Fine packed gravel in the yard, coarser fragments on the verge.
        vec4 grit_mix = mix(gravel_sample, chips, 0.38 + 0.35 * yard);
        float gravel_amount = max(0.78 * yard, shoulder * (0.89 - 0.15 * yard));
        gravel_amount = clamp(gravel_amount + 0.08 + (chips.a - 0.51) * 1.1 + (detail.g - 0.5) * 0.48, 0.0, 1.0);
        vec4 roadbed = mix(ground, grit_mix, gravel_amount);
        roadbed.rgb *= 1.0 + color_gain * (0.25 + 0.18 * (wear - 0.5) + 0.17 * yard
                         + 0.16 * rim - rut * 0.54 * (1.0 - 0.53 * yard));
        roadbed.a += 0.085 * rim - 0.22 * rut;
        // Dust driven into the gravel by repeated turns, with darker, fresher impressions.
        float scuff = smoothstep(0.02, 0.32, road.a);
        float tread = smoothstep(0.28, 0.91, road.a + (chips.a - 0.5) * 0.49);
        roadbed.rgb = mix(roadbed.rgb, ground.rgb * 1.14, 0.54 * scuff);
        roadbed.rgb *= 1.0 - color_gain * (0.17 * scuff + 0.53 * tread) * (0.68 + 0.32 * wear);
        roadbed.a -= 0.29 * tread + 0.07 * scuff;
        float strength = max(lane * (1.0 - 0.92 * encroach), yard) * (1.0 - solid) * smoothstep(0.73, 0.95, n.y);
        surface = mix(surface, roadbed, strength);
        float bank = smoothstep(0.12, 0.86, UV2.x);
        surface = mix(surface, mix(ground, gravel_sample, 0.52 + 0.26 * pebbles), bank);
    }

    // Darken the recessed fill between slabs and the loose gravel against the wall.
    float contact = smoothstep(0.0, 0.58, brush.a) * (1.0 - solid);
    surface.rgb *= 1.0 - contact * mix(0.42, 0.15, smoothstep(0.62, 0.99, abs(n.y)));
    shadow = mix(shadow, smoothstep(0.09, 0.58, foundation.g), foundation.r);
    surface.rgb *= (1.0 - (OUTPUT_IS_SRGB ? 0.4 : 0.64) * shadow) * (1.0 - 0.28 * foot);
    if (terrain_occlusion.x > 0.0) {
        // Keep the rim bright above its own footprint, but retain the deep
        // recesses in the rock profile even where two shelves overlap.
        float rise = smoothstep(0.0, max(0.32, levels.y - levels.x), world_position.y - levels.x);
        float cavity = solid * COLOR.b * (1.0 - COLOR.g);
        vec2 horizon = relief_map.ba * (1.0 - 0.68 * rise * wall);
        surface.rgb *= terrain_light(horizon, cavity, 1.0 - apron);
    }

    float large_scale = LAYER(soil, 0.0, (p + vec2(p.y * 0.41, 0.0)) * 0.071).r;
    vec4 fog = landscape_fog(p / map_size, distance_out, cover_pattern);
    float visibility = 1.0 - fog.a;
    EMISSION = OUTPUT_IS_SRGB ? fog.rgb : fog.rgb * fog.rgb;
    ALBEDO = surface.rgb * mix(0.83, 1.12, smoothstep(0.16, 0.65, large_scale)) * visibility;
    ROUGHNESS = mix(0.94, 0.8, rock_amount);
    SPECULAR = 0.22 * visibility;

    if (has_water && world_position.y < 0.08 && abs(n.y) > 0.78) {
        // The current flows south. Two frequencies break up the reflection,
        // with a thin intermittent foam line on the gravel at the water's edge.
        vec2 flow = p - vec2(0.0, TIME * 0.41);
        vec2 eddy = texture(cover_pattern, mat2(vec2(0.031, 0.014), vec2(-0.013, 0.025)) * flow).rg - 0.5;
        vec2 swell = flow + vec2(eddy.y * 2.3 + 0.66 * sin(flow.y * 0.4 + flow.x * 0.17),
                                 eddy.x * 0.57 + 0.14 * sin(flow.x * 0.78 + flow.y * 0.18));
        vec2 ripple = texture(cover_pattern, swell * vec2(0.18, 0.63) + warp * 0.12 + eddy * 0.16).rg;
        float chop = texture(cover_pattern, swell.yx * vec2(1.13, 0.32) + ripple * 0.13 + TIME * 0.08).g;
        float depth = texture(river_depth, (p + warp * 1.25) / map_size).r;
        float wet = smoothstep(0.042, 0.115, depth + (chop - 0.5) * 0.035);
        float shallows = smoothstep(0.07, 0.95, depth + (broad.g - 0.5) * 0.28);
        vec3 water = mix(vec3(0.28, 0.51, 0.44), vec3(0.085, 0.285, 0.345), shallows);
        float crest = smoothstep(0.64, 0.89, 0.52 * chop + 0.48 * ripple.r + eddy.y * 0.22);
        float foam = (1.0 - smoothstep(0.0, 0.065, abs(depth - 0.105))) * ripple.g;
        water += vec3(0.55, 0.66, 0.71) * (crest * 0.23 + foam * 0.56 + 0.085 * ripple.g);
        water *= 0.92 + 0.13 * broad.r - 0.36 * shadow + eddy.x * 0.12;
        float beach = smoothstep(0.001, 0.055, depth) * (1.0 - wet);
        ALBEDO = mix(ALBEDO, ground.rgb * vec3(1.35, 1.28, 1.08) * visibility, beach);
        ALBEDO = mix(ALBEDO, (OUTPUT_IS_SRGB ? water : water * water) * visibility, wet);
        ROUGHNESS = mix(ROUGHNESS, 0.33, wet);
        SPECULAR = mix(SPECULAR, 0.49 * visibility, wet);
        surface.a = mix(surface.a, 0.5 + (chop + ripple.r) * 0.12, wet);
    }

    if (preview_moisture) {
        vec3 hue = mix(vec3(0.82, 0.42, 0.13), vec3(0.79, 0.82, 0.62), smoothstep(0.0, 0.5, habitat.r));
        hue = mix(hue, vec3(0.04, 0.40, 0.66), smoothstep(0.5, 1.0, habitat.r));
        ALBEDO = mix(hue, surface.rgb, apron);
    }

    // Both sides share the material. The signed distance keeps the glow on
    // the decorative side, including where two sides meet at a corner.
    if (boundary_hint.w > 0.0) {
        vec2 side = min(p, map_size - p);
        float edge = min(side.x, side.y);
        float pixel = max(length(vec2(dFdx(edge), dFdy(edge))), 0.00001);
        float scale = max(1.0, VIEWPORT_SIZE.y / 900.0);
        float offset = edge / min(pixel * scale, 0.12);
        if (offset > -17.0 && offset < 5.0) {
            float reach = boundary_hint.z * VIEWPORT_SIZE.y;
            float range_px = length((SCREEN_UV - boundary_hint.xy) * VIEWPORT_SIZE);
            float focus = 1.0 - smoothstep(0.1 * reach, reach, range_px);
            float line = 1.0 - smoothstep(0.55, 1.65, abs(offset));
            float halo = 1.0 - smoothstep(0.0, 1.0, abs(offset) / (offset < 0.0 ? 17.0 : 5.0));
            // Keep explored edges legible without tracing cliffs under the shroud.
            float known = 1.0 - smoothstep(0.72, 0.98, fog.a);
            float amount = boundary_hint.w * focus * known * (0.32 * halo + 0.68 * line);
            vec3 amber = mix(vec3(0.95, 0.31, 0.045), vec3(1.0, 0.79, 0.36), line);
            ALBEDO *= 1.0 - amount;
            EMISSION = mix(EMISSION, OUTPUT_IS_SRGB ? amber : amber * amber, amount);
        }
    }

    // Surface-gradient bump mapping works on both the ground and the projected cliff material.
    vec3 dx = dFdx(VERTEX);
    vec3 dy = dFdy(VERTEX);
    vec3 rx = cross(dy, NORMAL);
    vec3 ry = cross(NORMAL, dx);
    float determinant = dot(dx, rx);
    float height = surface.a * relief_strength + relief;
    vec3 gradient = (dFdx(height) * rx + dFdy(height) * ry) * sign(determinant);
    NORMAL = normalize(NORMAL * max(abs(determinant), 0.000001) - gradient);
}
