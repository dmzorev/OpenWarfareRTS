using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Godot.Controls;

public sealed partial class MatchSetupPreview : Control
{
    private Texture2D? _texture;
    private Vector2[] _points = [], _objects = [];
    private int[] _assigned = [];

    public void SetMap(GameMap map, LocomotionCatalog terrain)
    {
        _texture = TerminalMinimap.CreateTerrainTexture(map.Grid, terrain);
        var worldSize = new Vector2(map.Grid.Width, map.Grid.Height) * map.Grid.CellSize;
        Vector2 Normalize(OpenWarfareRTS.Core.WorldPosition p) => new Vector2(p.X, p.Y) / worldSize;
        _points = map.IsSkirmish ? map.Slots.Select(slot => Normalize(map.StartPosition(slot))).ToArray() : [];
        _assigned = new int[_points.Length];
        _objects = map.ObjectPositions.Select(Normalize).ToArray();
        QueueRedraw();
    }

    public void SetAssignments(MatchSeat[] seats, int count)
    {
        _assigned = new int[_points.Length];
        for (int i = 0; i < count; i++)
            if (seats[i].Controller != OpenWarfareRTS.Network.SlotController.None)
                _assigned[seats[i].Start] = seats[i].ColorFor(i);
        QueueRedraw();
    }

    public event Action<int>? StartSelected;

    private Rect2 TerrainRect()
    {
        var textureSize = _texture!.GetSize();
        float scale = Mathf.Min(Size.X / textureSize.X, Size.Y / textureSize.Y);
        return new((Size - textureSize * scale) / 2, textureSize * scale);
    }

    private Rect2 Badge(Rect2 map, int start) =>
        new(map.Position + _points[start] * map.Size - new Vector2(15, 11), new(30, 22));

    internal Vector2 StartCenter(int index) => Badge(TerrainRect(), index).GetCenter();

    public override void _GuiInput(InputEvent input)
    {
        if (_texture == null || StartSelected == null ||
            input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        var map = TerrainRect();
        for (int i = 0; i < _points.Length; i++)
            if (Badge(map, i).HasPoint(click.Position))
            {
                AcceptEvent();
                StartSelected(i);
                return;
            }
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new("#090e09"));
        if (_texture is null) return;
        var map = TerrainRect();
        DrawTextureRect(_texture, map, false);
        DrawRect(map, new("#71815a"), filled: false);
        foreach (var obj in _objects)
        {
            var point = map.Position + obj * map.Size;
            DrawRect(new Rect2(point - Vector2.One * 2, Vector2.One * 4), PlayerPalette.NeutralMarker);
        }
        var font = GetThemeDefaultFont();
        for (int i = 0; i < _points.Length; i++)
        {
            int color = _assigned[i];
            var badge = Badge(map, i);
            var center = badge.GetCenter();
            var label = (i + 1).ToString("00");
            var ink = color is 0 or MatchSeat.RandomColor ? PlayerPalette.NeutralMarker : PlayerPalette.Marker(color);
            DrawRect(badge, new("#121a13"));
            DrawRect(badge, ink, filled: false, width: 1.5f);
            float textWidth = font.GetStringSize(label, fontSize: 13).X;
            DrawString(font, center + new Vector2(-textWidth / 2, 5), label, fontSize: 13, modulate: ink);
        }
    }
}
