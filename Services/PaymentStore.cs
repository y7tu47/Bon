using System.Data;
using BonDemo.Models;
using Microsoft.Data.SqlClient;

namespace BonDemo.Services;

/// <summary>A payment waiting for an admin. The customer's details are null if they deleted their account.</summary>
public record PendingPayment(int Id, DateTime CreatedAt, string? Email, string? Phone, string? Address);

public enum PaymentResult { Saved, NotAPhoto, AlreadyWaiting, CartEmpty }

public enum ReviewResult { Done, AlreadyReviewed, NothingToOrder, NotEnoughStock }

/// <summary>Saves InstaPay payments: the row with ADO.NET, and the photo as App_Data/receipts/{payment id}.jpg.</summary>
public class PaymentStore(Database database, IWebHostEnvironment environment, PushNotifier push, ProductStore products)
{
    public const int MaxPhotoBytes = 5 * 1024 * 1024;

    // Returned by the SQL in AddAsync instead of a payment id.
    private const int AlreadyWaiting = -1, CartEmpty = -2;

    // Outside wwwroot, so a photo can't be opened by guessing its address.
    private readonly string folder = Path.Combine(environment.ContentRootPath, "App_Data", "receipts");

    public async Task<PaymentResult> AddAsync(string userId, byte[] photo)
    {
        if (ExtensionOf(photo) is not { } extension) return PaymentResult.NotAPhoto;

        await using var connection = await database.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        await using var command = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @CartId UNIQUEIDENTIFIER;
            UPDATE dbo.Carts SET UpdatedAt = SYSUTCDATETIME(), @CartId = Id WHERE UserId = @UserId;  -- locks the cart

            IF EXISTS (SELECT 1 FROM dbo.Payments WHERE UserId = @UserId AND Status = N'Pending')
            BEGIN
                SELECT @AlreadyWaiting;
                RETURN;
            END

            -- Keep exactly what the total showed: never more than the stock, and nothing sold out.
            DELETE c FROM dbo.CartItems c JOIN dbo.Products p ON p.Id = c.ProductId
            WHERE c.CartId = @CartId AND p.TotalWeight < @PackWeight;
            UPDATE c SET Quantity = FLOOR(p.TotalWeight / @PackWeight)
            FROM dbo.CartItems c JOIN dbo.Products p ON p.Id = c.ProductId
            WHERE c.CartId = @CartId AND p.TotalWeight < c.Quantity * @PackWeight;

            IF NOT EXISTS (SELECT 1 FROM dbo.CartItems WHERE CartId = @CartId)
            BEGIN
                SELECT @CartEmpty;
                RETURN;
            END

            INSERT INTO dbo.Payments (UserId) VALUES (@UserId);
            SELECT CAST(SCOPE_IDENTITY() AS INT);
            """, connection, transaction);
        command.Parameters.Add("@UserId", SqlDbType.NVarChar, 450).Value = userId;
        command.Parameters.Add("@AlreadyWaiting", SqlDbType.Int).Value = AlreadyWaiting;
        command.Parameters.Add("@CartEmpty", SqlDbType.Int).Value = CartEmpty;
        command.Parameters.Add(new SqlParameter("@PackWeight", SqlDbType.Decimal) { Precision = 10, Scale = 3, Value = Product.PackWeight });

        var id = (int)(await command.ExecuteScalarAsync())!;

        if (id == AlreadyWaiting) return PaymentResult.AlreadyWaiting;
        if (id == CartEmpty) return PaymentResult.CartEmpty;

        // The row is only committed once its photo is on disk.
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, id + extension), photo);
        await transaction.CommitAsync();
        products.NotifyChanged();  // the customer's other open pages lock the cart
        push.NotifyAdmins("دفع جديد بانتظار التأكيد", $"دفع رقم {id}. اضغط لمراجعته.", "admin/payments");
        return PaymentResult.Saved;
    }

    /// <summary>True while the customer has a payment that no admin has reviewed.</summary>
    public async Task<bool> IsWaitingAsync(string userId)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT COUNT(*) FROM dbo.Payments WHERE UserId = @UserId AND Status = N'Pending'", connection);
        command.Parameters.Add("@UserId", SqlDbType.NVarChar, 450).Value = userId;
        return (int)(await command.ExecuteScalarAsync())! > 0;
    }

    /// <summary>Payments waiting for an admin, oldest first.</summary>
    public async Task<List<PendingPayment>> GetPendingAsync()
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand("""
            SELECT p.Id, p.CreatedAt, u.Email, u.PhoneNumber, u.Address
            FROM dbo.Payments p
            LEFT JOIN dbo.AspNetUsers u ON u.Id = p.UserId
            WHERE p.Status = N'Pending'
            ORDER BY p.Id
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();

        var payments = new List<PendingPayment>();
        while (await reader.ReadAsync())
            payments.Add(new PendingPayment(reader.GetInt32(0), reader.GetDateTime(1),
                reader[2] as string, reader[3] as string, reader[4] as string));
        return payments;
    }

    /// <summary>
    /// Confirms or rejects a waiting payment, and tells the customer.
    /// Confirming also turns the customer's cart into an order and takes it from the stock. It all happens together or not at all.
    /// </summary>
    public async Task<ReviewResult> ReviewAsync(int id, bool confirm)
    {
        string? userId;
        await using (var connection = await database.OpenAsync())
        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync())
        {
            await using (var review = new SqlCommand("""
                SET NOCOUNT ON;
                -- The cart is always locked before the payment, so two requests can't block each other.
                DECLARE @Customer NVARCHAR(450) = (SELECT UserId FROM dbo.Payments WHERE Id = @Id);
                UPDATE dbo.Carts SET UpdatedAt = SYSUTCDATETIME() WHERE UserId = @Customer;

                UPDATE dbo.Payments
                SET Status = @Status, ReviewedAt = SYSUTCDATETIME()
                OUTPUT inserted.UserId
                WHERE Id = @Id AND Status = N'Pending'
                """, connection, transaction))
            {
                review.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                review.Parameters.Add("@Status", SqlDbType.NVarChar, 10).Value = confirm ? "Confirmed" : "Rejected";
                await using var reader = await review.ExecuteReaderAsync();
                if (!await reader.ReadAsync()) return ReviewResult.AlreadyReviewed;
                userId = reader[0] as string;
            }

            // Leaving without a commit undoes the confirmation too.
            if (confirm)
            {
                var order = await CreateOrderAsync(id, connection, transaction);
                if (order != ReviewResult.Done) return order;
            }
            await transaction.CommitAsync();
        }
        products.NotifyChanged();

        if (userId is not null)
        {
            if (confirm) push.NotifyUser(userId, "تم تأكيد الدفع", "استلمنا تحويلك. شكرًا لك.", "");
            else push.NotifyUser(userId, "لم نتمكن من تأكيد الدفع", "راجع صورة التحويل ثم أرسلها من جديد.", "checkout");
        }
        return ReviewResult.Done;
    }

    /// <summary>Moves the customer's cart into a new order and takes its weight from the stock.</summary>
    private static async Task<ReviewResult> CreateOrderAsync(int paymentId, SqlConnection connection, SqlTransaction transaction)
    {
        await using var command = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @UserId NVARCHAR(450) = (SELECT UserId FROM dbo.Payments WHERE Id = @PaymentId);
            DECLARE @CartId UNIQUEIDENTIFIER = (SELECT Id FROM dbo.Carts WHERE UserId = @UserId);
            DECLARE @OrderId INT, @Items INT, @Short INT;

            -- UPDLOCK keeps another order from taking the same stock at the same moment.
            SELECT @Items = COUNT(*), @Short = COUNT(CASE WHEN p.TotalWeight < c.Quantity * @PackWeight THEN 1 END)
            FROM dbo.CartItems c
            JOIN dbo.Products p WITH (UPDLOCK) ON p.Id = c.ProductId
            WHERE c.CartId = @CartId;

            IF @Items > 0 AND @Short = 0
            BEGIN
                INSERT INTO dbo.Orders (UserId, PaymentId) VALUES (@UserId, @PaymentId);
                SET @OrderId = SCOPE_IDENTITY();

                INSERT INTO dbo.OrderItems (OrderId, ProductId, Weight)
                SELECT @OrderId, ProductId, Quantity * @PackWeight FROM dbo.CartItems WHERE CartId = @CartId;

                UPDATE p SET TotalWeight = p.TotalWeight - i.Weight
                FROM dbo.Products p
                JOIN dbo.OrderItems i ON i.ProductId = p.Id
                WHERE i.OrderId = @OrderId;

                DELETE FROM dbo.CartItems WHERE CartId = @CartId;
            END
            SELECT @Items, @Short;
            """, connection, transaction);
        command.Parameters.Add("@PaymentId", SqlDbType.Int).Value = paymentId;
        command.Parameters.Add(new SqlParameter("@PackWeight", SqlDbType.Decimal) { Precision = 10, Scale = 3, Value = Product.PackWeight });
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return reader.GetInt32(0) == 0 ? ReviewResult.NothingToOrder
            : reader.GetInt32(1) > 0 ? ReviewResult.NotEnoughStock
            : ReviewResult.Done;
    }

    public (string Path, string Type)? FindPhoto(int id)
    {
        foreach (var (extension, type) in new[] { (".jpg", "image/jpeg"), (".png", "image/png"), (".webp", "image/webp") })
        {
            var path = Path.Combine(folder, id + extension);
            if (File.Exists(path)) return (path, type);
        }
        return null;
    }

    /// <summary>Checks the first bytes, because a file's name can claim to be anything.</summary>
    private static string? ExtensionOf(ReadOnlySpan<byte> file) =>
        file.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
        : file.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? ".png"
        : file.Length > 12 && file.StartsWith("RIFF"u8) && file[8..12].SequenceEqual("WEBP"u8) ? ".webp"
        : null;
}
