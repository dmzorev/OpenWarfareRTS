using Godot;

internal static class PlayerPalette
{
    internal const int Black = 16;
    // Keep these IDs stable for lobby recipes and replays.
    private static readonly (string Name, Color Color)[] Entries =
    [
        ("Синий", new("#367dff")),
        ("Красный", new("#f33b42")),
        ("Зелёный", new("#63cb52")),
        ("Золотой", new("#ffcd40")),
        ("Бирюзовый", new("#24d9b2")),
        ("Фиолетовый", new("#a26aea")),
        ("Оранжевый", new("#ff8129")),
        ("Розовый", new("#f49dba")),
        ("Небесный", new("#51caff")),
        ("Лаймовый", new("#c1eb4b")),
        ("Бордовый", new("#ab4061")),
        ("Фуксия", new("#da50cf")),
        ("Морской", new("#328b87")),
        ("Медный", new("#ad633a")),
        ("Жемчужный", new("#f3edf6")),
        ("Чёрный", new("#1D1E33")),
    ];

    private static readonly Texture2D?[] Swatches = new Texture2D?[MatchSeat.ColorCount];
    private static readonly Texture2D?[] MutedSwatches = new Texture2D?[MatchSeat.ColorCount];
    private static Texture2D? _randomSwatch;
    internal static readonly Color NeutralMarker = new("#c2bea4");
    internal static string Name(int id) => id == MatchSeat.RandomColor ? "Случайный" : Entries[id - 1].Name;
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
