using Godot;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class GrassContactView
{
    private readonly GrassContacts _contacts = new();
    private Image? _image;
    private ImageTexture? _texture;

    internal Color AddPlant(Vector3 root, Color tint)
    {
        int id = _contacts.Add(new(root.X, root.Y, root.Z), (byte)tint.B8);
        // Reserve alpha <= 1 for the backdrop and editor instances with ordinary tints.
        return new(tint.R, tint.G, id % GrassContacts.Width, 2 + id / GrassContacts.Width);
    }

    internal void Bind(ShaderMaterial material)
    {
        if (_contacts.Height == 0) return;
        _contacts.Seal();
        _image = Image.CreateFromData(GrassContacts.Width, _contacts.Height, false, Image.Format.Rgba8, _contacts.Pixels);
        _texture = ImageTexture.CreateFromImage(_image);
        material.SetShaderParameter("grass_contacts", _texture);
    }

    internal void Begin(uint viewer, double seconds) => _contacts.Begin(viewer, seconds);

    internal void Observe(Vector3 position, Vector2 forward, Vector2 halfSize, bool walking) =>
        _contacts.Observe(new(position.X, position.Y, position.Z), new(forward.X, forward.Y), new(halfSize.X, halfSize.Y), walking);

    internal void End()
    {
        if (!_contacts.End() || _image == null || _texture == null) return;
        _image.SetData(GrassContacts.Width, _contacts.Height, false, Image.Format.Rgba8, _contacts.Pixels);
        _texture.Update(_image);
    }
}
