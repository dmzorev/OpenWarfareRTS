using System;
using System.Collections.Generic;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Godot.Controls;

public partial class TerminalMinimap : Control
{
    private readonly List<(Vector2 Position, Color Color, bool Neutral, EntityId Id)> _markers = [];
    private readonly List<(Vector2 Position, ContactKnowledge Knowledge)> _contacts = [];
    private NavigationGrid? _grid;
    private Texture2D? _terrain;
    private Transform2D _projection;
    private Rect2 _viewport;
    private readonly Vector2[] _groundView = new Vector2[4];
    private bool _hasGroundView;
    private long _tick = -1;
    private bool _dragging;
    private Texture2D? _fog;
    private uint _fogViewer;

    internal Func<bool>? TargetingOrder { get; set; }
    public event Action<Vector2>? Navigate;
    public event Action<Vector2, InputEventMouseButton>? Order;
    public required Func<uint, Color> TeamColor { get; init; }
    public bool NorthUp { get; init; }

    /// <summary>Optional scenario artwork in map coordinates, used instead of the terrain raster.</summary>
    public Texture2D? MapTexture { get; set; }

    public void UpdateMap(NavigationGrid grid, LocomotionCatalog locomotion, ReadOnlySpan<EntityPose> poses, long tick, Camera3D camera,
        ReadOnlySpan<ContactPose> contacts = default)
    {
        bool changed = !ReferenceEquals(_grid, grid);
        if (changed)
        {
            _grid = grid;
            _terrain = MapTexture ?? CreateTerrainTexture(grid, locomotion, shadeRelief: NorthUp);
        }
        if (changed || _tick != tick)
        {
            _tick = tick;
            _markers.Clear();
            foreach (var pose in poses)
            {
                if (pose.Carrier != default) continue;
                var color = TeamColor(pose.Presentation.Owner);
                _markers.Add((new Vector2(pose.Current.X, pose.Current.Y) / WorldPosition.UnitsPerCell, color,
                    pose.Presentation.Owner == 0, pose.Id));
            }
            _contacts.Clear();
            foreach (var contact in contacts)
            {
                var knowledge = contact.Knowledge;
                _contacts.Add((new Vector2(knowledge.Position.X, knowledge.Position.Y) / WorldPosition.UnitsPerCell, knowledge));
            }
            changed = true;
        }
        var size = MapSize;
        var viewport = camera.GetViewport().GetVisibleRect();
        if (NorthUp)
        {
            bool hadGroundView = _hasGroundView;
            _hasGroundView = true;
            var corners = Corners(viewport);
            for (int i = 0; i < corners.Length; i++)
            {
                if (PlanarCamera.GroundPoint(camera, corners[i]) is not { } ground)
                {
                    _hasGroundView = false;
                    break;
                }
                var point = new Vector2(ground.X, ground.Z);
                changed |= _groundView[i] != point;
                _groundView[i] = point;
            }
            _projection = Transform2D.Identity;
            if (changed || hadGroundView != _hasGroundView) QueueRedraw();
            return;
        }
        var origin = camera.UnprojectPosition(Vector3.Zero);
        var projection = new Transform2D(
            (camera.UnprojectPosition(new(size.X, 0, 0)) - origin) / size.X,
            (camera.UnprojectPosition(new(0, 0, size.Y)) - origin) / size.Y, origin);
        if (changed || _projection != projection || _viewport != viewport) QueueRedraw();
        _projection = projection;
        _viewport = viewport;
    }

    public void UpdateFog(FrameExchange.FrameLease frame, Texture2D? visual = null)
    {
        if (frame.FogCellSize == 0) return;
        if (visual is not null) { _fog = visual; if (_fogViewer != frame.Viewer) { _fogViewer = frame.Viewer; _tick = -1; } QueueRedraw(); return; }
        if (_fogViewer != frame.Viewer) { _fogViewer = frame.Viewer; _tick = -1; }
        using var image = Image.CreateEmpty(frame.FogColumns, frame.FogRows, false, Image.Format.Rgba8);
        for (int y = 0; y < frame.FogRows; y++) for (int x = 0; x < frame.FogColumns; x++)
        {
            var state = frame.FogStates[y * frame.FogColumns + x];
            image.SetPixel(x, y, new Color(0, 0, 0, state == OpenWarfareRTS.Core.Visibility.CellVisibility.Unknown ? 1 : state == OpenWarfareRTS.Core.Visibility.CellVisibility.Explored ? 0.65f : 0));
        }
        if (_fog is ImageTexture texture) texture.Update(image); else _fog = ImageTexture.CreateFromImage(image);
        QueueRedraw();
    }

    internal static Texture2D CreateTerrainTexture(NavigationGrid grid, LocomotionCatalog locomotion, bool shadeRelief = false)
    {
        using var image = Image.CreateEmpty(grid.Width, grid.Height, false, Image.Format.Rgb8);
        for (int y = 0; y < grid.Height; y++)
        for (int x = 0; x < grid.Width; x++)
        {
            int cell = y * grid.Width + x;
            var color = TerrainColor(locomotion.Terrains[grid.TerrainAt(cell)]);
            if (shadeRelief)
            {
                float height = grid.SurfaceAt(cell).Elevation / (float)WorldPosition.UnitsPerCell;
                color = height >= 0 ? color.Lerp(new Color("#9ea16a"), Math.Clamp(height / 5, 0, 0.8f)) :
                    color.Lerp(new Color("#253b35"), Math.Clamp(-height, 0, 0.8f));
            }
            image.SetPixel(x, y, color);
        }
        return ImageTexture.CreateFromImage(image);
    }

    private static Color TerrainColor(string id) => id switch
    {
        "water" => new("#285567"),
        "road" => new("#737668"),
        "forest" => new("#243c21"),
        "rock" or "mountains" => new("#565143"),
        "mud" => new("#544431"),
        "swamp" => new("#3c5244"),
        _ => new("#46592e")
    };

    private Vector2 MapSize => new Vector2(_grid!.Width, _grid.Height) * (_grid.CellSize / (float)WorldPosition.UnitsPerCell);

    internal (Transform2D Map, Rect2 Camera) Layout()
    {
        var bounds = _projection * new Rect2(Vector2.Zero, MapSize);
        float scale = Mathf.Min(Size.X / bounds.Size.X, Size.Y / bounds.Size.Y);
        var offset = (Size - bounds.Size * scale) / 2 - bounds.Position * scale;
        var fit = new Transform2D(Vector2.Right * scale, Vector2.Down * scale, offset);
        return (fit * _projection, fit * _viewport);
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("#090e09"));
        if (_terrain is null) return;
        if (Size.X <= 0 || Size.Y <= 0) return;
        var (map, camera) = Layout();
        var ground = new Rect2(Vector2.Zero, MapSize);
        DrawSetTransformMatrix(map);
        DrawTextureRect(_terrain, ground, false);
        if (_fog is not null) DrawTextureRect(_fog, ground, false);
        DrawSetTransformMatrix(Transform2D.Identity);
        foreach (var (world, color, neutral, _) in _markers)
        {
            var point = map * world;
            var marker = new Rect2(point - Vector2.One * 2, Vector2.One * 4);
            if (neutral) DrawRect(marker, color, false);
            else DrawRect(marker, color);
        }
        foreach (var (world, knowledge) in _contacts)
        {
            var point = map * world;
            var radar = knowledge.Team is uint team ? TeamColor(team) : new Color("#ffcc6e");
            if (RtsOverlay.DrawRadarSymbol(this, point, knowledge.Class, radar, 4)) continue;
            if (knowledge.Level >= SensorDisplay.Classified) DrawRect(new Rect2(point - Vector2.One * 3, Vector2.One * 6), radar, false, 1.5f);
            else DrawCircle(point, 2.5f, radar);
        }
        if (NorthUp && !_hasGroundView) return;
        var cameraOutline = NorthUp ? map * _groundView : Corners(camera);
        foreach (var visible in Geometry2D.IntersectPolygons(cameraOutline, map * Corners(ground)))
            DrawPolyline([.. visible, visible[0]], new Color("#f3e5b5"), 1.5f, antialiased: true);
    }

    private static Vector2[] Corners(Rect2 rect) =>
        [rect.Position, new(rect.End.X, rect.Position.Y), rect.End, new(rect.Position.X, rect.End.Y)];

    internal (EntityId Entity, ContactKnowledge? Contact) Pick(Vector2 world, Func<EntityId, bool> selectable)
    {
        var (map, _) = Layout();
        EntityId entity = default;
        ContactKnowledge? contact = null;
        float actorDistance = 16, contactDistance = 16;
        foreach (var marker in _markers)
        {
            float distance = map.BasisXform(marker.Position - world).LengthSquared();
            if (distance >= actorDistance || !selectable(marker.Id)) continue;
            actorDistance = distance;
            entity = marker.Id;
        }
        foreach (var mark in _contacts)
        {
            float distance = map.BasisXform(mark.Position - world).LengthSquared();
            if (distance >= contactDistance || mark.Knowledge.OrderId == 0) continue;
            contactDistance = distance;
            contact = mark.Knowledge;
        }
        return (entity, contact);
    }

    public override void _GuiInput(InputEvent input)
    {
        if (_grid is null || Size.X <= 0 || Size.Y <= 0) return;
        if (input is InputEventMouseButton click && click.ButtonIndex is MouseButton.Left or MouseButton.Right)
        {
            AcceptEvent();
            if (!click.Pressed)
            {
                if (click.ButtonIndex == MouseButton.Left) _dragging = false;
                return;
            }
            var world = WorldPoint(click.Position);
            var clamped = world.Clamp(Vector2.Zero, MapSize);
            if (world.DistanceSquaredTo(clamped) > 0.000001f) return;
            if (click.ButtonIndex == MouseButton.Left && click.GetModifiersMask() == 0 && TargetingOrder?.Invoke() != true)
            {
                _dragging = true;
                Navigate?.Invoke(clamped);
            }
            else Order?.Invoke(clamped, click);
        }
        else if (_dragging && input is InputEventMouseMotion move)
        {
            _dragging = (move.ButtonMask & MouseButtonMask.Left) != 0;
            if (_dragging) Navigate?.Invoke(WorldPoint(move.Position).Clamp(Vector2.Zero, MapSize));
            AcceptEvent();
        }
    }

    internal Vector2? ContactHoverPoint(Vector2 screen)
    {
        if (_contacts.Count == 0 || _grid is null || _dragging || !IsVisibleInTree() || !GetGlobalRect().HasPoint(screen)) return null;
        var point = WorldPoint(GetGlobalTransform().AffineInverse() * screen);
        return new Rect2(Vector2.Zero, MapSize).HasPoint(point) ? point : null;
    }

    internal Vector2? ProjectPoint(Vector2 world) =>
        _grid == null || Size.X <= 0 || Size.Y <= 0 ? null : Layout().Map * world;

    private Vector2 WorldPoint(Vector2 pixel) => Layout().Map.AffineInverse() * pixel;
}
