using BonDemo.Models;

namespace BonDemo.Services;

/// <summary>The products a new database starts with. An existing Products table is left as it is.</summary>
public static class SampleMenu
{
    public static readonly IReadOnlyList<Product> Products =
    [
        new() { Name = "يرغاتشيف", Origin = "إثيوبيا", RoastLevel = RoastLevel.Light, TotalWeight = 18, KilogramPrice = 140, Description = "إيحاءات زهرية وحمضية، مناسبة للتقطير." },
        new() { Name = "حرازي", Origin = "اليمن", RoastLevel = RoastLevel.Light, TotalWeight = 7.5m, KilogramPrice = 220, Description = "إيحاءات فواكه مجففة، مناسبة للقهوة العربية." },
        new() { Name = "سوبريمو", Origin = "كولومبيا", RoastLevel = RoastLevel.Medium, TotalWeight = 25, KilogramPrice = 110, Description = "قوام متوازن بإيحاءات كراميل ومكسرات." },
        new() { Name = "سانتوس", Origin = "البرازيل", RoastLevel = RoastLevel.Medium, TotalWeight = 40, KilogramPrice = 90, Description = "حموضة منخفضة وطعم شوكولاتة خفيف." },
        new() { Name = "سومطرة", Origin = "إندونيسيا", RoastLevel = RoastLevel.Dark, TotalWeight = 12, KilogramPrice = 120, Description = "قوام ثقيل بإيحاءات ترابية وتوابل." },
        new() { Name = "خلطة الإسبريسو", RoastLevel = RoastLevel.Dark, TotalWeight = 30, KilogramPrice = 100, Description = "خلطة قوية بكريما كثيفة لماكينة الإسبريسو." },
    ];
}
