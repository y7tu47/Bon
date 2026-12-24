using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace BonDemo.Data;

/// <summary>A customer. The phone is Identity's own PhoneNumber; both are empty until the first checkout.</summary>
public class ApplicationUser : IdentityUser
{
    [PersonalData, MaxLength(300)]
    public string? Address { get; set; }

    /// <summary>Set by an admin in حسابي, and shown to customers at checkout.</summary>
    [PersonalData, MaxLength(100)]
    public string? InstapayNumber { get; set; }
}
