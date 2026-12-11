using Godot;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private MeshInstance3D _groundCursor = null!;
    private StandardMaterial3D _groundCursorMaterial = null!;
    private float _cursorRefresh, _cursorTime;
    private Transform3D _cursorCamera;
    private float _cursorRadius;
    private Basis _cursorSurface;

    private void CreateGroundCursor()
    {
        const int steps = 8;
        const float thickness = 0.10f;
        var mesh = new SurfaceTool();
        mesh.Begin(Mesh.PrimitiveType.Triangles);
        for (int quadrant = 0; quadrant < 4; quadrant++)
        {
            float start = quadrant * Mathf.Pi / 2 + 0.10f;
            for (int step = 0; step < steps; step++)
            {
                var a = Point(start + step * 0.073f);
                var b = Point(start + (step + 1) * 0.073f);
                var innerA = a * 0.79f;
                var innerB = b * 0.79f;
                var lift = Vector3.Up * thickness;
                Quad(a + lift, b + lift, innerB + lift, innerA + lift, 1);
                Quad(a, b, b + lift, a + lift, 0.36f);
                Quad(innerB, innerA, innerA + lift, innerB + lift, 0.55f);
                if (step == 0) Quad(a, a + lift, innerA + lift, innerA, 0.52f);
                if (step == steps - 1) Quad(b, innerB, innerB + lift, b + lift, 0.52f);
            }
        }
        _groundCursorMaterial = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            VertexColorUseAsAlbedo = true
        };
        _groundCursor = new()
        {
            Name = "GroundCommandCursor",
            Mesh = mesh.Commit(),
            MaterialOverride = _groundCursorMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        AddChild(_groundCursor);

        static Vector3 Point(float angle) => new(MathF.Cos(angle), 0, MathF.Sin(angle));

        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float shade)
        {
            var color = new Color(shade, shade, shade);
            Vertex(a); Vertex(b); Vertex(c);
            Vertex(a); Vertex(c); Vertex(d);

            void Vertex(Vector3 point)
            {
                mesh.SetColor(color);
                mesh.AddVertex(point);
            }
        }
    }

    private void UpdateCommandCursor(double delta)
    {
        if (DisplayServer.GetName() == "headless") return;
        var pixel = GetViewport().GetMousePosition();
        bool show = GetWindow().HasFocus() && ViewRect.HasPoint(pixel) && !OverBaseHud(pixel);
        if (_overlay.ShowCursor != show)
        {
            _overlay.ShowCursor = show;
            Input.MouseMode = show ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
            _cursorRefresh = 0;
        }
        if (!show)
        {
            _groundCursor.Visible = false;
            if (_placingBarracks) _sitePreview.Visible = false;
            return;
        }

        _cursorRefresh -= (float)delta;
        if (_cursorRefresh <= 0 || _overlay.Pointer != pixel || _cursorCamera != _camera.GlobalTransform)
        {
            _cursorCamera = _camera.GlobalTransform;
            _cursorRefresh = 0.05f;
            UpdateCursorAt(pixel);
        }
        if (!_groundCursor.Visible) return;

        AnimateGroundCursor((float)delta);
    }

    private void AnimateGroundCursor(float delta)
    {
        _cursorTime = (_cursorTime + delta) % Mathf.Tau;
        var angle = _overlay.Cursor == RtsCursor.Patrol ? _cursorTime * -2 : _cursorTime;
        float pulse = 1 + 0.07f * MathF.Sin(_cursorTime * 5);
        if (_overlay.Cursor is RtsCursor.AttackMove or RtsCursor.ForceFire) pulse = 2 - pulse;
        _groundCursor.Basis = (_cursorSurface * new Basis(Vector3.Up, angle))
            .Scaled(Vector3.One * (_cursorRadius * pulse));
    }

    private void UpdateCursorAt(Vector2 pixel)
    {
        _overlay.Pointer = pixel;
        _groundCursor.Visible = false;
        _overlay.Cursor = RtsCursor.Default;
        if (!ViewRect.HasPoint(pixel) || OverBaseHud(pixel) || _dragging || Input.IsMouseButtonPressed(MouseButton.Middle))
        {
            if (_placingBarracks) _sitePreview.Visible = false;
            return;
        }
        if (_placingBarracks)
        {
            _overlay.Cursor = UpdateSitePreview(pixel) ? RtsCursor.Build : RtsCursor.Unavailable;
            return;
        }

        bool contextual = _groundAction is null;
        var action = _groundAction ?? UnitActionKind.Move;
        var friendly = contextual ? Pick(pixel) : default;
        if (contextual && WorkCursor(friendly) is { } work)
        {
            _overlay.Cursor = work;
            return;
        }
        var (target, point) = ResolveGroundOrder(action, pixel, contextual);
        if (target != default)
        {
            _overlay.Cursor = RtsCursor.Attack;
            return;
        }
        if (contextual && friendly != default && RallyProducer is null)
        {
            _overlay.Cursor = RtsCursor.Select;
            return;
        }
        if (point is not { } ground)
        {
            _overlay.Cursor = _selection.Count != 0 || !contextual ? RtsCursor.Unavailable :
                Pick(pixel, hostile: true) != default ? RtsCursor.Inspect : RtsCursor.Default;
            return;
        }

        _overlay.Cursor = GroundCursor(action);
        var position = Display(ground);
        var normal = _terrain.NormalAt(ground);
        float pixelsPerUnit = _camera.UnprojectPosition(position)
            .DistanceTo(_camera.UnprojectPosition(position + _camera.GlobalBasis.X));
        _cursorRadius = 19 / MathF.Max(pixelsPerUnit, 1);
        _cursorSurface = new Basis(new Quaternion(Vector3.Up, normal));
        _groundCursor.Position = position + normal * 0.045f;
        _groundCursorMaterial.AlbedoColor = RtsOverlay.CursorColor(_overlay.Cursor);
        _groundCursor.Visible = true;
    }

    private RtsCursor GroundCursor(UnitActionKind action) => action switch
    {
        UnitActionKind.AttackMove => RtsCursor.AttackMove,
        UnitActionKind.ForceFire => RtsCursor.ForceFire,
        UnitActionKind.Patrol => RtsCursor.Patrol,
        _ => RallyProducer is null ? RtsCursor.Move : RtsCursor.Rally
    };
}
