using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace BonDemo.Models;

/// <summary>Saved in the database by name: Light, Medium or Dark.</summary>
public enum RoastLevel { Light, Medium, Dark }

public class Product
{
    /// <summary>Coffee is sold in packs of this many kilograms.</summary>
    public const decimal PackWeight = 0.25m;

    /// <summary>The most packs of one product a cart can hold.</summary>
    public const int MaxPacks = 99;

    public int Id { get; set; }

    [Required(ErrorMessage = "اكتب اسم المنتج")]
    [StringLength(100, ErrorMessage = "الاسم أطول من 100 حرف")]
    public string Name { get; set; } = "";

    [StringLength(100, ErrorMessage = "المنشأ أطول من 100 حرف")]
    public string? Origin { get; set; }

    public RoastLevel RoastLevel { get; set; } = RoastLevel.Medium;

    [StringLength(300, ErrorMessage = "الوصف أطول من 300 حرف")]
    public string? Description { get; set; }

    /// <summary>Kilograms in stock.</summary>
    [Range(0, 9999999, ErrorMessage = "الكمية يجب أن تكون صفرًا أو أكثر")]
    public decimal TotalWeight { get; set; }

    [Range(0.01, 99999999, ErrorMessage = "السعر يجب أن يكون أكبر من صفر")]
    public decimal KilogramPrice { get; set; }

    /// <summary>Whole packs that can be sold from the stock, up to <see cref="MaxPacks"/>.</summary>
    public int PacksInStock => (int)Math.Min(Math.Floor(TotalWeight / PackWeight), MaxPacks);

    public bool Available => PacksInStock > 0;

    public Product Clone() => (Product)MemberwiseClone();

    public static string RoastName(RoastLevel level) => level switch
    {
        RoastLevel.Light => "تحميص فاتح",
        RoastLevel.Medium => "تحميص متوسط",
        _ => "تحميص داكن",
    };

    public static string FormatWeight(decimal kilograms) => kilograms is > 0 and < 1
        ? (kilograms * 1000).ToString("0.#", CultureInfo.InvariantCulture) + " غ"
        : kilograms.ToString("0.###", CultureInfo.InvariantCulture) + " كغ";
}
