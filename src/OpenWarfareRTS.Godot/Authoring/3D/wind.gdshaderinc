#define OPENRTS_WIND
uniform vec4 wind_field = vec4(0.0); // direction XZ, cells per world unit, strength
uniform float wind_speed = 0.0;
uniform vec3 wind_sway = vec3(0.0); // grass, shrubs, crowns

// Two oblique fronts and a shorter ripple. All three travel downwind at the
// same speed. Whole cycles keep TIME's default hourly rollover continuous.
vec2 wind_sample(vec2 world, float delay) {
    vec2 p = world * wind_field.z;
    float along = dot(p, wind_field.xy);
    float across = dot(p, vec2(-wind_field.y, wind_field.x));
    vec3 frequency = vec3(0.048, 0.079, 0.193);
    vec3 cycles = round(3600.0 * wind_speed * frequency);
    vec3 wave = sin(TAU * (frequency * along + vec3(0.009, -0.033, 0.066) * across
                    - cycles * ((TIME - delay) / 3600.0)));
    float gust = smoothstep(-0.3, 0.93, dot(wave, vec3(0.56, 0.34, 0.10)));
    return vec2(0.10 + 0.86 * gust + 0.14 * wave.z, 0.11 * wave.y + 0.08 * wave.z);
}

vec2 wind_vector(vec2 sample_wind) {
    return wind_field.w * (wind_field.xy * sample_wind.x + vec2(-wind_field.y, wind_field.x) * sample_wind.y);
}

// Profile numbers: 1 grass, 2 shrubs, 3 conifers, 4 broadleaf trees.
// Evaluate the main gust at the root, so a branch and its leaves bend together.
float bend_plant(inout vec3 v, mat4 model, float profile) {
    bool tree = profile > 2.5;
    bool grass = profile < 1.5;
    float delay = grass ? 0.0 : (tree ? (profile < 3.5 ? 0.38 : 0.30) : 0.13);
    float h = max(0.0, v.y - (tree ? 0.38 : 0.0));
    float flex = grass ? wind_sway.x * 0.51 : wind_sway.y * 0.23;
    if (tree) flex = wind_sway.z * (profile < 3.5 ? 0.062 : 0.088);
    if (h <= 0.0 || flex <= 0.0) return 0.0;

    vec2 w = wind_sample(model[3].xz, delay);
    vec2 gust = wind_vector(w);
    // Sample a travelling flutter at the tips. Use world axes even for
    // randomly rotated clumps on slopes and non-uniform instance scales.
    vec2 x = model[0].xz;
    vec2 z = model[2].xz;
    vec2 tip = x * v.x + z * v.z;
    vec2 ripple = wind_field.xy * 0.32 + vec2(-wind_field.y, wind_field.x) * 0.49;
    float flutter = sin(TAU * (dot((model[3].xz + tip) * wind_field.z, ripple)
                        - round(wind_speed * 1152.0) * ((TIME - delay) / 3600.0)));
    float weight = smoothstep(0.0, tree ? 2.4 : (grass ? 0.18 : 0.46), h);
    vec2 bend = gust * flex * (0.32 + 0.68 * weight);
    bend += vec2(-gust.y, gust.x) * (flex * flutter * weight * (tree ? 0.14 : 0.23));
    bend *= inversesqrt(1.0 + dot(bend, bend));
    vec2 shift = bend * h * length(model[1].xyz);
    // Project the wind onto the slope via the orthogonal 3D basis, undoing scale.
    v.xz += vec2(dot(shift, x), dot(shift, z)) /
            vec2(dot(model[0].xyz, model[0].xyz), dot(model[2].xyz, model[2].xyz));
    v.y -= 0.5 * h * dot(bend, bend);
    return weight * flex * wind_field.w * (w.x + 0.3 * flutter);
}
