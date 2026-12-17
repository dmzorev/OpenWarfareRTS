// OpenRtsWater supplies one field for the terrain, including the floor under bridges.
uniform bool has_water = false;
uniform bool preview_shore = false;
uniform sampler2D shore_field : filter_linear, repeat_disable;
uniform vec3 water_deep : source_color;
uniform vec3 water_shallow : source_color;
uniform vec3 bank_sand : source_color;
uniform vec2 water_widths;
uniform vec3 water_motion; // speed, wave amplitude, foam
uniform float water_level;
uniform float water_cell = 1.0;

uniform sampler2D bed_pattern : filter_linear_mipmap, repeat_enable;
uniform float bed_visibility = 0.0;
uniform float bed_scale;
uniform vec2 bed_axis;
uniform vec4 bed_layers; // sandbars, silt, submerged stones, pondweed
uniform vec3 bed_silt : source_color;
uniform vec3 bed_weed : source_color;
uniform vec3 bed_caustics = vec3(0.0, 1.0, 1.0); // strength, spacing in cells, speed

// Approximate the focusing of light by three intersecting wave trains.
// Where either principal stretch of the projected rays vanishes, a bright fold forms.
float caustic_light(vec2 channel) {
    vec2 p = channel / max(0.3, bed_caustics.y);
    // Whole cycles in 180 s keep 0.05 speed steps seamless at the 3600 s TIME reset.
    float time = TIME * bed_caustics.z * (TAU / 180.0);
    vec3 warp = sin(p.x * vec3(3.2, -2.6, 4.3) + p.y * vec3(2.4, 4.1, -1.5)
                    + time * vec3(-19.0, -26.0, 15.0));
    p += 0.19 * warp.xy + 0.13 * warp.z * vec2(1.0, -0.8);
    vec3 wave = cos(p.x * vec3(7.5, 3.2, -4.7) + p.y * vec3(0.0, 5.54, 8.14)
                    + time * vec3(23.0, -40.0, -32.0));
    vec3 curvature = wave * (vec3(0.96, 0.83, 0.74) + 0.32 * warp.yzx);
    float mean = 1.0 + 0.5 * (curvature.x + curvature.y + curvature.z);
    vec3 delta = curvature.xyz - curvature.yzx;
    float spread = sqrt(0.125 * dot(delta, delta));
    float focus = abs(mean) - spread;
    return 1.0 / (1.0 + 44.0 * focus * focus);
}

// Keep the sediment in world space. Ripples displace only the view through
// the surface, and a second, smaller displacement brings the leaves forward.
vec4 riverbed(sampler2D pattern, vec2 p, vec2 velocity, vec3 ripple, float waves, float line,
              float rock, vec3 reach, vec3 shoal, vec2 grain, float grit, vec3 gravel,
              float gain, float caustics, inout float depth) {
    vec2 shift = ripple.xy * waves * (0.045 + 0.13 * depth);
    vec2 q = p + shift;
    vec2 across = vec2(bed_axis.y, -bed_axis.x);
    vec2 channel = vec2(dot(q, across), dot(q, bed_axis));
    vec3 stream = texture(pattern, channel * vec2(0.114, 0.039) + reach.rb * 0.46).rgb - 0.5;
    float slack = 1.0 - smoothstep(0.14, 0.44, length(velocity));
    float shelf = 1.0 - 0.89 * rock;
    // Curved ridges pinch out downstream. A raised bar is still submerged.
    float extent = 0.5 + 1.8 * reach.r + 0.92 * stream.g + 0.17 * shoal.g;
    float axis = water_widths.x * clamp(0.35 + 0.11 * stream.r + 0.86 * reach.b, 0.07, 0.75);
    float ridge = line - axis + 0.25 * shoal.b + 0.18 * grain.x;
    float slope = mix(0.52, 1.23, smoothstep(-0.2, 0.35, ridge));
    float sandbar = (1.0 - smoothstep(0.09, 1.32, abs(ridge) * slope)) * smoothstep(0.33, 0.85, extent);
    sandbar = clamp(sandbar * bed_layers.x * shelf, 0.0, 1.0);
    depth *= 1.0 - 0.72 * sandbar * bed_visibility * (1.0 - smoothstep(0.75, 0.97, depth));
    float silt = smoothstep(-0.02, 0.32, stream.b + 0.67 * shoal.r - 0.41 * reach.r + 0.31 * grain.y);
    silt = clamp(silt * bed_layers.y * shelf * (0.34 + 0.66 * slack), 0.0, 1.0) * (1.0 - sandbar);
    float ribs = sin(channel.y * 25.0 + channel.x * 5.0 + 1.8 * sin(channel.x * 2.3 + channel.y * 0.78)
                     + reach.g * 15.0 + stream.r * 6.5 + shoal.g * 3.2 + grain.x);
    vec3 floor_color = bank_sand * (0.69 + 0.59 * sandbar + gain * (0.45 * grit + 0.29 * grain.x
                                           + 0.34 * shoal.g + 0.12 * ribs * sandbar));
    floor_color = mix(floor_color, bed_silt * (0.78 + gain * (stream.g + grain.y * 0.52)), silt);

    // Independent projections and patch masks break up repetition of the detail tile.
    vec2 cobble = texture(bed_pattern, (q + reach.gb * 0.56 + shoal.rb * 0.15) * bed_scale * 0.78).rg;
    float pocket = smoothstep(-0.16, 0.25, shoal.b + stream.r * 0.51 + rock * 0.62 - 0.29 * silt);
    float stones = clamp(bed_layers.z * (0.38 + 0.85 * pocket), 0.0, 1.0) * (1.0 - 0.64 * sandbar);
    float shade = cobble.x / max(cobble.y, 0.001);
    vec3 pebble = mix(gravel, bank_sand, 0.38) * (0.055 + 2.45 * shade * shade);
    floor_color = mix(floor_color, pebble, stones * cobble.y);

    vec2 weed_uv = channel + 0.38 * reach.rg + 0.12 * stream.bg - shift * 0.41;
    vec2 leaves = texture(bed_pattern, weed_uv * bed_scale).ba;
    float meadow = smoothstep(0.025, 0.22, shoal.r - 0.48 * stream.g + 0.39 * reach.g + 0.14 * slack);
    meadow *= smoothstep(0.42, 1.28, line) * (1.0 - 0.91 * sandbar);
    float weed = clamp(meadow * bed_layers.w, 0.0, 1.0);
    float leaf_light = leaves.x / max(leaves.y, 0.001);
    vec3 foliage = bed_weed * (0.065 + 2.83 * leaf_light * leaf_light);
    floor_color = mix(floor_color * (1.0 - gain * 0.33 * weed), foliage, weed * leaves.y);
    float detail = max(stones * cobble.y, weed * leaves.y);
    if (caustics > 0.0) {
        float sunlight = smoothstep(0.12, 1.14, line) * (1.0 - smoothstep(0.32, 0.92, depth));
        sunlight *= 1.0 - 0.65 * silt * (1.0 - detail);
        float light = caustic_light(channel);
        vec3 scatter = vec3(0.10, 0.15, 0.13) * detail;
        floor_color += gain * caustics * sunlight * (floor_color * (light - 0.21) + scatter * light);
    }
    // Warm tones are absorbed first. Keep crests and sky glints above the bed.
    vec3 absorption = mix(vec3(0.67, 0.93, 0.95), vec3(0.19, 0.68, 0.89), depth);
    float clarity = min(1.0, 0.295 + 0.53 * sandbar + 0.52 * silt + 0.36 * weed + 0.71 * detail);
    return vec4(floor_color * (OUTPUT_IS_SRGB ? sqrt(absorption) : absorption), clarity);
}

// Two overlapping time windows keep advection bounded, even along curved banks.
// The two projections are oblique and have different wavelengths.
vec3 water_ripples(sampler2D pattern, vec2 p, vec2 velocity, float phase) {
    vec2 q = p - velocity * (phase - 0.5) * 3.6;
    vec2 a = texture(pattern, mat2(vec2(0.126, 0.067), vec2(-0.035, 0.49)) * q).rg;
    vec2 b = texture(pattern, mat2(vec2(0.311, -0.212), vec2(0.097, 0.899)) * q + a * 0.19).gb;
    float capillary = texture(pattern, mat2(vec2(0.39, 0.42), vec2(-0.2, 1.94)) * q + b * 0.14).r;
    return vec3(a.x, b.x, a.y * 0.21 + b.y * 0.27 + capillary * 0.52);
}

// Blend in material space before applying fog. Relief is a world-space bump height.
// Return the actual beach, wet silt and water coverage for surface impressions.
vec3 shade_shore(sampler2D pattern, vec2 uv, vec3 point, float up, float solid, float contact,
                 float paved, vec4 gravel_texel, vec2 grain_noise, inout vec3 albedo,
                 inout float height, inout float roughness, inout float specular) {
#ifdef SHORE_FIELD_SAMPLE
    vec4 field = SHORE_FIELD_SAMPLE(uv);
#else
    vec4 field = texture(shore_field, uv);
#endif
    float d = field.r * 16.0 - 4.0;
    float z = (point.y - water_level) / water_cell;
    vec2 p = point.xz / water_cell;
    // Measure pixel size before the shoreline splits neighbouring fragments.
    float footprint = max(length(dFdx(p)), length(dFdy(p))) / max(0.3, bed_caustics.y);
    float caustics = bed_caustics.x * (1.0 - smoothstep(0.018, 0.067, footprint));
    if (d < -3.8 || z > 0.62) { return vec3(0.0); }
    vec3 reach = texture(pattern, mat2(vec2(0.031, -0.019), vec2(0.014, 0.022)) * p).rgb - 0.5;
    vec3 shoal = texture(pattern, p * vec2(0.083, 0.119) + reach.gb * 0.48).bgr - 0.5;
    float stones = gravel_texel.a - 0.48;
    float rock = smoothstep(0.17, 0.84, field.g + shoal.r * 0.22);
    float margin = d + 0.52 * shoal.g + 0.27 * grain_noise.x + 0.11 * stones;
    float gain = OUTPUT_IS_SRGB ? 0.55 : 1.0;
    float damp = 1.0 - smoothstep(0.03, 0.36, z + grain_noise.y * 0.18 + stones * 0.1);
    float bank = smoothstep(-1.6, -0.1, margin);
    albedo *= 1.0 - gain * 0.47 * damp * bank * solid;
    if (solid > 0.5 || up < 0.78 || z > 0.09) { return vec3(0.0); }

    // Broken bands of dry sand, wet silt, pebble bars and the visible submerged bed.
    float bar = smoothstep(-0.37, 0.31, shoal.b + stones * 1.17 + grain_noise.x * 0.55);
    float width = water_widths.y * clamp(0.91 + 0.96 * shoal.r + reach.b, 0.36, 1.28) * (1.0 - 0.79 * rock);
    float beach = smoothstep(-width - 0.36, -width + 0.38, margin + 0.54 * stones + 0.2 * grain_noise.y);
    beach *= smoothstep(0.0, 0.25, width) * (1.0 - paved);
    float soak = 1.0 - smoothstep(0.06, 0.81, -margin + 0.15 * shoal.r);
    vec3 sand = bank_sand * (1.0 + gain * (stones * 0.91 + 0.31 * shoal.b + 0.51 * grain_noise.x));
    vec3 bottom = mix(sand, gravel_texel.rgb, clamp(0.12 + 0.76 * bar + 0.26 * rock, 0.0, 1.0));
    bottom *= (1.0 - gain * 0.53 * soak) * (1.0 - gain * 0.58 * contact);
    albedo = mix(albedo, bottom, beach);
    roughness = mix(roughness, 0.59, soak * beach);
    height = mix(height, stones * 0.026 * water_cell, beach);
    if (margin < -0.24) { return vec3(beach, soak * beach, 0.0); }

    vec2 velocity = (field.ba * 2.0 - 1.0) * water_motion.x;
    float phase = fract(TIME / 3.6);
    vec2 curl = p + reach.gb * 1.8 + shoal.rb * 0.54;
    vec3 ripple = mix(water_ripples(pattern, curl, velocity, phase),
                      water_ripples(pattern, curl, velocity, fract(phase + 0.5)), abs(phase * 2.0 - 1.0)) - 0.5;
    float waves = water_motion.y * (0.84 + 0.52 * reach.b + 0.38 * shoal.g);
    float crest = dot(ripple, vec3(0.42, 0.24, 0.34)) * waves;
    float line = margin + 0.14 * crest;
    float wet = smoothstep(-0.09, 0.095, line);
    float depth = smoothstep(0.0, water_widths.x, line * (1.0 + rock * 1.6 + reach.r * 0.58)
                           + (shoal.b * 1.38 + reach.g) * smoothstep(0.0, 2.0, line));
    vec4 floor_tint = vec4(0.0);
    if (bed_visibility > 0.0 && depth < 0.97) {
        floor_tint = riverbed(pattern, p, velocity, ripple, waves, line, rock, reach, shoal,
                              grain_noise, stones, gravel_texel.rgb, gain, caustics, depth);
    }
    vec3 water = mix(water_shallow, water_deep, depth);
    float clarity = bed_visibility * (1.0 - smoothstep(0.03, 0.97, depth));
    water = mix(water, floor_tint.rgb, floor_tint.a * clarity);
    // Diffuse sky, scattered glints and a dark reflection under steep banks.
    float glint = smoothstep(0.16, 0.39, crest + ripple.z * 0.51 * waves);
    float sky = smoothstep(-0.32, 0.46, reach.g + shoal.r * 0.41 + crest * 0.72);
    water *= 1.0 + gain * (reach.r * 0.27 + shoal.g * 0.19 + crest * 0.7);
    water = mix(water, vec3(0.45, 0.67, 0.81), (0.04 + 0.15 * sky + 0.41 * glint) * (OUTPUT_IS_SRGB ? 1.0 : 0.36));
    float shelter = rock * (1.0 - smoothstep(0.0, 3.5, line + 0.65 * crest));
    water *= 1.0 - gain * min(0.82, 0.63 * shelter + 0.45 * contact);
    vec3 bed = bottom * vec3(0.63, 1.0, 0.89) * (1.0 + gain * crest * 0.68);
    water = mix(bed, water, 0.24 + 0.76 * smoothstep(-0.1, 1.67, line + 0.4 * shoal.r + rock));
    float surf = 1.0 - smoothstep(0.025, 0.27 + rock * 0.31, abs(line - 0.15 - rock * 0.28 - 0.34 * crest));
    float bubbles = smoothstep(-0.16, 0.24, ripple.z + 0.65 * shoal.g + 0.36 * stones);
    float foam = surf * bubbles * (0.64 + 0.26 * rock) * water_motion.z;
    water = mix(water, vec3(0.78, 0.9, 0.86), min(0.84, foam * (OUTPUT_IS_SRGB ? 1.0 : 0.66)));
    albedo = mix(albedo, water, wet);
    roughness = mix(roughness, 0.42 + 0.18 * surf, wet);
    specular = mix(specular, 0.41, wet);
    height = mix(height, crest * 0.056 * water_cell, wet);
    if (preview_shore) {
        albedo = mix(vec3(0.79, 0.34, 0.13), vec3(0.05, 0.36, 0.83), depth);
        albedo = mix(albedo, vec3(0.9), 1.0 - smoothstep(0.0, 0.08, abs(d)));
    }
    return vec3(beach, soak * beach, wet);
}
