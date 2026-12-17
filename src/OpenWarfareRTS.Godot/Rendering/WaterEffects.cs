using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Local water details. Static waves belong to the scenery. Moving foam is sampled
/// from the observer's interpolated poses and vanishes on loss of contact.</summary>
internal sealed class WaterEffects
{
    private readonly ShaderMaterial _material;
    private readonly PlaneMesh _plane;
    private readonly NavigationGrid _floor;
    private readonly ShoreField _shore;
    private readonly float _shallowWidth;
    private readonly int _water;
    private readonly float _level, _cell;
    private readonly ColoredMeshBatch _stones, _wakes, _spray;
    private readonly Dictionary<EntityId, Track> _tracks = [];
    private readonly List<EntityId> _removed = [];
    private readonly List<Sample> _samples = [];
    internal ShoreWake Plants { get; } = new();
    internal Vector3 PlantMotion { get; init; }
    private ImageTexture? _plantTexture;
    private Image? _plantImage;

    // Keep the address with the tint so clearing and restoring a batch preserves it.
    // BA carry integer texel coordinates. The original blue tint lives in the texture.
    internal Color AddPlant(Vector3 root, Color tint)
    {
        int id = Plants.Add(new(root.X / _cell, root.Z / _cell), (byte)tint.B8);
        return new(tint.R, tint.G, id % ShoreWake.Width, id / ShoreWake.Width);
    }

    internal void BindPlants(ShaderMaterial material)
    {
        if (Plants.Count == 0) return;
        Plants.Seal();
        _plantImage = Image.CreateFromData(ShoreWake.Width, Plants.Height, false, Image.Format.Rgba8, Plants.Pixels);
        _plantTexture = ImageTexture.CreateFromImage(_plantImage);
        material.SetShaderParameter("plant_wake", _plantTexture);
        material.SetShaderParameter("plant_motion", new Vector4(PlantMotion.X, PlantMotion.Y, PlantMotion.Z, _cell));
    }
    private double _time;
    private uint _viewer;
    private long _frame;

    private sealed class Track
    {
        internal long Frame;
        internal Vector2 Last, Direction, Tangent;
        internal float Travel;
        internal float Power;
        internal bool Wet;
        internal double Time;
    }

    private readonly record struct Sample(Track Owner, Vector2 Point, Vector2 Direction,
        float Beam, float Power, double Start, bool Entry, float Curvature = 0);

    internal int WakeCount { get; private set; }
    internal int SplashCount { get; private set; }
    internal int StoneCount => _stones.Node.Multimesh.VisibleInstanceCount;
    internal WaterReflections? Reflections { get; }
    internal void UseFog(FogWorldView fog)
    {
        fog.UseSurfaceFog(_material);
        if (Reflections != null) fog.UseSurfaceFog(Reflections.Surface);
    }

    internal WaterEffects(Node parent, NavigationGrid floor, int water, ShaderMaterial terrain, ShoreField shore,
        float reflectionStrength = 0, float reflectionDistortion = .35f)
    {
        _floor = floor;
        _shore = shore;
        _shallowWidth = terrain.GetShaderParameter("water_widths").AsVector2().X;
        _water = water;
        _level = terrain.GetShaderParameter("water_level").AsSingle();
        _cell = terrain.GetShaderParameter("water_cell").AsSingle();
        _material = new ShaderMaterial { Shader = new Shader { Code = ShaderCode } };
        foreach (string key in new[] { "shore_field", "map_size", "water_motion", "cover_pattern" })
            _material.SetShaderParameter(key, terrain.GetShaderParameter(key));
        if (reflectionStrength > 0 && DisplayServer.GetName() != "headless" && !terrain.GetShaderParameter("preview_shore").AsBool())
            Reflections = new(parent, terrain, reflectionStrength, reflectionDistortion);
        _plane = new PlaneMesh { Size = Vector2.One * 2, Material = _material };
        _stones = Batch(parent, _plane, "StoneWaves");
        _wakes = Batch(parent, _plane, "HullWaves");
        _spray = Batch(parent, new SphereMesh { RadialSegments = 5, Rings = 2, Material = _material }, "BowSpray");
    }

    internal float DraftAt(Vector3 position, float maximum)
    {
        if (Math.Abs(position.Y - _level) >= .09f * _cell) return 0; // Bridge deck or airborne.
        return _cell * _shore.DraftAt(new(position.X / _cell, position.Z / _cell), _shallowWidth, maximum / _cell);
    }

    private static ColoredMeshBatch Batch(Node parent, Mesh mesh, string name)
    {
        var batch = new ColoredMeshBatch(mesh, name, preserveMaterials: true, customData: true);
        batch.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        parent.AddChild(batch.Node);
        return batch;
    }

    private Vector3 Surface(Vector2 p) => new(p.X, _level + .014f * _cell, p.Y);

    internal void AddStone(Transform3D transform) =>
        Obstacle(_stones, transform.Origin, Math.Max(transform.Basis.X.Length(), transform.Basis.Z.Length()));

    internal void FinishStones() => _stones.Publish();

    internal void AddPiers(Node parent, IReadOnlyList<Vector3> piers, float radius)
    {
        var waves = Batch(parent, _plane, "PierWaves");
        foreach (var pier in piers) Obstacle(waves, pier, radius);
        waves.Publish();
    }

    private void Obstacle(ColoredMeshBatch batch, Vector3 position, float radius)
    {
        float reach = radius * 4.8f;
        batch.Add(Surface(new(position.X, position.Z)), new(reach, 1, reach), 0,
            new(0, 0, Math.Clamp(radius / (.21f * _cell), .35f, 1), 0));
    }

    internal void Begin(uint viewer, long tick, float alpha, int rate)
    {
        double now = (tick + (double)alpha) / rate;
        if (_viewer != viewer || now < _time || now - _time > .5)
        {
            _tracks.Clear();
            _samples.Clear();
        }
        _viewer = viewer;
        _time = now;
        _frame++;
        _wakes.Clear();
        _spray.Clear();
        Reflections?.Begin();
    }

    internal void Observe(EntityId id, Vector3 position, float radius, bool ship, PackedScene? model = null, Node3D? visual = null)
    {
        var point = new Vector2(position.X, position.Z);
        int x = Mathf.FloorToInt(point.X / _cell), y = Mathf.FloorToInt(point.Y / _cell);
        bool wet = (uint)x < _floor.Width && (uint)y < _floor.Height &&
            Math.Abs(position.Y - _level) < .09f * _cell && _floor.TerrainAt(y * _floor.Width + x) == _water;
        if (wet && model != null && visual != null) Reflections?.Hull(model, visual);
        if (!_tracks.TryGetValue(id, out var track))
        {
            _tracks.Add(id, new() { Frame = _frame, Wet = wet, Last = point, Time = _time });
            return;
        }
        track.Frame = _frame;
        var step = point - track.Last;
        float dt = (float)(_time - track.Time);
        float distance = step.Length();
        if (dt > 0 || distance > 0)
        {
            track.Direction = step.Normalized();
            track.Power = dt > 0 && distance < _cell * 1.8f
                ? Math.Clamp(distance / (dt * 2.6f * _cell), 0, 1) : 0;
        }
        float beam = ship ? radius * .32f : radius * .58f;
        float power = track.Power;
        // Never join teleport endpoints or draw the approach across dry land.
        if (wet && power > .01f)
        {
            var direction = track.Direction;
            if (!track.Wet && !ship)
                Emit(new(track, point + direction * radius * .55f, direction, beam, power, _time, true));
            if (track.Wet)
            {
                // Carry distance, not a chord to the previous stamp. Even a U-turn
                // inside one spacing must count both legs of the trip.
                float spacing = Math.Max(.11f * _cell, .52f * beam);
                float travelled = track.Travel + distance;
                while (travelled >= spacing)
                {
                    travelled -= spacing;
                    var tangent = direction;
                    float curvature = 0;
                    if (track.Tangent.Dot(direction) > 0)
                    {
                        tangent = track.Tangent.Lerp(direction, .54f).Normalized();
                        curvature = tangent.Cross(track.Tangent) / spacing;
                    }
                    track.Tangent = tangent;
                    Emit(new(track, point - direction * travelled, tangent, beam, power,
                        _time - dt * travelled / distance, false, curvature));
                }
                track.Travel = travelled;
            }
            // The bow wave stays attached to the interpolated hull between samples.
            Stamp(point + direction * radius * .59f, direction, beam * 1.85f, radius * .79f,
                new(1, 0, power, 0));
        }
        if (!wet || !track.Wet || distance >= _cell * 1.8f || dt <= 0 && distance > 0)
        {
            track.Travel = 0;
            track.Tangent = Vector2.Zero;
        }
        track.Wet = wet;
        track.Last = point;
        track.Time = _time;
    }

    private void Emit(Sample sample)
    {
        if (_samples.Count < 8192) _samples.Add(sample);
    }

    private void Stamp(Vector2 point, Vector2 direction, float width, float length, Color data) =>
        _wakes.Add(Surface(point), new(width, 1, length), Mathf.Atan2(direction.X, direction.Y), data);

    internal void End()
    {
        _removed.Clear();
        foreach (var (id, track) in _tracks)
            if (track.Frame != _frame) _removed.Add(id);
        foreach (var id in _removed) _tracks.Remove(id);
        WakeCount = SplashCount = 0;
        bool resetPlants = Plants.Active != 0;
        Plants.Clear();
        int live = 0;
        for (int i = 0; i < _samples.Count; i++)
        {
            var s = _samples[i];
            float seconds = (float)(_time - s.Start);
            float age = seconds / (s.Entry ? 1.05f : 2.45f);
            if (age >= 1 || s.Owner.Frame != _frame) continue;
            _samples[live++] = s;
            if (s.Entry)
            {
                SplashCount++;
                float reach = s.Beam * (1.35f + 3.6f * age);
                Stamp(s.Point, s.Direction, reach, reach, new(3, age, s.Power, 0));
                if (seconds < .64f) Spray(s, seconds);
            }
            else
            {
                WakeCount++;
                float width = s.Beam * 1.82f + seconds * _cell * (.35f + .46f * s.Power);
                if (_plantTexture != null && PlantMotion.Z > 0)
                    Plants.Section(new(s.Point.X / _cell, s.Point.Y / _cell), new(s.Direction.X, s.Direction.Y),
                        width / _cell, seconds, age, s.Power);
                float bend = Math.Clamp(s.Curvature * width, -1.5f, 1.5f);
                float length = Math.Max(.19f * _cell, s.Beam * .85f) * (1 + age);
                Stamp(s.Point, s.Direction, width, length * (1 + .48f * Math.Abs(bend)),
                    new(2, age, s.Power, bend));
            }
        }
        if (live < _samples.Count) _samples.RemoveRange(live, _samples.Count - live);
        if (_plantTexture != null && (resetPlants || Plants.Active != 0))
        {
            Plants.Finish();
            _plantImage!.SetData(ShoreWake.Width, Plants.Height, false, Image.Format.Rgba8, Plants.Pixels);
            _plantTexture.Update(_plantImage);
        }
        _wakes.Publish();
        _spray.Publish();
        Reflections?.End();
    }

    private void Spray(Sample s, float seconds)
    {
        for (int i = 0; i < 48; i++)
        {
            float seed = Mathf.PosMod(i * .618034f, 1);
            float side = (i & 1) == 0 ? 1 : -1;
            var ray = s.Direction.Rotated(side * (.46f + seed * 1.1f));
            float t = seconds - i % 5 * .023f;
            float lift = (.93f + 1.66f * Mathf.PosMod(i * .414214f, 1)) * (.68f + .48f * s.Power);
            float h = t * (lift - 5.2f * t);
            if (h <= 0) continue;
            var p = s.Point + ray * (s.Beam * .74f + _cell * t * (1.26f + 1.02f * seed));
            float size = _cell * (.017f + .037f * seed);
            _spray.Add(Surface(p) + Vector3.Up * h * _cell, new(size, size * 1.8f, size), 0,
                new(4, 0, s.Power, 0));
        }
    }

    private const string ShaderCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, depth_draw_never;
        uniform sampler2D shore_field : filter_linear, repeat_disable;
        uniform sampler2D cover_pattern : filter_linear_mipmap, repeat_enable;
        uniform sampler2D fog_mask : filter_linear, repeat_disable;
        uniform bool fog_enabled = false;
        uniform vec2 map_size;
        uniform vec3 water_motion;
        varying vec2 world;
        varying vec2 local;
        varying flat vec4 wave;
        varying flat vec2 center;
        void vertex() {
            center = MODEL_MATRIX[3].xz;
            local = VERTEX.xz;
            world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
            wave = INSTANCE_CUSTOM;
        }
        void fragment() {
            vec2 uv = world / map_size;
            vec4 field = texture(shore_field, uv);
            float wet = smoothstep(-0.09, 0.13, field.r * 16.0 - 4.0);
            float fog = fog_enabled ? texture(fog_mask, uv).a : 0.0;
            float age = wave.y;
            vec2 q = local;
            // Use one velocity per pier. Advecting each pixel independently
            // stretches the contact pattern over the course of a long match.
            vec2 flow = wave.x < 0.5 ? (texture(shore_field, center / map_size).ba * 2.0 - 1.0) * water_motion.x : vec2(0.0);
            vec2 drift = wave.x < 0.5 ? flow * TIME * 0.43 : vec2(age * 0.27);
            vec2 swirl = texture(cover_pattern, world * 0.43 - drift * 0.29).gb - 0.5;
            vec2 noise = texture(cover_pattern, world * 1.29 + swirl * 0.48 - drift).rg - 0.5;
            float grain = texture(cover_pattern, mat2(vec2(3.71, 1.22), vec2(-1.32, 3.42)) * world
                                  + noise * 0.51 + swirl * 0.82 - drift).b;
            float white = 0.0;
            float haze = 0.0;
            if (wave.x < 0.5) {
                // Reflected upstream arcs and two narrow downstream foam filaments.
                vec2 axis = flow / max(0.001, length(flow));
                float along = dot(q, axis);
                float across = abs(dot(q, vec2(axis.y, -axis.x)));
                float r = length(q) + 0.068 * noise.x;
                float phase = (r - 0.16 * along) * 3.9 - TIME * (0.54 + length(flow));
                float arcs = smoothstep(0.12, 0.28, r) * (1.0 - smoothstep(0.27, 0.87, r));
                float edge = 1.0 - smoothstep(0.01, 0.085, abs(r - 0.255));
                float tail = 1.0 - smoothstep(0.01, 0.13, abs(across - 0.18 - along * 0.21 + noise.g * 0.16));
                tail *= smoothstep(0.04, 0.29, along) * (1.0 - smoothstep(0.31, 1.0, along));
                white = 0.58 * edge + arcs * smoothstep(0.39, 0.97, cos(phase * TAU)) * 0.6 + tail * 0.42;
                haze = arcs * 0.28;
            } else if (wave.x < 1.5) {
                float bow = abs(q.y - 0.5 + q.x * q.x * 1.79 + noise.x * 0.16);
                white = (1.0 - smoothstep(0.03, 0.27, bow)) * (1.0 - smoothstep(0.56, 1.0, abs(q.y)));
                haze = (1.0 - smoothstep(0.14, 0.45, bow)) * (1.0 - abs(q.y)) * 0.32;
            } else if (wave.x < 2.5) {
                // Sections fan out on the outside and overlap inside a bend.
                float inside = q.x * wave.w;
                float along = 1.0 - smoothstep(0.14, 1.0, abs(q.y) * (1.0 + max(inside, 0.0)));
                along *= clamp(1.0 - inside, 0.24, 1.0) / (1.0 + 0.21 * abs(wave.w));
                float ridge = abs(abs(q.x + noise.r * 0.098 + swirl.g * 0.16) - 0.63);
                float wash = 1.0 - smoothstep(0.04, 0.36, abs(q.x + noise.y * 0.22 + swirl.x * 0.23));
                white = along * (0.49 * (1.0 - smoothstep(0.01, 0.19, ridge)) + 0.32 * wash);
                white *= clamp(0.84 + 1.65 * swirl.x + 0.53 * noise.g, 0.24, 1.42);
                haze = along * (1.0 - smoothstep(0.12, 0.87, abs(q.x))) * (0.20 + 0.18 * swirl.y);
            } else if (wave.x < 3.5) {
                float r = length(q) + noise.r * 0.12;
                white = 1.0 - smoothstep(0.014, 0.155, abs(r - 0.74));
                haze = (1.0 - smoothstep(0.21, 0.71, r)) * 0.73;
            } else {
                white = 1.0;
                wet = 1.0;
            }
            float foam = white * smoothstep(0.17, 0.78, grain + noise.y * 0.61);
            if (wave.x > 3.5) foam = 0.81;
            vec3 tint = mix(vec3(0.34, 0.73, 0.75), vec3(0.94, 1.0, 0.98), smoothstep(0.02, 0.53, foam));
            ALBEDO = OUTPUT_IS_SRGB ? tint : tint * tint;
            float sight = wave.x < 0.5 ? 1.0 - fog : 1.0 - smoothstep(0.06, 0.56, fog);
            ALPHA = wet * sight * (1.0 - smoothstep(0.06, 1.0, age)) * wave.z
                  * clamp((foam + haze) * water_motion.z, 0.0, 0.94);
        }
        """;
}
