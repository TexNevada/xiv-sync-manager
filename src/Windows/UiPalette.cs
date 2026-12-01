using System.Numerics;

namespace XivSyncManager.Windows;

/// <summary>Semantic colours shared by every window, chosen per theme.</summary>
internal sealed record UiPalette(
    Vector4 GoodText,
    Vector4 WarnText,
    Vector4 BadText,
    Vector4 GoodFill,
    Vector4 WarnFill,
    Vector4 BadFill,
    Vector4 NeutralFill,
    Vector4 FillText)
{
    private static readonly UiPalette Dark = new(
        GoodText: new(0.50f, 0.85f, 0.60f, 1),
        WarnText: new(1.00f, 0.80f, 0.40f, 1),
        BadText: new(1.00f, 0.40f, 0.40f, 1),
        GoodFill: new(0.10f, 0.40f, 0.18f, 1),
        WarnFill: new(0.42f, 0.28f, 0.06f, 1),
        BadFill: new(0.60f, 0.12f, 0.16f, 1),
        NeutralFill: new(0.25f, 0.28f, 0.33f, 1),
        FillText: Vector4.One);

    private static readonly UiPalette Light = new(
        GoodText: new(0.12f, 0.45f, 0.22f, 1),
        WarnText: new(0.50f, 0.32f, 0.02f, 1),
        BadText: new(0.70f, 0.10f, 0.10f, 1),
        GoodFill: new(0.16f, 0.50f, 0.26f, 1),
        WarnFill: new(0.62f, 0.42f, 0.08f, 1),
        BadFill: new(0.70f, 0.16f, 0.18f, 1),
        NeutralFill: new(0.48f, 0.50f, 0.54f, 1),
        FillText: Vector4.One);

    public static UiPalette For(SyncTheme theme) => theme == SyncTheme.PaperAndInk ? Light : Dark;

    public static Vector4 Hovered(Vector4 fill) => fill + new Vector4(0.08f, 0.08f, 0.08f, 0);
    public static Vector4 Active(Vector4 fill) => fill + new Vector4(0.04f, 0.04f, 0.04f, 0);

    /// <summary>Accent used to tell the three syncs apart in compact badges.</summary>
    public static Vector4 ProviderAccent(SyncProvider provider) => provider switch
    {
        SyncProvider.Lightless => new(0.95f, 0.80f, 0.30f, 1),
        SyncProvider.Snowcloak => new(0.45f, 0.78f, 1.00f, 1),
        _ => new(0.80f, 0.55f, 1.00f, 1),
    };

    public static string ProviderLetter(SyncProvider provider) => provider switch
    {
        SyncProvider.Lightless => "L",
        SyncProvider.Snowcloak => "S",
        _ => "P",
    };
}
