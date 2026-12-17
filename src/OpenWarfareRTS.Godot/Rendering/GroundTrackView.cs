using Godot;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class GroundTrackView
{
    private readonly ShaderMaterial _material;
    private readonly GroundTracks _tracks;
    private Image? _image;
    private ImageTexture? _texture;
    private double _time;
    private bool _visible;

    internal GroundSprayView? Spray { get; init; }

    internal GroundTrackView(ShaderMaterial material, Vector2 size)
    {
        _material = material;
        _tracks = new(size.X, size.Y);
    }

    internal void Begin(uint viewer, double seconds)
    {
        _time = seconds;
        _tracks.Begin(viewer, seconds);
        Spray?.Begin(viewer, seconds);
    }

    internal void Observe(ref GroundTracks.Path left, ref GroundTracks.Path right,
        Transform3D chassis, float halfSpacing, float width, bool wheels)
    {
        var p = chassis.Origin;
        var axle = chassis.Basis.X * halfSpacing;
        float signedWidth = wheels ? -width : width;
        var l = _tracks.Observe(ref left, new(p.X - axle.X, p.Z - axle.Z), signedWidth);
        var r = _tracks.Observe(ref right, new(p.X + axle.X, p.Z + axle.Z), signedWidth);
        if (Spray is null || (l == default && r == default) || !Spray.NearView(p)) return;
        var side = new System.Numerics.Vector2(chassis.Basis.X.X, chassis.Basis.X.Z);
        Spray.Effects.Observe(ref left.SprayTravel, p.Y - axle.Y, left.Last, l, -side, width, wheels);
        Spray.Effects.Observe(ref right.SprayTravel, p.Y + axle.Y, right.Last, r, side, width, wheels);
    }

    internal void End()
    {
        Spray?.Publish();
        if (_tracks.Publish())
        {
            if (_image == null)
            {
                _image = Image.CreateFromData(GroundTracks.Width, _tracks.Height, false, Image.Format.Rgbaf, _tracks.Pixels);
                _texture = ImageTexture.CreateFromImage(_image);
                _material.SetShaderParameter("track_data", _texture);
            }
            else
            {
                _image.SetData(GroundTracks.Width, _tracks.Height, false, Image.Format.Rgbaf, _tracks.Pixels);
                _texture!.Update(_image);
            }
        }
        if (!_visible && _tracks.Count == 0) return;
        _visible = _tracks.Count > 0;
        _material.SetShaderParameter("track_grid", _visible
            ? new Vector4(_tracks.Columns, _tracks.BinSize, (float)_time, GroundTracks.Lifetime) : Vector4.Zero);
    }
}
