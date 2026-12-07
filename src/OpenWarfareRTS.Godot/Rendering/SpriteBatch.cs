using Godot;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>One draw batch per frame texture/UV region, not one scene node per unit.</summary>
internal sealed class SpriteBatch
{
    internal MultiMeshInstance3D Node { get; }
    private float[] _buffer = [];
    internal int Count { get; private set; }
    internal int Capacity => _buffer.Length / 20;
    private readonly Texture2D _texture;
    private readonly Texture2D? _heightAtlas;
    private readonly float _heightRange;
    private readonly Rect2 _region;
    private readonly bool _teamPaint;
    private const string AlphaCutout = "ALPHA_SCISSOR_THRESHOLD = 0.08;";
    private static Shader? _translucentShader, _occludedShader, _visibleSpriteShader;
    internal bool HasHeightAtlas => _heightAtlas is not null;
    internal SpriteBatch Translucent() => new(_texture, _region, _teamPaint, translucent: true, heightAtlas: _heightAtlas, heightRange: _heightRange);
    internal SpriteBatch Occluded() => new(_texture, _region, _teamPaint, translucent: true, occluded: true, heightAtlas: _heightAtlas, heightRange: _heightRange);
    internal SpriteBatch(Texture2D texture, Rect2 region, bool teamPaint, bool translucent = false, bool occluded = false, int priority = 0,
        Texture2D? heightAtlas = null, float heightRange = 2)
    {
        _texture = texture; _region = region; _teamPaint = teamPaint;
        _heightAtlas = heightAtlas; _heightRange = heightRange;
        var opaque = GD.Load<Shader>("res://shaders/team_sprite.gdshader");
        var shader = opaque;
        // Cutout sprites stay in the opaque pass; fading sprites need alpha blending.
        if (translucent) shader = _translucentShader ??= new Shader { Code = shader.Code.Replace(
            AlphaCutout, "if (sample_color.a < 0.08) discard;") };
        if (occluded) shader = _occludedShader ??= new Shader
        {
            Code = shader.Code.Replace("cull_disabled;", "cull_disabled, depth_test_inverted, depth_draw_never;")
                .Replace("* COLOR.rgb;", "* COLOR.rgb * vec3(0.57, 0.62, 0.69);")
                .Replace("sample_color.a * COLOR.a * visibility;", "sample_color.a * COLOR.a * visibility * 0.58;")
        };
        var material = MakeMaterial(shader, priority);
        if (occluded)
        {
            // Restore visible opaque parts over the silhouette, including a turret covering its own hull.
            material.RenderPriority = -2;
            material.NextPass = MakeMaterial(_visibleSpriteShader ??= new Shader
            {
                Code = opaque.Code.Replace("cull_disabled;", "cull_disabled, depth_draw_never;")
                    .Replace("team = INSTANCE_CUSTOM;", "team = INSTANCE_CUSTOM;\n    POSITION = PROJECTION_MATRIX * MODELVIEW_MATRIX * vec4(VERTEX, 1.0);\n    POSITION.z += 0.000001 * POSITION.w;")
                    .Replace(AlphaCutout, "if (ALPHA < 0.08 || COLOR.a < 0.999) discard;\n    ALPHA = 1.0;")
            }, -1);
        }
        Node = new() { Multimesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true, UseCustomData = true, Mesh = new PlaneMesh { Size = Vector2.One, Material = material } } };

        ShaderMaterial MakeMaterial(Shader source, int priority = 0)
        {
            var result = new ShaderMaterial { Shader = source, RenderPriority = priority };
            result.SetShaderParameter("sprite_texture", texture);
            result.SetShaderParameter("uv_rect", new Vector4(region.Position.X, region.Position.Y, region.Size.X, region.Size.Y));
            result.SetShaderParameter("team_paint", teamPaint);
            if (_heightAtlas is not null)
            {
                result.SetShaderParameter("height_atlas", _heightAtlas);
                result.SetShaderParameter("height_range", _heightRange);
                result.SetShaderParameter("geometric_waterline", true);
            }
            return result;
        }
    }
    internal void Clear() => Count = 0;
    internal void Add(Vector3 position, float angle, Vector2 size, Color tint, Color team, float? waterline = null, float dive = 0)
    {
        if (Count >= Capacity)
        {
            Array.Resize(ref _buffer, Math.Max(16, Capacity * 2) * 20);
            Node.Multimesh.InstanceCount = Capacity;
        }
        int i = Count++ * 20; float c = MathF.Cos(angle), s = MathF.Sin(angle);
        // Godot's MultiMesh buffer stores three row-major transform rows, then color and custom data.
        // The quad has no local Y extent, so that basis column carries the dive blend and waterline.
        _buffer[i] = c * size.X; _buffer[i + 1] = dive; _buffer[i + 2] = -s * size.Y; _buffer[i + 3] = position.X;
        _buffer[i + 4] = 0; _buffer[i + 5] = waterline is { } cut ? 5 + Math.Clamp(cut, -3f, 3f) : 1;
        _buffer[i + 6] = 0; _buffer[i + 7] = position.Y;
        _buffer[i + 8] = s * size.X; _buffer[i + 9] = 0; _buffer[i + 10] = c * size.Y; _buffer[i + 11] = position.Z;
        _buffer[i + 12] = tint.R; _buffer[i + 13] = tint.G; _buffer[i + 14] = tint.B; _buffer[i + 15] = tint.A;
        _buffer[i + 16] = team.R; _buffer[i + 17] = team.G; _buffer[i + 18] = team.B; _buffer[i + 19] = team.A;
    }
    internal void Publish()
    {
        Node.Multimesh.VisibleInstanceCount = Count;
        if (Count > 0) Node.Multimesh.Buffer = _buffer;
    }
    internal Vector3 PositionAt(int index)
    {
        int offset = index * 20;
        return new(_buffer[offset + 3], _buffer[offset + 7], _buffer[offset + 11]);
    }
    internal Vector2 RightAt(int index) => new(_buffer[index * 20], _buffer[index * 20 + 8]);
    internal static (Texture2D Texture, Rect2 Region) Resolve(Texture2D texture)
    {
        if (texture is AtlasTexture atlas)
        {
            var source = atlas.Atlas ?? throw new ArgumentException("Atlas texture has no source.");
            var rect = atlas.Region;
            if (rect.Size == Vector2.Zero) rect = new(Vector2.Zero, source.GetSize());
            return (source, new(rect.Position / source.GetSize(), rect.Size / source.GetSize()));
        }
        return (texture, new(0, 0, 1, 1));
    }
}
