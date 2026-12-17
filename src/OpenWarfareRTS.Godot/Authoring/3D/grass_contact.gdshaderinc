// Each tuft retains its atlas address when a clearing compacts the MultiMesh.
// RG is the signed push in world XZ, B is compression, A restores the blue tint.
uniform sampler2D grass_contacts : filter_nearest, repeat_disable;

float bend_contact(inout vec3 v, vec3 rest, mat4 model, vec3 contact) {
    vec2 push = (contact.rg * 255.0 - 128.0) / 127.0;
    float pressure = max(contact.b, dot(push, push));
    if (pressure < 0.0001 || rest.y <= 0.0) return 0.0;
    float flex = smoothstep(0.0, 0.09, rest.y);
    v = mix(v, rest, pressure);
    vec2 shift = push * rest.y * length(model[1].xyz) * (0.53 + 0.47 * flex);
    v.xz += vec2(dot(shift, model[0].xz), dot(shift, model[2].xz)) /
            vec2(dot(model[0].xyz, model[0].xyz), dot(model[2].xyz, model[2].xyz));
    v.y *= 1.0 - contact.b * (0.78 + 0.16 * flex);
    return pressure;
}
