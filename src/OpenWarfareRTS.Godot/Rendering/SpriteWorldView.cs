using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Semantic animation snapshots are mapped to SpriteFrames and batched layered quads.</summary>
public sealed class SpriteWorldView
{
    internal const float SubmergenceTravel = 0.65f;
    internal static float SubmergenceBlend(float depth) => Mathf.SmoothStep(0, 1, depth);

    private sealed record Sequence(SpriteBatch[] Frames, double[] Ends, double Speed, bool Loop)
    {
        internal SpriteBatch At(AnimationPlayback playback, double time, int tickRate)
        {
            double elapsed = Math.Max(0, time - playback.StartTick), total = Ends[^1];
            double value = playback.DurationTicks > 0 ? Math.Min(0.999999, elapsed / playback.DurationTicks) * total
                : Loop ? elapsed * Speed / tickRate % total : Math.Min(total - 0.000001, elapsed * Speed / tickRate);
            int i = 0; while (i < Ends.Length - 1 && value >= Ends[i]) i++;
            return Frames[i];
        }
    }
    private sealed record Part(ModelPart Definition, Sequence[]?[] Sequences, Sequence[]?[]? Windups, ModelAnimation?[] Animations, int Mount, uint Visible, uint Hidden, uint SpinWhen, uint LoopWhen, int LoopAnimation, int WorkAnimation, float Height);
    private sealed record Model(UnitDefinition Unit, Part[] Parts, ModelState[] States, uint Damaged, uint Destroyed, uint NearlyDestroyed, uint Swimming,
        ModelDrawLayer DrawLayer, int DrawLayers, double SortOffset, int PartLayerCount, float Scale, Vector3? CargoOffset, float PickScale, SpriteBatch? CargoParachute, float WaterDraft, bool Rigger);
    private readonly record struct DrawItem(int Index, int Layer, double Depth, uint Id) : IComparable<DrawItem>
    {
        public int CompareTo(DrawItem other)
        {
            int layer = Layer.CompareTo(other.Layer);
            if (layer != 0) return layer;
            int depth = Depth.CompareTo(other.Depth);
            return depth != 0 ? depth : Id.CompareTo(other.Id);
        }
    }
    private const int ModelLayers = 3, PreviewLayer = 3, AirLayer = 4, LayerCount = AirLayer + 1;
    private const float LayerStep = 0.4f, LayerSpan = 0.32f, ShadowHeight = 0.38f;
    private const float HoverLiftScale = 0.45f;
    private const float SpriteBaseHeight = 0.04f;
    public const float GroundMarkerHeight = SpriteBaseHeight / 2;
    public const float OverlayHeight = 2f;
    private readonly Model[] _models;
    private readonly WorkFlightVisual _workFlights;
    private readonly RiggerBeams _riggerBeams;
    private Dictionary<EntityId, AircraftBank> _banks = [], _previousBanks = [];
    private double _workTime;
    private readonly SortedDictionary<EntityId, EntityPose> _wrecks = new(Comparer<EntityId>.Create((a, b) => a.Value.CompareTo(b.Value)));
    private EntityPose[] _ordered = [];
    private readonly IComparer<EntityPose> _poseOrder = Comparer<EntityPose>.Create((a, b) => a.Id.Value.CompareTo(b.Id.Value));
    private DrawItem[] _drawOrder = [];
    private (float Height, float Stride)[] _drawDepths = [];
    private readonly HashSet<EntityId> _liveIds = [];
    private readonly Dictionary<EntityId, int> _cargoCarriers = [];
    public int WreckCount => _wrecks.Count + (Damage?.Wrecks.Count ?? 0);
    internal BattleDamageView? Damage { get; set; }
    internal CombatEffectsView? Firing { get; set; }
    public void ClearWrecks()
    {
        _wrecks.Clear();
        Damage?.ClearWrecks();
    }
    public void Accept(WorldEvent value)
    {
        if (value.Kind == WorldEventKind.Removed) { _wrecks.Remove(value.Entity); return; }
        if (value.Kind != WorldEventKind.Destroyed || value.UnitType < 0 || _models[value.UnitType].Destroyed == 0) return;
        var model = _models[value.UnitType]; var facing = FacingDirection.FromQuarterTurns(value.QuarterTurns);
        _wrecks[value.Entity] = new(value.Entity, value.UnitType, value.Position, value.Position,
            new(value.Owner, facing, facing, facing, facing, new(model.Unit.IdleAnimation, value.Tick, 0), AnimationPlayback.None, model.Destroyed))
        { QuarterTurns = value.QuarterTurns };
    }
    private readonly List<SpriteBatch> _batches = [];
    private readonly Dictionary<SpriteBatch, SpriteBatch> _translucentBatches = [];
    private readonly Dictionary<SpriteBatch, SpriteBatch> _occludedBatches = [];
    private readonly SpriteBatch? _groundShadows;
    private readonly Dictionary<(ulong, Rect2, ulong, float), SpriteBatch> _textures = new();
    public Node3D Node { get; } = new() { Name = "SpriteUnits" };
    public int BatchCount => _batches.Count;
    public int SpriteCount { get; private set; }
    public int Capacity => _batches.Sum(batch => batch.Capacity);
    public int MaximumParts { get; }
    internal bool ShadowsEnabled { get; set; } = true;
    internal IReadOnlyDictionary<EntityId, double>? ObjectScales { get; set; }
    private float ObjectScale(EntityId id) => (float)(ObjectScales?.GetValueOrDefault(id, 1) ?? 1);

    private readonly Func<uint, Color> _ownerColor;
    private Vector3 _depthAxis = Vector3.Up;
    private Vector3 _partHeightProjection;
    private Vector2 _sortAxis = Vector2.Down;
    private float _flightSurface;
    private NavigationGrid? _reliefSurface;
    private NavigationGrid? _waterGrid;
    private NavigationGrid? _baseWaterGrid;
    private NavigationGrid? _waterBridgeFloor;
    private byte? _waterTerrain;
    private AmphibiousWaterView? _amphibiousWater;
    private Vector3 _waterlineUp;
    internal float FlightSurface => _flightSurface;

    internal void AlignDepthWithCamera(Camera3D camera, bool sortDepth = true)
    {
        var back = camera.Basis.Z;
        _waterlineUp = camera.Basis.Y;
        // Moving along an orthographic view ray preserves the projected anchor.
        var viewRay = back / back.Y;
        // Parts move on screen according to height while the declared layers keep their draw order.
        _partHeightProjection = Vector3.Up - viewRay;
        if (!sortDepth) return;
        _depthAxis = viewRay;
        _sortAxis = new Vector2(back.X, back.Z).Normalized();
    }

    public void SetFlightSurface(NavigationGrid? grid, bool reliefProjection = false)
    {
        _flightSurface = grid?.HasSurface == true ? grid.SurfaceAt(0).Elevation / 1024f : 0;
        _reliefSurface = reliefProjection ? grid : null;
        if (_waterTerrain.HasValue) _waterGrid = grid;
    }

    internal void UseWaterline(byte waterTerrain, NavigationGrid baseGrid, AmphibiousWaterView amphibiousWater, NavigationGrid? waterBridgeFloor = null)
    {
        _waterTerrain = waterTerrain;
        _baseWaterGrid = baseGrid;
        _waterBridgeFloor = waterBridgeFloor;
        _amphibiousWater = amphibiousWater;
    }

    private float WaterCoverage(NavigationGrid grid, byte water, Vector2 point)
    {
        float cellSize = grid.CellSize / 1024f;
        float x = Math.Clamp(point.X / cellSize - 0.5f, 0, grid.Width - 1);
        float y = Math.Clamp(point.Y / cellSize - 0.5f, 0, grid.Height - 1);
        int left = (int)x, top = (int)y;
        int right = Math.Min(left + 1, grid.Width - 1), bottom = Math.Min(top + 1, grid.Height - 1);
        float Wet(int col, int row)
        {
            int cell = row * grid.Width + col;
            if (_waterBridgeFloor is { } floor && _baseWaterGrid!.IsBlocked(cell) && !floor.IsBlocked(cell))
                return floor.TerrainAt(cell) == water ? 1f : 0f;
            byte terrain = grid.HasSplitTerrain ? grid.TerrainAt(grid.Center(cell)) : grid.TerrainAt(cell);
            return terrain == water ? 1f : 0f;
        }
        return Mathf.Lerp(Mathf.Lerp(Wet(left, top), Wet(right, top), x - left),
            Mathf.Lerp(Wet(left, bottom), Wet(right, bottom), x - left), y - top);
    }

    /// <summary>Interpolated sprite anchor, including the screen lift of a hovering aircraft.</summary>
    public Vector3 DisplayPosition(in EntityPose pose, float alpha = 1)
    {
        var point = Interpolate(pose, alpha);
        var model = _models[pose.UnitType];
        point.Y = FlightVisualElevation(model, point, FlightSurfaceAt(model, point));
        point.Z -= HoverLift(model.Unit, point.Y);
        return point;
    }

    /// <summary>Screen-space selection extent of the root sprite, independent of the physical body and camera zoom.</summary>
    public float PickRadius(in EntityPose pose, Camera3D camera, float alpha = 1)
    {
        var position = DisplayPosition(pose, alpha);
        var center = camera.UnprojectPosition(position);
        float angle = _workFlights.Heading(pose, _workTime, Angle(pose.Presentation.PreviousBodyFacing, pose.Presentation.BodyFacing, alpha));
        float squared = 24 * 24;
        var model = _models[pose.UnitType];
        float scale = model.Scale * ObjectScale(pose.Id);
        foreach (var part in model.Parts)
        {
            var root = part.Definition;
            if (root.Parent >= 0) continue;
            for (int y = 0; y <= 1; y++) for (int x = 0; x <= 1; x++)
            {
                var corner = Rotate(new((float)((x - root.PivotX) * root.Width), (float)((y - root.PivotY) * root.Height)),
                    angle + Mathf.DegToRad((float)root.SpriteRotation)) + Rotate(new((float)root.OffsetX, (float)root.OffsetY), angle);
                squared = Math.Max(squared, center.DistanceSquaredTo(camera.UnprojectPosition(
                    position + new Vector3(corner.X, part.Height, corner.Y) * scale)));
            }
        }
        return (MathF.Sqrt(squared) + 4) * model.PickScale;
    }

    public SpriteWorldView(UnitCatalog units, ModelCatalog models, Func<uint, Color>? ownerColor = null,
        Func<string, SpriteFrames>? framesFor = null, bool groundShadows = false)
    {
        try
        {
            if (groundShadows)
            {
                var contactMask = new GradientTexture2D
                {
                    Width = 32, Height = 32, Fill = GradientTexture2D.FillEnum.Radial,
                    FillFrom = new(0.5f, 0.5f), FillTo = new(1, 0.5f),
                    Gradient = new Gradient
                    {
                        Offsets = [0, 0.62f, 0.85f, 1],
                        Colors = [Colors.White, new(1, 1, 1, 0.92f), new(1, 1, 1, 0.35f), Colors.Transparent]
                    }
                };
                _groundShadows = new(contactMask, new(0, 0, 1, 1), teamPaint: false, translucent: true, priority: -3);
                var layer = new Node3D { Name = "GroundShadows" };
                _groundShadows.Node.Name = "ContactShadows";
                layer.AddChild(_groundShadows.Node);
                Node.AddChild(layer);
                _batches.Add(_groundShadows);
            }
            _ownerColor = ownerColor ?? (_ => Colors.White);
            framesFor ??= GD.Load<SpriteFrames>;
            var resources = new Dictionary<string, SpriteFrames>(StringComparer.Ordinal);
            var heightAtlases = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
            _riggerBeams = new(Node, sprites: true);
            _workFlights = new(units.Units.Select(p => p.Flight?.WorkRoaming ?? false).ToArray());
            models.ValidateUnits(units);
            _models = new Model[units.Units.Count];
            for (int i = 0; i < _models.Length; i++)
            {
                var type = units.Units[i]; var binding = units.Presentations[i];
                if (binding.Model is null) throw new ArgumentException("Sprite rendering requires a Model binding for " + type.Id);
                var definition = models.Models[binding.Model]; var parts = new Part[definition.Parts.Count];
                for (int p = 0; p < parts.Length; p++)
                {
                    var part = definition.Parts[p];
                    if (!resources.TryGetValue(part.Resource, out var frames))
                    {
                        frames = framesFor(part.Resource) ?? throw new ArgumentException("Missing SpriteFrames: " + part.Resource);
                        resources.Add(part.Resource, frames);
                    }
                    Texture2D? heightAtlas = null;
                    if (part.HeightAtlas is { } path && !heightAtlases.TryGetValue(path, out heightAtlas))
                    {
                        heightAtlas = GD.Load<Texture2D>(path) ?? throw new ArgumentException("Missing height atlas: " + path);
                        heightAtlases.Add(path, heightAtlas);
                    }
                    var sequences = new Sequence[]?[type.Animations.Count]; var animations = new ModelAnimation?[sequences.Length];
                    Sequence[]?[]? windups = null;
                    for (int a = 0; a < sequences.Length; a++)
                    {
                        var animation = definition.Animations[type.Animations[a]];
                        if (!animation.Parts.Contains(part.Id)) continue;
                        sequences[a] = LoadDirections(frames, animation.Sequence, part, heightAtlas);
                        if (animation.WindupSequence is { } windup)
                        {
                            windups ??= new Sequence[]?[sequences.Length];
                            windups[a] = LoadDirections(frames, windup, part, heightAtlas);
                        }
                        animations[a] = animation;
                    }
                    if (sequences[type.IdleAnimation] is null) throw new ArgumentException($"{definition.Id}.{part.Id}: idle must bind every part.");
                    uint Mask(IEnumerable<string>? names) { uint mask = 0; if (names is not null) foreach (string name in names) mask |= type.StateMask(name); return mask; }
                    uint State(string? name) => name is null ? 0 : type.StateMask(name);
                    parts[p] = new(part, sequences, windups, animations, part.Mount is null ? -1 : type.Weapons.ToList().FindIndex(m => m.Id == part.Mount),
                        Mask(part.VisibleWhen), Mask(part.HiddenWhen), State(part.SpinWhen), State(part.LoopWhen),
                        part.LoopAnimation is null ? -1 : type.AnimationIndex(part.LoopAnimation),
                        part.AimAtConstruction ? type.AnimationIndex("produce") : -1, (float)definition.PartHeight(p));
                }
                int drawLayers = 0;
                foreach (var part in definition.Parts) drawLayers |= 1 << (int)(part.DrawLayer ?? definition.DrawLayer);
                _models[i] = new(type, parts, type.States.Select(name => definition.States[name]).ToArray(), definition.DamagedState is null ? 0 : type.StateMask(definition.DamagedState), definition.DestroyedState is null ? 0 : type.StateMask(definition.DestroyedState), type.States.Contains("nearly-destroyed") ? type.StateMask("nearly-destroyed") : 0,
                    type.States.Contains("swimming") ? type.StateMask("swimming") : 0,
                    definition.DrawLayer, drawLayers, definition.SortOffset,
                    definition.Parts.Max(part => Math.Max(part.Layer, part.FarLayer ?? 0)) + 1, (float)definition.Scale,
                    definition.CargoOffset is { } cargo ? new Vector3((float)cargo.X, (float)cargo.Y, (float)cargo.Z) : null,
                    (float)definition.PickScale, definition.CargoParachute is { } chute ? Batch(GD.Load<Texture2D>(chute) ??
                        throw new ArgumentException($"Missing cargo parachute: {chute}.")) : null, (float)(definition.WaterDraft ?? 0), binding.Model == "rigger");
                MaximumParts = Math.Max(MaximumParts, parts.Length);
            }
            GC.KeepAlive(resources);
        }
        catch { Node.Free(); throw; }
    }

    private Sequence[] LoadDirections(SpriteFrames frames, string sequence, ModelPart part, Texture2D? heightAtlas)
    {
        using var name = new StringName(sequence);
        if (part.Facings < 2 || frames.HasAnimation(name)) return [LoadSequence(frames, name, part, heightAtlas)];
        var directions = new Sequence[part.Facings];
        for (int facing = 0; facing < directions.Length; facing++)
        {
            using var variant = new StringName(sequence + "-" + facing.ToString(System.Globalization.CultureInfo.InvariantCulture));
            directions[facing] = LoadSequence(frames, variant, part, heightAtlas);
        }
        return directions;
    }

    private Sequence LoadSequence(SpriteFrames frames, StringName name, ModelPart part, Texture2D? heightAtlas)
    {
        if (!frames.HasAnimation(name) || frames.GetFrameCount(name) == 0) throw new ArgumentException($"{part.Resource}: missing sequence {name}.");
        int sourceCount = frames.GetFrameCount(name); var loop = frames.GetAnimationLoopMode(name);
        int count = loop == SpriteFrames.LoopMode.Pingpong && sourceCount > 1 ? sourceCount * 2 - 2 : sourceCount;
        var textures = new SpriteBatch[count]; var ends = new double[count];
        double total = 0;
        for (int frame = 0; frame < count; frame++)
        {
            int sourceFrame = frame < sourceCount ? frame : sourceCount * 2 - 2 - frame;
            var texture = frames.GetFrameTexture(name, sourceFrame) ?? throw new ArgumentException("Animation frame has no texture.");
            textures[frame] = Batch(texture, heightAtlas, (float)part.HeightRange);
            double duration = frames.GetFrameDuration(name, sourceFrame);
            if (!double.IsFinite(duration) || duration <= 0) throw new ArgumentException("Invalid frame duration: " + part.Resource);
            total += duration; ends[frame] = total;
        }
        double speed = frames.GetAnimationSpeed(name);
        if (total <= 0 || speed <= 0) throw new ArgumentException("Invalid sequence timing: " + part.Resource);
        return new(textures, ends, speed, loop != SpriteFrames.LoopMode.None);
    }

    private SpriteBatch Batch(Texture2D texture, Texture2D? heightAtlas = null, float heightRange = 2)
    {
        var resolved = SpriteBatch.Resolve(texture);
        var key = (resolved.Texture.GetInstanceId(), resolved.Region, heightAtlas?.GetInstanceId() ?? 0, heightRange);
        if (_textures.TryGetValue(key, out var batch)) return batch;
        if (heightAtlas is not null && heightAtlas.GetSize() != resolved.Texture.GetSize())
            throw new ArgumentException($"Height atlas {heightAtlas.ResourcePath} must match {resolved.Texture.ResourcePath} in size.");
        batch = new(resolved.Texture, resolved.Region, true, heightAtlas: heightAtlas, heightRange: heightRange);
        batch.Node.Name = "Sprite_" + resolved.Texture.ResourcePath.GetFile().GetBaseName();
        _textures.Add(key, batch); _batches.Add(batch); Node.AddChild(batch.Node); return batch;
    }

    private SpriteBatch TintedBatch(SpriteBatch frame, Color tint)
    {
        if (tint.A >= 0.999f) return frame;
        if (_translucentBatches.TryGetValue(frame, out var batch)) return batch;
        batch = frame.Translucent();
        _translucentBatches.Add(frame, batch); _batches.Add(batch); Node.AddChild(batch.Node);
        return batch;
    }

    private SpriteBatch OccludedBatch(SpriteBatch frame)
    {
        if (_occludedBatches.TryGetValue(frame, out var batch)) return batch;
        batch = frame.Occluded();
        _occludedBatches.Add(frame, batch); _batches.Add(batch); Node.AddChild(batch.Node);
        return batch;
    }

    private readonly HashSet<EntityId> _ghostIds = new();

    public void Apply(ReadOnlySpan<EntityPose> poses, float alpha, long tick, int tickRate, ReadOnlySpan<WeaponPose> weapons = default, ReadOnlySpan<ConstructionProjectPose> projects = default, ConstructionProjectPose? preview = null,
        ReadOnlySpan<ContactPose> contacts = default, uint silhouetteOwner = 0)
    {
        alpha = Math.Clamp(alpha, 0, 1); double time = tick == 0 ? 0 : tick + alpha; SpriteCount = 0;
        _workTime = time;
        _workFlights.Update(poses, tick);
        _riggerBeams.Clear();
        (_previousBanks, _banks) = (_banks, _previousBanks);
        _banks.Clear();
        _amphibiousWater?.BeginFrame(time / tickRate);
        foreach (var batch in _batches) batch.Clear();
        Span<Vector2> pivots = stackalloc Vector2[MaximumParts];
        Span<float> angles = stackalloc float[MaximumParts];
        Span<bool> detachedParts = stackalloc bool[MaximumParts];
        int count = poses.Length + _wrecks.Count + (Damage?.Wrecks.Count ?? 0) + projects.Length + (preview.HasValue ? 1 : 0);
        foreach (var contact in contacts) if (contact.Knowledge.ShowsModel) count++;
        if (_ordered.Length < count) Array.Resize(ref _ordered, Math.Max(count, _ordered.Length * 2));
        int at = 0;
        _cargoCarriers.Clear();
        foreach (var pose in poses)
        {
            if (!pose.Transit.Active && (pose.Carrier == default || pose.ExternalCargo)) _ordered[at++] = pose;
            if (pose.ExternalCargo) _cargoCarriers.TryAdd(pose.Carrier, -1);
        }
        if (_wrecks.Count > 0 || Damage?.Wrecks.Count > 0)
        {
            _liveIds.Clear(); foreach (var pose in poses) _liveIds.Add(pose.Id);
            foreach (var wreck in _wrecks.Values)
                if (wreck.Presentation.Body.StartTick <= tick && !_liveIds.Contains(wreck.Id) && Damage?.Wrecks.ContainsKey(wreck.Id) != true)
                    _ordered[at++] = wreck;
            if (Damage is { } damage)
                foreach (var wreck in damage.Wrecks.Values)
                {
                    if (_liveIds.Contains(wreck.Entity)) continue;
                    var model = _models[wreck.UnitType];
                    var facing = wreck.Facing;
                    var weaponFacing = wreck.WeaponFacing;
                    uint states = wreck.VisualStates | (wreck.Falling ? model.Damaged : model.Destroyed);
                    if (model.Unit.States.Contains("airborne"))
                    {
                        uint airborne = model.Unit.StateMask("airborne");
                        states = wreck.Falling ? states | airborne : states & ~airborne;
                    }
                    _ordered[at++] = new(wreck.Entity, wreck.UnitType, wreck.Position, wreck.Position,
                        new(wreck.Owner, facing, facing, weaponFacing, weaponFacing, new(model.Unit.IdleAnimation, tick, 0), AnimationPlayback.None,
                            states))
                    {
                        Flight = new(wreck.Falling ? FlightPhase.Flying : FlightPhase.Landed, default, -1, wreck.Falling),
                        UnderBridge = wreck.UnderBridge
                    };
                }
        }
        _ghostIds.Clear();
        uint ghostId = uint.MaxValue;
        if (projects.Length > 0 || preview.HasValue || contacts.Length > 0)
        {
            _liveIds.Clear();
            for (int i = 0; i < at; i++) _liveIds.Add(_ordered[i].Id);
            foreach (var project in projects) _liveIds.Add(project.Id);
            foreach (var project in projects) AppendProject(project);
            if (preview is { } hovered) AppendProject(hovered);
            foreach (var contact in contacts)
                if (contact.Knowledge.ShowsModel && contact.Knowledge.UnitType is int type)
                    AppendProject(new(default, contact.Knowledge.Team ?? 0, type, contact.Knowledge.Position, false) { QuarterTurns = contact.QuarterTurns });
        }
        void AppendProject(ConstructionProjectPose project)
        {
            var type = _models[project.UnitType].Unit;
            var id = project.Id;
            uint states = 0;
            if (project.Upgrade is { } variant && type.States.Contains(variant)) states = type.StateMask(variant);
            if (project.Upgrade is not null || id == default)
                do { id = new(ghostId--); } while (!_liveIds.Add(id));
            _ghostIds.Add(id);
            var facing = project.Facing == default ? FacingDirection.FromQuarterTurns(project.QuarterTurns) : project.Facing;
            var presentation = new EntityPresentation(project.Owner, facing, facing, facing, facing,
                new(type.IdleAnimation, tick, 0), AnimationPlayback.None, states);
            _ordered[at++] = new(id, project.UnitType, project.Position, project.Position, presentation) { QuarterTurns = project.QuarterTurns };
        }
        bool idOrdered = true;
        for (int i = 1; i < at; i++)
            if (_ordered[i - 1].Id.Value > _ordered[i].Id.Value) { idOrdered = false; break; }
        if (!idOrdered) Array.Sort(_ordered, 0, at, _poseOrder);
        if (_drawDepths.Length < at * LayerCount)
        {
            Array.Resize(ref _drawOrder, _ordered.Length * ModelLayers);
            Array.Resize(ref _drawDepths, _ordered.Length * LayerCount);
        }
        Span<int> layerCounts = stackalloc int[LayerCount];
        layerCounts.Clear();
        bool sorted = true;
        int drawCount = 0;
        for (int i = 0; i < at; i++)
        {
            var pose = _ordered[i];
            var model = _models[pose.UnitType];
            if (pose.ExternalCargo) continue;
            if (_cargoCarriers.Count != 0 && _cargoCarriers.ContainsKey(pose.Id)) _cargoCarriers[pose.Id] = i;
            int mask = _ghostIds.Contains(pose.Id) ? 1 << PreviewLayer : pose.Flight.Airborne ? 1 << AirLayer : model.DrawLayers;
            double x = pose.Previous.X + ((long)pose.Current.X - pose.Previous.X) * (double)alpha;
            double y = pose.Previous.Y + ((long)pose.Current.Y - pose.Previous.Y) * (double)alpha;
            double depth = (x * _sortAxis.X + y * _sortAxis.Y) / WorldPosition.UnitsPerCell + model.SortOffset;
            while (mask != 0)
            {
                int layer = System.Numerics.BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                _drawOrder[drawCount] = new(i, layer, depth, pose.Id.Value);
                layerCounts[layer]++;
                if (drawCount > 0 && _drawOrder[drawCount - 1].CompareTo(_drawOrder[drawCount]) > 0) sorted = false;
                drawCount++;
            }
        }
        if (!sorted) Array.Sort(_drawOrder, 0, drawCount);
        Span<int> ranks = stackalloc int[LayerCount];
        ranks.Clear();
        foreach (var item in _drawOrder.AsSpan(0, drawCount))
        {
            float stride = LayerSpan / layerCounts[item.Layer];
            _drawDepths[item.Index * LayerCount + item.Layer] = (SpriteBaseHeight + item.Layer * LayerStep + ranks[item.Layer]++ * stride, stride);
        }
        for (int i = 0; i < at; i++)
        {
            var pose = _ordered[i];
            var model = _models[pose.UnitType]; var view = pose.Presentation;
            float baseScale = model.Scale * ObjectScale(pose.Id);
            int anchorIndex = i;
            var anchor = pose;
            var anchorModel = model;
            bool hasCargo = _cargoCarriers.Count != 0 && _cargoCarriers.ContainsKey(pose.Id);
            Vector3 cargoOffset = default;
            if (pose.ExternalCargo)
            {
                if (!_cargoCarriers.TryGetValue(pose.Carrier, out anchorIndex) || anchorIndex < 0) continue;
                anchor = _ordered[anchorIndex];
                anchorModel = _models[anchor.UnitType];
                if (anchorModel.CargoOffset is null && pose.CargoDrop.Ticks == 0) continue;
                cargoOffset = anchorModel.CargoOffset.GetValueOrDefault() * anchorModel.Scale * ObjectScale(anchor.Id);
                view = view with { Body = new(model.Unit.IdleAnimation, 0, 0), Weapon = AnimationPlayback.None };
            }
            if (model.Damaged != 0 && pose.Health > 0 && (long)pose.Health * 2 <= model.Unit.MaxHealth) view = view with { States = view.States | model.Damaged };
            if (model.NearlyDestroyed != 0 && pose.Health > 0 && (long)pose.Health * 4 <= model.Unit.MaxHealth) view = view with { States = view.States | model.NearlyDestroyed };
            bool ghost = _ghostIds.Contains(pose.Id);
            var point = Interpolate(anchor, alpha);
            var anchorType = anchorModel.Unit;
            float surface = FlightSurfaceAt(anchorModel, point);
            float elevation = FlightVisualElevation(anchorModel, point, surface);
            float height = Math.Max(0, elevation - surface);
            float body = _workFlights.Heading(anchor, time, Angle(anchor.Presentation.PreviousBodyFacing, anchor.Presentation.BodyFacing, alpha));
            var wreck = default(BattleDamageView.Wreck);
            bool combatWreck = Damage?.Wrecks.TryGetValue(pose.Id, out wreck) == true;
            float roll = 0;
            if (!ghost && !combatWreck && pose.Flight.Airborne && model.Unit.Flight?.Mode == FlightMode.ForwardFlight)
            {
                var bank = _previousBanks.GetValueOrDefault(pose.Id);
                // Only the projected wing tilt is visible in an isometric frame.
                float facing = new Vector2(Mathf.Sin(body), -Mathf.Cos(body)).Dot(_sortAxis);
                roll = -bank.Update(pose, time, tickRate) * facing * _waterlineUp.Y * 0.42f;
                _banks[pose.Id] = bank;
            }
            float immersion = 0, submersion = 0;
            float? waterline = null;
            bool naval = model.Unit.Locomotor.Id.StartsWith("naval", StringComparison.Ordinal);
            bool underwaterMine = model.Unit.TerrainSeeker is not null;
            float dive = underwaterMine ? 1 :
                SubmergenceBlend(Mathf.Lerp(pose.Submergence.PreviousDepth, pose.Submergence.Depth, alpha));
            bool amphibious = model.Unit.Movable && model.Unit.Locomotor.Id.StartsWith("amphibious", StringComparison.Ordinal);
            if (combatWreck && wreck.InWater)
            {
                immersion = 1;
                submersion = Math.Max(0, model.WaterDraft) * baseScale + wreck.SinkDepth;
                elevation = point.Y - submersion;
                waterline = _waterlineUp.Dot(point) - (model.WaterDraft > 0 ? 0 : 0.085f * baseScale);
            }
            else if (!ghost && !pose.ExternalCargo && !pose.Flight.Airborne &&
                (amphibious || naval && model.WaterDraft > 0) && _waterGrid is { } waterGrid && _waterTerrain is { } water)
            {
                float wave = model.Unit.Movable ? MathF.Sin((float)(time / tickRate * 3.1 + point.X * 0.8)) * 0.025f : 0;
                if (model.WaterDraft > 0)
                {
                    // The interpolated waterline replaces the instant swimming tint and scale.
                    view = view with { States = view.States & ~model.Swimming };
                    // A deck over water is dry even when the bow and stern overhang its edges.
                    bool onDeck = !pose.UnderBridge && _baseWaterGrid?.TerrainAt(pose.Current) == water && waterGrid.TerrainAt(pose.Current) != water;
                    if (!onDeck)
                    {
                        Vector2 center = new(point.X, point.Z);
                        float halfLength = Math.Max(model.Unit.Body.HalfHeight / 1024f, 1.15f * baseScale);
                        Vector2 along = Rotate(new(0, halfLength), body);
                        float coverage = naval ? 1f : (WaterCoverage(waterGrid, water, center - along) +
                            2 * WaterCoverage(waterGrid, water, center) + WaterCoverage(waterGrid, water, center + along)) * 0.25f;
                        immersion = Mathf.SmoothStep(0.10f, 0.94f, coverage);
                        float waterSurface = naval ? surface : 0;
                        float draft = model.WaterDraft + (underwaterMine ? 0 : SubmergenceTravel * dive);
                        elevation = Mathf.Lerp(elevation, waterSurface + wave - draft * baseScale, immersion);
                        if (immersion > 0) submersion = Math.Max(0, waterSurface - elevation);
                        if (model.Unit.Movable && dive < 1 && _amphibiousWater is { } effects && pose.Health > 0)
                        {
                            Vector2 delta = new((long)pose.Current.X - pose.Previous.X, (long)pose.Current.Y - pose.Previous.Y);
                            float halfWidth = Math.Max(model.Unit.Body.HalfWidth / 1024f, 0.68f * baseScale);
                            effects.Add(pose.Id, center, -along / halfLength, delta * (tickRate / 1024f),
                                submersion > 0 ? immersion * (1 - dive) : 0, halfLength, halfWidth);
                        }
                    }
                }
                else
                {
                    bool WasWet(WorldPosition p) => waterGrid.TerrainAt(p) == water;
                    immersion = Mathf.Lerp(WasWet(pose.Previous) ? 1f : 0f, WasWet(pose.Current) ? 1f : 0f, alpha);
                    if (immersion > 0 && _waterlineUp.Y > 0.3f)
                    {
                        waterline = _waterlineUp.Dot(point) - Mathf.Lerp(1.0f, 0.085f, immersion) * baseScale;
                        elevation += immersion * (wave - 0.034f);
                    }
                }
            }
            bool groundShadow = ShadowsEnabled && _groundShadows is not null && !ghost && !pose.ExternalCargo && immersion < 1 &&
                model.Unit is { Movable: true, Footprint: null, Flight: null } && (view.States & model.Destroyed) == 0;
            float lift = HoverLift(anchorType, elevation);
            Vector2 origin = new(point.X, point.Z - lift);
            float weapon = pose.ExternalCargo ? body : Angle(view.PreviousWeaponFacing, view.WeaponFacing, alpha);
            if (pose.ExternalCargo)
            {
                cargoOffset *= Math.Clamp(height, 0, 1);
                origin += Rotate(new(cargoOffset.X, cargoOffset.Z), body);
                if (pose.CargoDrop is { Ticks: > 0 } descent)
                {
                    float progress = Math.Clamp((float)((time - descent.StartTick) / descent.Ticks), 0, 1);
                    if (descent.Origin is { } release)
                    {
                        origin = new(release.X / 1024f, release.Y / 1024f);
                        elevation = release.Elevation / 1024f;
                    }
                    origin = origin.Lerp(new(descent.Destination.X / 1024f, descent.Destination.Y / 1024f), progress);
                    elevation = Mathf.Lerp(elevation, descent.Destination.Elevation / 1024f, progress);
                    cargoOffset.Y *= 1 - progress;
                    if (anchorModel.CargoParachute is { } chute && progress > .12f)
                    {
                        var (depth, stride) = _drawDepths[anchorIndex * LayerCount + AirLayer];
                        var chutePosition = new Vector3(origin.X, elevation, origin.Y) + _depthAxis * (depth + .49f * stride) +
                            _partHeightProjection * (cargoOffset.Y + 1.45f * baseScale);
                        float angle = MathF.Atan2(-_sortAxis.X, _sortAxis.Y);
                        chute.Add(chutePosition, angle, new Vector2(2.2f, 2.6f) * baseScale, Colors.White, Colors.Transparent);
                        SpriteCount++;
                    }
                }
            }
            int construct = pose.Upgrade.Active ? model.Unit.AnimationIndex("construct") : -1;
            bool moving = model.Unit.IsMovementAnimation(view.Body.Animation) ||
                pose.Order is { Kind: UnitActionKind.Move or UnitActionKind.AttackMove,
                    Phase: OrderPhase.Moving or OrderPhase.Approaching or OrderPhase.Waiting or OrderPhase.Withdrawing };
            Color tint = ghost ? new(0.7f, 0.9f, 1, 0.42f) :
                dive > 0 ? new(1, 1, 1, Mathf.Lerp(1, 0.80f, dive)) :
                pose.Cloaked ? new(0.62f, 0.7f, 0.76f, 0.42f) : Colors.White;
            float hitPulse = Damage?.HitPulse(pose.Id) ?? 0;
            if (combatWreck) tint *= wreck.Falling ? new Color(0.83f, 0.72f, 0.64f) : new Color(0.40f, 0.37f, 0.34f, wreck.Opacity);
            else if (hitPulse > 0) tint *= new Color(1, 1 - 0.22f * hitPulse, 1 - 0.32f * hitPulse);
            bool silhouette = silhouetteOwner != 0 && view.Owner == silhouetteOwner && !ghost && pose.Health > 0 &&
                model.Unit.Movable && model.Unit.Footprint is null;
            float scale = baseScale, stateFlash = 0;
            for (int state = 0; state < model.States.Length; state++) if ((view.States & (1u << state)) != 0)
            {
                var style = model.States[state]; stateFlash = Math.Max(stateFlash, (float)style.Pulse * (0.5f + 0.5f * MathF.Sin((float)time * MathF.Tau * 2 / tickRate))); tint *= new Color((float)style.Red, (float)style.Green, (float)style.Blue, (float)style.Opacity); scale *= (float)style.Scale;
            }
            RiggerWork? work = null;
            Vector3 workPoint = default;
            if (model.Rigger && !moving && !ghost && !combatWreck)
            {
                var target = RiggerWork.Target(pose, weapons, tick);
                int index = target == default ? -1 : Array.BinarySearch(_ordered, 0, at, pose with { Id = target }, _poseOrder);
                if (index >= 0)
                {
                    work = RiggerWork.Sample(pose, _ordered[index], time, tickRate);
                    workPoint = DisplayPosition(_ordered[index], alpha);
                }
            }
            Vector2 breakawayPivot = default, breakawayShift = default;
            Vector3 breakawayOffset = default;
            for (int p = 0; p < model.Parts.Length; p++)
            {
                var runtime = model.Parts[p]; var part = runtime.Definition;
                bool detachesHere = combatWreck && part.Id == wreck.Part;
                bool detached = detachedParts[p] = combatWreck && (detachesHere || part.Parent >= 0 && detachedParts[part.Parent]);
                if (detached && wreck.Detached.Opacity <= 0) continue;
                bool reloading = part.HideWhileReloading && !ghost && (uint)runtime.Mount < pose.WeaponCount &&
                    pose.WeaponOffset + runtime.Mount < weapons.Length && weapons[pose.WeaponOffset + runtime.Mount].Reloading;
                if (!detached && (reloading || (view.States & runtime.Visible) != runtime.Visible || (view.States & runtime.Hidden) != 0))
                { pivots[p] = origin; angles[p] = body; continue; }
                var playback = construct >= 0 ? new AnimationPlayback(construct, tick - pose.Upgrade.Work + 1, pose.Upgrade.Required) : view.Body;
                int animation = playback.Animation;
                if (animation < 0 || animation >= runtime.Sequences.Length || runtime.Sequences[animation] is null)
                { animation = model.Unit.IdleAnimation; playback = new(animation, 0, 0); }
                if (runtime.LoopAnimation >= 0 && (view.States & runtime.LoopWhen) != 0 && runtime.Sequences[runtime.LoopAnimation] is not null && (animation == model.Unit.IdleAnimation || animation == model.Unit.MoveAnimation))
                { animation = runtime.LoopAnimation; playback = new(animation, 0, 0); }
                if (construct < 0 && view.Weapon.Animation >= 0 && view.Weapon.Animation < runtime.Sequences.Length &&
                    view.Weapon.IsActive(tick) && runtime.Sequences[view.Weapon.Animation] is not null &&
                    runtime.Windups?[view.Weapon.Animation] is null)
                { playback = view.Weapon; animation = playback.Animation; }
                float extraFlash = 0, extraRecoil = 0;
                Sequence[]? windingUp = null;
                WeaponPose? stagedChannel = null;
                // shortcut: a shared part has one base clip; use rig mixing for layered skeletal animation.
                if (!pose.ExternalCargo && construct < 0 && pose.WeaponCount > 0 && pose.WeaponOffset + pose.WeaponCount <= weapons.Length)
                    foreach (var channel in weapons.Slice(pose.WeaponOffset, pose.WeaponCount))
                    {
                        var clip = channel.Animation;
                        if (runtime.Windups is { } windups)
                        {
                            var weaponMount = model.Unit.Weapons[channel.Mount];
                            int staged = model.Unit.AnimationIndex(weaponMount.OutletAnimation(channel.NextOutlet));
                            if (staged >= 0 && windups[staged] is { } windup)
                            {
                                int duration = weaponMount.Weapon.WindupTicks;
                                if (!moving && duration > 0 && channel.WindupEndTick > tick)
                                {
                                    animation = staged;
                                    playback = new(staged, channel.WindupEndTick - duration, duration);
                                    windingUp = windup;
                                    stagedChannel = channel;
                                    break;
                                }
                            }
                            if (clip.Animation >= 0 && clip.IsActive(tick) && windups[clip.Animation] is not null)
                            {
                                if (moving || view.Body.StartTick > clip.StartTick) continue;
                                animation = clip.Animation;
                                playback = clip;
                                stagedChannel = channel;
                                break;
                            }
                        }
                        if (!clip.IsActive(tick) || clip.Animation < 0 || clip.Animation >= runtime.Sequences.Length || runtime.Sequences[clip.Animation] is null) continue;
                        float phase = (float)Math.Clamp((time - clip.StartTick) / clip.DurationTicks, 0, 1);
                        float kick = MathF.Sin(MathF.PI * Math.Clamp(phase * 3, 0, 1));
                        var style = runtime.Animations[clip.Animation]!;
                        extraFlash = Math.Max(extraFlash, kick * (float)style.Flash); extraRecoil += kick * (float)style.Recoil;
                        playback = clip; animation = clip.Animation;
                    }
                float? constructionAngle = part.AimAtConstruction && !ghost && construct < 0
                    ? ConstructionAngle(pose, alpha, at) : null;
                if (constructionAngle.HasValue && runtime.WorkAnimation >= 0 && runtime.Sequences[runtime.WorkAnimation] is not null)
                {
                    animation = runtime.WorkAnimation;
                    playback = new(animation, 0, 0);
                }
                if (work is { } task)
                {
                    animation = model.Unit.AnimationIndex(task.Sequence);
                    playback = new(animation, tick, 0);
                    windingUp = null;
                    constructionAngle = Mathf.Atan2(workPoint.X - point.X, point.Z - workPoint.Z);
                }
                var effect = runtime.Animations[animation]!;
                var facing = effect.Facing ?? part.Facing;
                float angle = facing == ModelFacing.Body ? body : weapon;
                if (detached && facing == ModelFacing.Body) angle = Angle(wreck.InitialFacing, wreck.InitialFacing, 1);
                if (facing == ModelFacing.Weapon && stagedChannel is { } stagedAim)
                    angle = Angle(stagedAim.Facing, stagedAim.Facing, 1);
                else if (!pose.ExternalCargo && !ghost && facing == ModelFacing.Weapon && runtime.Mount >= 0 && pose.WeaponOffset + runtime.Mount < weapons.Length)
                {
                    var aim = weapons[pose.WeaponOffset + runtime.Mount];
                    bool firing = aim.Animation.Animation == animation && aim.Animation.IsActive(tick) &&
                        (effect.Facing == ModelFacing.Weapon && part.MuzzleLocal.HasValue ||
                         model.Unit.Weapons[runtime.Mount].Outlets is { Count: > 0 });
                    angle = part.AimAtConstruction && aim.Target == default && !aim.Animation.IsActive(tick)
                        ? body + MathF.PI : Angle(aim.PreviousFacing, aim.Facing, firing ? 1 : alpha);
                }
                else if (!pose.ExternalCargo && part.AimAtConstruction) angle = body + MathF.PI;
                angle = constructionAngle ?? angle;
                if (!pose.ExternalCargo && part.Spin != 0 && (runtime.SpinWhen == 0 || (view.States & runtime.SpinWhen) != 0))
                {
                    double seconds = time / tickRate;
                    if (part.EmitterSpin)
                    {
                        var emitter = pose.Emitter;
                        double elapsed = Math.Max(0, time - emitter.DeployStartTick);
                        double delay = emitter.DeployTicks;
                        double integrated = delay > 0 && elapsed < delay ? elapsed * elapsed / (2 * delay) : elapsed - delay / 2;
                        seconds = !emitter.HasStealthRotor || emitter.Moving || ghost ? 0 : integrated / tickRate;
                    }
                    angle += (float)(seconds * part.Spin * Math.PI / 180);
                }
                int direction = 0;
                if (part.Facings > 1)
                {
                    float step = MathF.Tau / part.Facings;
                    direction = (int)MathF.Floor(Mathf.PosMod(angle, MathF.Tau) / step + 0.5f) % part.Facings;
                    angle = direction * step;
                }
                Vector2 mount = part.Parent < 0 ? origin : pivots[part.Parent];
                var parentOffset = Rotate(new((float)part.OffsetX * scale, (float)part.OffsetY * scale),
                    part.Parent < 0 ? body : angles[part.Parent]);
                mount += parentOffset;
                angles[p] = angle;
                float drawAngle = (part.Facings == 0 ? angle : 0) + Mathf.DegToRad((float)part.SpriteRotation);
                drawAngle += roll;
                if (combatWreck && !detached) drawAngle += wreck.Bank * 0.55f;
                float progress = playback.DurationTicks > 0 ? (float)Math.Clamp((time - playback.StartTick) / playback.DurationTicks, 0, 1) : 0;
                float pulse = playback.DurationTicks > 0 ? MathF.Sin(MathF.PI * Math.Clamp(progress * 3, 0, 1)) : 0;
                float bob = (float)effect.Bob * MathF.Sin((float)(time - playback.StartTick) * MathF.Tau * 3 / tickRate);
                float recoil = Math.Max((float)effect.Recoil * pulse, extraRecoil) * baseScale;
                if (!combatWreck && !ghost && part.Parent >= 0 && !pose.ExternalCargo && runtime.Mount >= 0 &&
                    Firing?.Recoil(pose.Id, pose.UnitType, runtime.Mount, time, tickRate) is float displacement)
                    recoil = displacement * (baseScale / model.Scale);
                mount += Rotate(new((bob + (float)effect.SlideX * MathF.Sin((float)(time - playback.StartTick) / tickRate * MathF.Tau)) * baseScale,
                    recoil + (float)effect.SlideY * MathF.Sin((float)(time - playback.StartTick) / tickRate * MathF.Tau) * baseScale), angle);
                pivots[p] = mount;
                float buildScale = playback.DurationTicks > 0 ? Mathf.Lerp((float)effect.ScaleFrom, 1, progress) : 1;
                Vector2 size = new((float)part.Width * scale * buildScale, (float)part.Height * scale * buildScale);
                // Directional rotor frames already include the height of the fixed mounting point.
                if (part.EmitterSpin && part.Facings == 0)
                {
                    var emitter = pose.Emitter;
                    float deploy = emitter.Moving || !emitter.HasStealthRotor ? 0 :
                        emitter.DeployTicks == 0 ? 1 : (float)Math.Clamp((time - emitter.DeployStartTick) / emitter.DeployTicks, 0, 1);
                    size *= Mathf.Lerp(0.6f, 1f, deploy);
                }
                var partTint = tint; if (playback.DurationTicks > 0) partTint.A *= Mathf.Lerp((float)effect.OpacityFrom, 1, progress);
                if (detachesHere)
                {
                    breakawayPivot = mount;
                    float launchAngle = Angle(wreck.InitialFacing, wreck.InitialFacing, 1);
                    breakawayShift = Rotate(mount - origin, launchAngle - body) - (mount - origin);
                    var launch = new Vector3(wreck.Origin.X, wreck.Origin.Elevation, wreck.Origin.Y) / WorldPosition.UnitsPerCell;
                    float launchElevation = FlightVisualElevation(anchorModel, launch, FlightSurfaceAt(anchorModel, launch));
                    breakawayOffset = new Vector3(launch.X - point.X, launchElevation - elevation,
                        launch.Z - point.Z + lift - HoverLift(anchorType, launchElevation)) + wreck.Detached.Offset;
                }
                Vector2 center = mount + Rotate(new((0.5f - (float)part.PivotX) * size.X, (0.5f - (float)part.PivotY) * size.Y), drawAngle);
                if (detached)
                {
                    center = breakawayPivot + breakawayShift + Rotate(center - breakawayPivot, wreck.Detached.Spin);
                    drawAngle += wreck.Detached.Spin;
                    partTint = new(0.55f, 0.47f, 0.40f, wreck.Detached.Opacity);
                }
                var team = _ownerColor(view.Owner);
                team.A = Math.Max(stateFlash, Math.Max(pulse * (float)effect.Flash, extraFlash));
                var directions = windingUp ?? runtime.Sequences[animation]!;
                var sequence = directions[directions.Length == 1 ? 0 : direction];
                SpriteBatch frame;
                if (work is { } action)
                {
                    int sample = (int)(action.Phase * sequence.Frames.Length);
                    frame = sequence.Frames[sample];
                    if (action.Emits)
                    {
                        var local = RiggerSockets.At(action.Clip, sample);
                        var start = point + local.Rotated(Vector3.Up, -angle) * scale;
                        _riggerBeams.Draw(action, start, workPoint, scale);
                    }
                }
                else frame = sequence.At(playback, time, tickRate);
                if (groundShadow && part.Parent < 0)
                {
                    bool infantry = (model.Unit.Passenger?.Type ?? model.Unit.Locomotor.Id) == "infantry";
                    // Infantry atlases include the whole standing figure, so use only the width to size the contact patch.
                    Vector2 footprint = infantry ? new Vector2(0.42f, 0.34f) * size.X : size * new Vector2(0.68f, 0.90f);
                    var shadow = new Color(0, 0, 0, 0.43f * partTint.A * (1 - immersion));
                    _groundShadows!.Add(new(mount.X, point.Y + GroundMarkerHeight, mount.Y),
                        angle, footprint, shadow, Colors.Transparent);
                    groundShadow = false;
                }
                if (ShadowsEnabled && model.Unit.Flight is { } flight && part.Parent < 0 && height > 0.25f && !ghost)
                {
                    float shadowOffset = flight.Mode == FlightMode.Hover ? 0 : height * 0.28f;
                    var shadow = new Color(0, 0, 0, 0.3f * tint.A);
                    float shadowHeight = _reliefSurface is null ? ShadowHeight : surface + ShadowHeight;
                    TintedBatch(frame, shadow).Add(new(center.X + shadowOffset, shadowHeight, center.Y + lift + shadowOffset * 0.65f),
                        drawAngle, size * 0.9f, shadow, Colors.Transparent);
                    SpriteCount++;
                }
                int layer = ghost ? PreviewLayer : anchor.Flight.Airborne ? AirLayer :
                    (int)(pose.ExternalCargo ? anchorModel.DrawLayer : part.DrawLayer ?? model.DrawLayer);
                var (depth, stride) = _drawDepths[anchorIndex * LayerCount + layer];
                // Cargo and carrier share one depth rank, with the airframe over the cargo.
                if (pose.ExternalCargo || hasCargo)
                {
                    stride *= 0.5f;
                    if (!pose.ExternalCargo) depth += stride;
                }
                int partLayer = part.FarLayer is int farLayer && parentOffset.Dot(new(_depthAxis.X, _depthAxis.Z)) < 0
                    ? farLayer : part.Layer;
                var position = new Vector3(center.X, elevation, center.Y) + _depthAxis * (depth + partLayer * (stride / model.PartLayerCount));
                position += _partHeightProjection * (runtime.Height * scale + cargoOffset.Y);
                float? cut = frame.HasHeightAtlas
                    ? (submersion > 0 ? submersion / (scale * buildScale) - runtime.Height : null)
                    : waterline - _waterlineUp.Dot(position);
                if (detached)
                {
                    position += breakawayOffset;
                    cut = null;
                }
                TintedBatch(frame, partTint).Add(position, drawAngle, size, partTint, team, cut, dive);
                // The inverted depth test draws the silhouette only where the normal sprite is covered.
                if (silhouette)
                    OccludedBatch(frame).Add(position, drawAngle, size, partTint, team, cut, dive);
                SpriteCount++;
            }
        }
        foreach (var batch in _batches) batch.Publish();
        _amphibiousWater?.Publish();
        _riggerBeams.Publish();
    }

    private float? ConstructionAngle(in EntityPose pose, float alpha, int count)
    {
        if (pose.Order.Target == default || pose.Order.Phase != OrderPhase.Engaging ||
            pose.Order.Kind is not (UnitActionKind.Build or UnitActionKind.UpgradeSupport)) return null;
        int index = Array.BinarySearch(_ordered, 0, count, pose with { Id = pose.Order.Target }, _poseOrder);
        if (index < 0) return null;
        var offset = Interpolate(_ordered[index], alpha) - Interpolate(pose, alpha);
        return offset.X == 0 && offset.Z == 0 ? null : MathF.Atan2(offset.X, -offset.Z);
    }

    public static float Angle(FacingDirection previous, FacingDirection current, float alpha)
    {
        float from = MathF.Atan2(previous.X, -previous.Y), to = MathF.Atan2(current.X, -current.Y);
        return from + Mathf.Wrap(to - from, -MathF.PI, MathF.PI) * alpha;
    }
    private static Vector2 Rotate(Vector2 point, float angle) => new(point.X * MathF.Cos(angle) - point.Y * MathF.Sin(angle), point.X * MathF.Sin(angle) + point.Y * MathF.Cos(angle));
    private float HoverLift(UnitDefinition unit, float elevation) => _reliefSurface is null && unit.Flight?.Mode == FlightMode.Hover
        ? HoverLift(elevation, _flightSurface) : 0;
    internal static float HoverLift(float elevation, float surface) => Math.Max(0, elevation - surface) * HoverLiftScale;
    private float FlightSurfaceAt(Model model, Vector3 point) => _reliefSurface is { } grid && model.Unit.Flight is not null
        ? grid.SurfaceElevationAt(new((int)(point.X * 1024), (int)(point.Z * 1024))) / 1024f : _flightSurface;
    private static float FlightVisualElevation(Model model, Vector3 point, float surface)
    {
        if (model.CargoOffset is null || model.Unit.Flight is not { } flight || point.Y <= surface) return point.Y;
        float clearance = TransportDefinition.ExternalTransferClearance / 1024f;
        float cruise = flight.CruiseAltitude / 1024f;
        if (cruise <= clearance || point.Y >= surface + cruise) return point.Y;
        // The grab reaches the cargo at the safe hover height, while the airframe keeps its normal cruise projection.
        return surface + Math.Max(0, (point.Y - surface - clearance) * cruise / (cruise - clearance));
    }
    private static Vector3 Interpolate(in EntityPose pose, float alpha) => new(
        Lerp(pose.Previous.X, pose.Current.X, alpha), Lerp(pose.Previous.Elevation, pose.Current.Elevation, alpha), Lerp(pose.Previous.Y, pose.Current.Y, alpha));
    private static float Lerp(int previous, int current, float alpha) => (previous + ((long)current - previous) * alpha) / 1024;
}
