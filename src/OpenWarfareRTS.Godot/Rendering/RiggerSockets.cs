using Godot;

namespace OpenWarfareRTS.Godot.Rendering;

// Rigger v002. Same local space as LaunchLocal, sampled at the atlas frames by pack_iso.py.
internal static class RiggerSockets
{
    internal static Vector3 At(string clip, int frame) => clip switch
    {
        "Build" => Build[frame],
        "Weld" => Weld[frame],
        "Scan" => Scan[frame],
        _ => throw new ArgumentOutOfRangeException(nameof(clip))
    };

    private static readonly Vector3[] Build =
    [
        new(0.3436f, 1.5571f, -0.2967f),
        new(0.3385f, 1.5546f, -0.3238f),
        new(0.3289f, 1.5435f, -0.3792f),
        new(0.3244f, 1.5235f, -0.4277f),
        new(0.3278f, 1.5077f, -0.4539f),
        new(0.3321f, 1.5069f, -0.4593f),
        new(0.3353f, 1.5078f, -0.4604f),
        new(0.3361f, 1.5065f, -0.4596f),
        new(0.3341f, 1.5044f, -0.4577f),
        new(0.3304f, 1.5037f, -0.4565f),
        new(0.3264f, 1.5054f, -0.4569f),
        new(0.3241f, 1.5080f, -0.4582f),
        new(0.3246f, 1.5091f, -0.4591f),
        new(0.3279f, 1.5074f, -0.4588f),
        new(0.3317f, 1.5071f, -0.4543f),
        new(0.3320f, 1.5216f, -0.4279f),
        new(0.3333f, 1.5415f, -0.3789f),
        new(0.3392f, 1.5541f, -0.3237f),
    ];

    private static readonly Vector3[] Weld =
    [
        new(-0.3877f, 0.5422f, -0.5138f),
        new(-0.3589f, 0.5827f, -0.5637f),
        new(-0.3115f, 0.6652f, -0.6738f),
        new(-0.2620f, 0.7395f, -0.7765f),
        new(-0.1692f, 0.7708f, -0.8056f),
        new(-0.0858f, 0.7739f, -0.7881f),
        new(-0.0430f, 0.7809f, -0.7785f),
        new(-0.0638f, 0.7876f, -0.7840f),
        new(-0.1370f, 0.7905f, -0.8005f),
        new(-0.2227f, 0.7884f, -0.8168f),
        new(-0.2735f, 0.7822f, -0.8248f),
        new(-0.2606f, 0.7750f, -0.8223f),
        new(-0.1912f, 0.7710f, -0.8098f),
        new(-0.1198f, 0.7634f, -0.7836f),
        new(-0.1858f, 0.7069f, -0.7153f),
        new(-0.3124f, 0.6224f, -0.6131f),
        new(-0.3793f, 0.5535f, -0.5274f),
    ];

    private static readonly Vector3[] Scan =
    [
        new(-0.3204f, 1.4864f, -0.1988f),
        new(-0.3072f, 1.4920f, -0.2292f),
        new(-0.2843f, 1.4958f, -0.2798f),
        new(-0.2687f, 1.4944f, -0.3088f),
        new(-0.2555f, 1.4996f, -0.3148f),
        new(-0.2462f, 1.5044f, -0.3143f),
        new(-0.2457f, 1.5011f, -0.3123f),
        new(-0.2535f, 1.4949f, -0.3111f),
        new(-0.2646f, 1.4939f, -0.3124f),
        new(-0.2727f, 1.4991f, -0.3156f),
        new(-0.2715f, 1.5026f, -0.3177f),
        new(-0.2615f, 1.4991f, -0.3157f),
        new(-0.2549f, 1.4956f, -0.3072f),
        new(-0.2771f, 1.4964f, -0.2789f),
        new(-0.3068f, 1.4920f, -0.2292f),
    ];
}
