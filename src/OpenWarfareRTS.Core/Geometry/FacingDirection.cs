namespace OpenWarfareRTS.Core.Presentation;

public readonly record struct FacingDirection(int X, int Y)
{
    public static FacingDirection North => new(0, -1);
    public static FacingDirection FromQuarterTurns(int quarterTurns) => quarterTurns switch
    {
        1 => new(1, 0),
        2 => new(0, 1),
        3 => new(-1, 0),
        _ => North
    };
}
