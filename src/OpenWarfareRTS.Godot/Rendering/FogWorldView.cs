using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Godot.Rendering;

internal partial class FogCircleCanvas : Node2D
{
    internal VisionSource[] Sources = [];
    internal int SourceCount;
    internal Vector2 WorldScale;
    public override void _Draw()
    {
        DrawSetTransform(Vector2.Zero, 0, WorldScale);
        for (int i = 0; i < SourceCount; i++) { var s = Sources[i]; DrawCircle(new(s.X, s.Y), s.Radius, Colors.White, antialiased: true); }
    }
}

/// <summary>Presentation-only mask. The simulation owns exploration and live contacts.</summary>
public sealed class FogWorldView
{
    public Node3D Node { get; } = new() { Name = "FogOfWar" };
    public Texture2D Texture => _composite.GetTexture();
    internal IReadOnlyList<ShaderMaterial> SceneryMaterials { private get; set; } = [];
    private readonly SubViewport _circles = new() { Disable3D = true, TransparentBg = true };
    private readonly SubViewport _composite = new() { Disable3D = true, TransparentBg = true };
    private readonly FogCircleCanvas _canvas = new();
    private readonly ColorRect _rect = new() { Color = Colors.White };
    private readonly ShaderMaterial _shader;
    private readonly MeshInstance3D _plane = new() { CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
    private readonly List<ShaderMaterial> _terrainMaterials = [];
    private Shader? _surfaceShader;
    private ImageTexture? _states;
    private readonly SoftFogMask _softMask = new();
    private TemporalSight? _trail;
    private long _tick = -1;
    private uint _viewer;
    private FogDisplayStyle _style;
    private int _width, _depth, _cellSize;

    public FogWorldView() : this(drawPlane: true) { }

    internal FogWorldView(bool drawPlane, bool clipCircles = false)
    {
        _shader = new() { Shader = new Shader { Code = """
            shader_type canvas_item;
            uniform sampler2D states : filter_linear, repeat_disable;
            uniform sampler2D sight : filter_linear, repeat_disable;
            uniform int style = 1;
            uniform vec2 cells;
            uniform vec2 world_size;
            uniform float cell_size;
            uniform bool retention = false;
            uniform bool clip_circles = false;
            float mist_hash(vec2 p) {
                vec3 h = fract(p.xyx * vec3(0.1031, 0.1030, 0.0973));
                h += dot(h, h.yzx + 33.33);
                return fract((h.x + h.y) * h.z);
            }
            float mist_value(vec2 p) {
                vec2 i = floor(p);
                vec2 f = fract(p);
                f = f * f * (3.0 - 2.0 * f);
                return mix(mix(mist_hash(i), mist_hash(i + vec2(1.0, 0.0)), f.x),
                           mix(mist_hash(i + vec2(0.0, 1.0)), mist_hash(i + 1.0), f.x), f.y);
            }
            // Filter explored area and current sight independently. Build this once per
            // changed mask, so all terrain surfaces and the minimap share the same edge.
            vec4 soft_fog(vec2 p) {
                vec2 q = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8)) * p;
                float broad = mist_value(q * vec2(0.12, 0.18));
                float curl = mist_value(p * 0.51 + broad * 1.3);
                float wisp = mist_value(q * 1.19 + curl);
                float mist = broad * 0.47 + curl * 0.36 + wisp * 0.17;
                vec2 uv = (p + (vec2(curl, wisp) - 0.5) * 0.42) / cells;
                vec2 d = vec2(0.59) / cells;
                vec2 field = 0.20 * (texture(states, uv).rg +
                    texture(states, uv + d).rg + texture(states, uv - d).rg +
                    texture(states, uv + vec2(d.x, -d.y)).rg + texture(states, uv + vec2(-d.x, d.y)).rg);
                float known = smoothstep(0.20, 0.90, field.r);
                float clear = smoothstep(0.10, 0.84, field.g);
                float opacity = mix(1.0, 0.68 * (1.0 - clear), known);
                float bank = 4.0 * known * (1.0 - known);
                vec3 haze = mix(vec3(0.036, 0.059, 0.089), vec3(0.15, 0.21, 0.25), mist);
                haze += vec3(0.12, 0.15, 0.17) * bank * (0.36 + mist);
                return vec4(haze, opacity);
            }
            void fragment() {
                vec2 logical = UV * world_size / cell_size;
                if (style == 3) {
                    COLOR = soft_fog(logical);
                } else {
                    vec2 data = texelFetch(states, ivec2(logical), 0).rg;
                    float state = data.r;
                    float circle = texture(sight, UV).a;
                    float coverage = retention ? data.g : step(0.75, state);
                    // A ground observer's circle can extend past a ridge into explored terrain.
                    float visible = style == 0 ? coverage : (clip_circles ? min(circle, coverage) : circle);
                    float alpha = state < 0.25 ? 1.0 : 0.65 * (1.0-visible);
                    if (style == 2 && state >= 0.25) {
                        vec2 edge = min(fract(logical), 1.0-fract(logical));
                        if (min(edge.x,edge.y) < 0.075) alpha = max(alpha, 0.24);
                    }
                    COLOR = vec4(0.0,0.0,0.0,alpha);
                }
            }
            """ } };
        _rect.Material = _shader;
        _circles.AddChild(_canvas); _composite.AddChild(_rect);
        Node.AddChild(_circles); Node.AddChild(_composite); Node.AddChild(_plane);
        _plane.Visible = drawPlane;
        _shader.SetShaderParameter("sight", _circles.GetTexture());
        _shader.SetShaderParameter("clip_circles", clipCircles);
        if (drawPlane)
        {
            // The transparent canvas has already multiplied the haze colour by opacity.
            var plane = new ShaderMaterial { Shader = new Shader { Code = """
                shader_type spatial;
                render_mode unshaded, cull_disabled, blend_premul_alpha;
                uniform sampler2D fog_mask : filter_linear, repeat_disable;
                void fragment() {
                    vec4 fog = texture(fog_mask, UV);
                    ALBEDO = OUTPUT_IS_SRGB ? fog.rgb : fog.rgb * fog.rgb;
                    ALPHA = fog.a;
                }
                """ } };
            plane.SetShaderParameter("fog_mask", Texture);
            _plane.MaterialOverride = plane;
        }
    }

    // Elevated ground and bridge decks extend above the flat overlay. Composite the
    // same mask into their opaque materials so depth testing cannot expose them.
    internal ShaderMaterial CreateSurfaceMaterial(Texture2D? texture, bool cutout = false)
    {
        _surfaceShader ??= new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled;
            uniform sampler2D surface_texture : source_color, hint_default_white, filter_linear_mipmap, repeat_enable;
            uniform sampler2D fog_mask : filter_linear, repeat_disable;
            uniform vec2 fog_size;
            uniform bool fog_enabled = false;
            uniform bool cutout = false;
            varying vec3 world;
            void vertex() {
                world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
            }
            void fragment() {
                vec4 surface = texture(surface_texture, UV);
                if (cutout && surface.a < 0.35) discard;
                vec4 fog = fog_enabled ? texture(fog_mask, world.xz / fog_size) : vec4(0.0);
                if (fog.a > 0.9 && world.y != 0.0) {
                    // In the unknown area project haze onto a single plane along the
                    // orthographic viewing ray. Vertical walls must not stretch it.
                    vec3 eye = INV_VIEW_MATRIX[2].xyz;
                    vec2 projected = world.xz - world.y * eye.xz / max(eye.y, 0.001);
                    vec4 veil = texture(fog_mask, projected / fog_size);
                    fog.rgb = mix(fog.rgb, veil.rgb, smoothstep(0.9, 1.0, min(fog.a, veil.a)));
                }
                vec3 haze = OUTPUT_IS_SRGB ? fog.rgb : fog.rgb * fog.rgb;
                ALBEDO = surface.rgb * COLOR.rgb * (1.0 - fog.a) + haze;
            }
            """ };
        var material = new ShaderMaterial { Shader = _surfaceShader };
        if (texture is not null) material.SetShaderParameter("surface_texture", texture);
        material.SetShaderParameter("cutout", cutout);
        UseSurfaceFog(material);
        return material;
    }

    internal void UseTerrainSurface(TerrainSurface terrain)
    {
        terrain.ApplyFogMask(this);
        _plane.Visible = false;
    }

    internal void UseSurfaceFog(params ShaderMaterial[] materials)
    {
        foreach (var material in materials) material.SetShaderParameter("fog_mask", Texture);
        _terrainMaterials.AddRange(materials);
    }

    public void ResetTimeline() { _tick = -1; _trail?.ResetTimeline(); }
    public void Apply(FrameExchange.FrameLease frame, FogDisplayStyle style = FogDisplayStyle.Circles, double delta = 0)
    {
        // Viewer zero is the unfiltered observer. Its arrays contain grids for every side.
        Node.Visible = frame.Viewer != 0 && frame.FogCellSize > 0;
        if (!Node.Visible)
        {
            foreach (var scenery in SceneryMaterials) scenery.SetShaderParameter("fog_grid", Vector3.Zero);
            foreach (var terrain in _terrainMaterials) terrain.SetShaderParameter("fog_enabled", false);
            _tick = -1;
            return;
        }
        bool soft = style == FogDisplayStyle.Soft;
        bool resize = _width != frame.FogWidth || _depth != frame.FogDepth || _cellSize != frame.FogCellSize;
        bool reuse = !resize && _tick >= 0 && frame.Tick >= _tick && _style == style && _viewer == frame.Viewer;
        bool sameTick = reuse && _tick == frame.Tick;
        if (sameTick && (!soft || !_softMask.Animating)) return;
        if (_tick < 0)
            foreach (var terrain in _terrainMaterials) terrain.SetShaderParameter("fog_enabled", true);
        _tick = frame.Tick; _viewer = frame.Viewer; _style = style;
        if (resize)
        {
            _width = frame.FogWidth; _depth = frame.FogDepth; _cellSize = frame.FogCellSize;
            foreach (var material in _terrainMaterials)
                if (material.Shader == _surfaceShader)
                    material.SetShaderParameter("fog_size", new Vector2(_width, _depth) / 1024f);
            float scale = Math.Min(8, 2048f / Math.Max(frame.FogColumns, frame.FogRows));
            var size = new Vector2I(Math.Max(1,(int)(frame.FogColumns*scale)),Math.Max(1,(int)(frame.FogRows*scale)));
            _circles.Size = _composite.Size = size; _rect.Size = size;
            _canvas.WorldScale = new(size.X/(float)_width,size.Y/(float)_depth);
            if (_plane.Visible)
            {
                _plane.Mesh = new PlaneMesh { Size = new(_width/1024f,_depth/1024f) };
                _plane.Position = new(_width/2048f,0.08f,_depth/2048f);
            }
        }
        if (soft)
        {
            if (!sameTick) _softMask.SetTargets(frame.FogStates, frame.FogStrength, reset: !reuse);
            if (reuse && !_softMask.Advance(delta)) return;
        }
        using var image = soft
            ? Image.CreateFromData(frame.FogColumns, frame.FogRows, false, Image.Format.Rg8, _softMask.Pixels)
            : Image.CreateEmpty(frame.FogColumns, frame.FogRows, false, Image.Format.Rg8);
        if (!soft)
            for (int y = 0; y < frame.FogRows; y++) for (int x = 0; x < frame.FogColumns; x++)
                image.SetPixel(x,y,new Color((int)frame.FogStates[y*frame.FogColumns+x]/2f,frame.FogStrength.Length == 0 ? 0 : frame.FogStrength[y*frame.FogColumns+x]/255f,0));
        if (_states is null) _states = ImageTexture.CreateFromImage(image);
        else if (resize) _states.SetImage(image);
        else _states.Update(image);
        if (!reuse)
        {
            foreach (var scenery in SceneryMaterials)
            {
                scenery.SetShaderParameter("fog_states", _states);
                scenery.SetShaderParameter("fog_grid", new Vector3(frame.FogCellSize / 1024f, frame.FogColumns, frame.FogRows));
                scenery.SetShaderParameter("fog_mask", Texture);
                scenery.SetShaderParameter("fog_soft", soft);
                scenery.SetShaderParameter("map_size", new Vector2(_width, _depth) / 1024f);
            }
            _shader.SetShaderParameter("retention",frame.FogStrength.Length > 0);
            _shader.SetShaderParameter("states",_states); _shader.SetShaderParameter("style",(int)style);
            _shader.SetShaderParameter("cells",new Vector2(frame.FogColumns,frame.FogRows));
            _shader.SetShaderParameter("world_size",new Vector2(_width,_depth)); _shader.SetShaderParameter("cell_size",(float)frame.FogCellSize);
        }
        if (soft)
        {
            _composite.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            return;
        }
        _canvas.SourceCount = style == FogDisplayStyle.Exact && frame.FogHoldTicks == 0 ? 0 : frame.VisionSources.Length;
        if (_canvas.Sources.Length < _canvas.SourceCount) Array.Resize(ref _canvas.Sources, _canvas.SourceCount);
        frame.VisionSources[.._canvas.SourceCount].CopyTo(_canvas.Sources); _canvas.QueueRedraw();
        _circles.RenderTargetUpdateMode = _composite.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        if (frame.FogHoldTicks > 0)
        {
            _trail ??= new(Node,_circles.GetTexture());
            _trail.Apply(frame.Tick,frame.Viewer,frame.FogHoldTicks,_circles.Size);
            _shader.SetShaderParameter("sight",_trail.Texture);
        }
        else _shader.SetShaderParameter("sight",_circles.GetTexture());
    }

}
