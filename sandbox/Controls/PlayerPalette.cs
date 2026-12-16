using OpenWarfareRTS.Godot.Controls;
using Godot;

internal static class PlayerPalette
{
    internal const int Black = 16;
    // Keep these IDs stable for lobby recipes and replays.
    private static readonly (string Name, Color Color)[] Entries =
    [
        ("colors.blue", new("#367dff")),
        ("colors.red", new("#f33b42")),
        ("colors.green", new("#63cb52")),
        ("colors.gold", new("#ffcd40")),
        ("colors.turquoise", new("#24d9b2")),
        ("colors.purple", new("#a26aea")),
        ("colors.orange", new("#ff8129")),
        ("colors.pink", new("#f49dba")),
        ("colors.sky-blue", new("#51caff")),
        ("colors.lime", new("#c1eb4b")),
        ("colors.burgundy", new("#ab4061")),
        ("colors.fuchsia", new("#da50cf")),
        ("colors.teal", new("#328b87")),
        ("colors.copper", new("#ad633a")),
        ("colors.pearl", new("#f3edf6")),
        ("colors.black", new("#1D1E33")),
    ];

    private static readonly Texture2D?[] Swatches = new Texture2D?[MatchSeat.ColorCount];
    private static readonly Texture2D?[] MutedSwatches = new Texture2D?[MatchSeat.ColorCount];
    private static Texture2D? _randomSwatch;
    internal static readonly Color NeutralMarker = new("#c2bea4");
    internal static string Name(int id) => id == MatchSeat.RandomColor ? Loc.Text("colors.random") : Loc.Text(Entries[id - 1].Name);
    internal static Color Paint(int id) => Entries[id - 1].Color;
    internal static Color Marker(int id) => id == Black ? new("#798a9f") : Paint(id);

    internal static Texture2D Swatch(int id, bool muted = false)
    {
        if (id == MatchSeat.RandomColor)
        {
            if (_randomSwatch is not null) return _randomSwatch;
            using var sample = NewSwatch();
            sample.FillRect(new Rect2I(1, 1, 9, 9), Paint(1));
            sample.FillRect(new Rect2I(10, 1, 9, 9), Paint(2));
            sample.FillRect(new Rect2I(1, 10, 9, 9), Paint(3));
            sample.FillRect(new Rect2I(10, 10, 9, 9), Paint(4));
            return _randomSwatch = ImageTexture.CreateFromImage(sample);
        }
        int index = id - 1;
        var cache = muted ? MutedSwatches : Swatches;
        if (cache[index] is { } existing) return existing;
        using var image = NewSwatch();
        var color = Paint(id);
        if (muted)
        {
            float gray = (color.R * .2126f + color.G * .7152f + color.B * .0722f);
            color = color.Lerp(new Color(gray, gray, gray), .7f);
        }
        image.FillRect(new Rect2I(1, 1, 18, 18), color);
        return cache[index] = ImageTexture.CreateFromImage(image);
    }

    private static Image NewSwatch()
    {
        var image = Image.CreateEmpty(20, 20, false, Image.Format.Rgba8);
        image.Fill(new("#bed0b9"));
        return image;
    }
}
