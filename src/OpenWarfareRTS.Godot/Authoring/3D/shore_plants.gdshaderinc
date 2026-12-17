// One sample per root, shared by every vertex including seed heads and petals.
uniform sampler2D plant_wake : filter_nearest, repeat_disable;
uniform vec4 plant_motion = vec4(0.0); // reeds, lilies, wake response, cell size

float move_shore_plant(inout vec3 v, mat4 model, vec4 data, bool floating) {
    vec4 texel = texelFetch(plant_wake, ivec2(data.ba + 0.5), 0);
    vec3 wave = (texel.rgb * 255.0 - 128.0) * (plant_motion.z / 127.0);
    vec2 root = model[3].xz / plant_motion.w;
    vec2 x = model[0].xz;
    vec2 z = model[2].xz;
    // Broad gusts travel across a stand, with smaller, out-of-phase ripples.
    float phase = TIME * (TAU / 3600.0);
    float slow = sin(dot(root, vec2(0.87, 0.41)) - phase * 832.0);
    float fast = sin(dot(root, vec2(-1.32, 2.71)) - phase * 1457.0 + data.r * 1.7);
    vec2 offset;
    if (floating) {
        float sway = plant_motion.y;
        offset = vec2(0.016 * slow, 0.011 * fast) * sway + wave.xy * 0.072;
        // Rock around the stem. Lift the centre before tilting to keep the rim above water.
        vec2 tilt = vec2(slow, fast) * (0.036 * sway) + wave.xy * 0.19;
        vec2 radial = x * v.x + z * v.z;
        float lift = 0.004 * sway * (slow + fast) + 0.035 * wave.z;
        lift = max(lift, length(tilt) * 0.18 - 0.009);
        v.y += (plant_motion.w * lift - dot(radial, tilt)) / model[1].y;
        offset += tilt * v.y * model[1].y / plant_motion.w;
    } else {
        // The base stays pinned. Bend taller stems farther than the short fringe.
        float h = max(v.y, 0.0);
        vec2 wind = vec2(0.103 * slow + 0.041 * fast, 0.052 * slow - 0.029 * fast);
#ifdef OPENRTS_WIND
        if (wind_field.z > 0.0) wind = 0.19 * wind_vector(wind_sample(model[3].xz, 0.06));
#endif
        offset = h * (0.53 + h) * (plant_motion.x * wind + wave.xy * 0.29);
        v.y -= dot(offset, offset) * 0.5;
    }
    // Invert the horizontal rotation and non-uniform scale of the upright instance.
    v.xz += plant_motion.w * vec2(dot(offset, x), dot(offset, z)) / vec2(dot(x, x), dot(z, z));
    return texel.a;
}
