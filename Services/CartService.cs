using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using BonDemo.Models;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.Data.SqlClient;

namespace BonDemo.Services;

/// <param name="Requested">Packs the customer asked for, which may be more than is left in stock.</param>
public record CartItem(Product Product, int Requested)
{
    /// <summary>Packs that can actually be sold; 0 when sold out.</summary>
    public int Quantity => Math.Min(Requested, Product.PacksInStock);
    public decimal Weight => Quantity * Product.PackWeight;
    public decimal Total => Math.Round(Product.KilogramPrice * Weight, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// The current cart. A signed-in customer has one cart on every device. A visitor's cart belongs to
/// the browser, which keeps its encrypted id, and becomes the customer's cart when they sign in.
/// </summary>
public class CartService(Database database, ProtectedLocalStorage browser, AuthenticationStateProvider authentication)
{
    private const string StorageKey = "cart";

    // Quick repeated clicks run one after another, so an older reload can't overwrite a newer one.
    private readonly SemaphoreSlim gate = new(1, 1);
    private Task? start;
    private Guid cartId;

    /// <summary>Null until the cart has been loaded.</summary>
    public IReadOnlyList<CartItem>? Items { get; private set; }

    /// <summary>True while a payment waits for the admin: the cart can't change, because it becomes the order.</summary>
    public bool Waiting { get; private set; }

    public const string WaitingMessage = "دفعتك بانتظار التأكيد، ولا يمكن تغيير السلة حتى نراجعها.";

    // Quantity never exceeds the stock, so sold-out items stay listed but cost nothing.
    public int Count => (Items ?? []).Sum(i => i.Quantity);
    public decimal Weight => (Items ?? []).Sum(i => i.Weight);
    public decimal Total => (Items ?? []).Sum(i => i.Total);

    public event Action? Changed;

    public int QuantityOf(int productId) =>
        Items?.FirstOrDefault(i => i.Product.Id == productId)?.Quantity ?? 0;

    /// <summary>Loads the cart once. Needs JavaScript, so call it from OnAfterRenderAsync.</summary>
    public Task StartAsync() => start ??= LoadAsync();

    /// <summary>Adds one pack, unless the cart already holds all the stock.</summary>
    public Task AddAsync(int productId) => ChangeAsync("""
        DECLARE @Limit INT =
            (SELECT CASE WHEN TotalWeight >= @Quantity * @PackWeight THEN @Quantity ELSE FLOOR(TotalWeight / @PackWeight) END
             FROM dbo.Products WHERE Id = @ProductId);
        IF @Limit >= 1
        BEGIN
            -- A visitor's cart is only saved once something is put in it.
            INSERT INTO dbo.Carts (Id)
            SELECT @CartId
            WHERE NOT EXISTS (SELECT 1 FROM dbo.Carts WITH (UPDLOCK, HOLDLOCK) WHERE Id = @CartId);

            UPDATE dbo.CartItems WITH (UPDLOCK, SERIALIZABLE)
            SET Quantity = CASE WHEN Quantity < @Limit THEN Quantity + 1 ELSE @Limit END
            WHERE CartId = @CartId AND ProductId = @ProductId;

            IF @@ROWCOUNT = 0
                INSERT INTO dbo.CartItems (CartId, ProductId, Quantity) VALUES (@CartId, @ProductId, 1);
        END
        """, productId, Product.MaxPacks);

    public Task SetQuantityAsync(int productId, int quantity) => ChangeAsync(
        "UPDATE dbo.CartItems SET Quantity = @Quantity WHERE CartId = @CartId AND ProductId = @ProductId;",
        productId, Math.Clamp(quantity, 1, Product.MaxPacks));

    public Task RemoveAsync(int productId) => ChangeAsync(
        "DELETE FROM dbo.CartItems WHERE CartId = @CartId AND ProductId = @ProductId;", productId, 0);

    /// <summary>Reads the cart again, for example after the admin changes a price.</summary>
    public async Task ReloadAsync()
    {
        await StartAsync();
        await gate.WaitAsync();
        try { await ReadItemsAsync(); }
        finally { gate.Release(); }
        Changed?.Invoke();
    }

    private async Task LoadAsync()
    {
        try
        {
            var saved = await browser.GetAsync<Guid>(StorageKey);
            if (saved.Success) cartId = saved.Value;
        }
        catch (CryptographicException)
        {
            // The id was altered or its encryption key is gone, so start a new cart.
        }

        // Signing in or out reloads the page, which starts a new CartService, so one check is enough.
#pragma warning disable BL0013
        var user = (await authentication.GetAuthenticationStateAsync()).User;
#pragma warning restore BL0013
        var userId = user.Identity?.IsAuthenticated == true ? user.FindFirstValue(ClaimTypes.NameIdentifier) : null;

        if (userId is not null)
        {
            var visitorCartId = cartId;
            (cartId, var waiting) = await OpenCustomerCartAsync(userId, visitorCartId);
            // While a payment waits, the visitor's cart stays in the browser and is added on a later visit.
            if (visitorCartId != Guid.Empty && !waiting) await browser.DeleteAsync(StorageKey);
        }
        else if (cartId == Guid.Empty || await BelongsToCustomerAsync(cartId))
        {
            cartId = Guid.NewGuid();
            await browser.SetAsync(StorageKey, cartId);
        }

        await ReadItemsAsync();
        Changed?.Invoke();
    }

    /// <summary>Finds or creates the customer's cart, and moves what they chose before signing in to it.</summary>
    private async Task<(Guid CartId, bool Waiting)> OpenCustomerCartAsync(string userId, Guid visitorCartId)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand("""
            SET NOCOUNT, XACT_ABORT ON;
            BEGIN TRANSACTION;

            DECLARE @CartId UNIQUEIDENTIFIER =
                (SELECT Id FROM dbo.Carts WITH (UPDLOCK, HOLDLOCK) WHERE UserId = @UserId);
            DECLARE @Waiting BIT = CASE WHEN @CartId IS NOT NULL
                AND EXISTS (SELECT 1 FROM dbo.Payments WHERE UserId = @UserId AND Status = N'Pending') THEN 1 ELSE 0 END;

            IF @CartId IS NULL
            BEGIN
                -- First cart: take over the visitor's cart, or start an empty one.
                UPDATE dbo.Carts SET UserId = @UserId, UpdatedAt = SYSUTCDATETIME()
                WHERE Id = @VisitorCartId AND UserId IS NULL;

                SET @CartId = CASE WHEN @@ROWCOUNT = 1 THEN @VisitorCartId ELSE NEWID() END;

                INSERT INTO dbo.Carts (Id, UserId)
                SELECT @CartId, @UserId WHERE NOT EXISTS (SELECT 1 FROM dbo.Carts WHERE Id = @CartId);
            END
            ELSE IF @Waiting = 0 AND EXISTS (SELECT 1 FROM dbo.Carts WITH (UPDLOCK, HOLDLOCK) WHERE Id = @VisitorCartId AND UserId IS NULL)
            BEGIN
                UPDATE mine
                SET Quantity = CASE WHEN mine.Quantity + theirs.Quantity > @MaxPacks THEN @MaxPacks
                                    ELSE mine.Quantity + theirs.Quantity END
                FROM dbo.CartItems mine
                JOIN dbo.CartItems theirs ON theirs.ProductId = mine.ProductId AND theirs.CartId = @VisitorCartId
                WHERE mine.CartId = @CartId;

                INSERT INTO dbo.CartItems (CartId, ProductId, Quantity, AddedAt)
                SELECT @CartId, ProductId, Quantity, AddedAt
                FROM dbo.CartItems
                WHERE CartId = @VisitorCartId
                  AND ProductId NOT IN (SELECT ProductId FROM dbo.CartItems WHERE CartId = @CartId);

                DELETE FROM dbo.Carts WHERE Id = @VisitorCartId;
                UPDATE dbo.Carts SET UpdatedAt = SYSUTCDATETIME() WHERE Id = @CartId;
            END

            COMMIT;
            SELECT @CartId, @Waiting;
            """, connection);
        command.Parameters.Add("@UserId", SqlDbType.NVarChar, 450).Value = userId;
        command.Parameters.Add("@VisitorCartId", SqlDbType.UniqueIdentifier).Value = visitorCartId;
        command.Parameters.Add("@MaxPacks", SqlDbType.Int).Value = Product.MaxPacks;
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetGuid(0), reader.GetBoolean(1));
    }

    /// <summary>True after signing out, when the browser must not keep showing the customer's cart.</summary>
    private async Task<bool> BelongsToCustomerAsync(Guid id)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT COUNT(*) FROM dbo.Carts WHERE Id = @CartId AND UserId IS NOT NULL", connection);
        command.Parameters.Add("@CartId", SqlDbType.UniqueIdentifier).Value = id;
        return (int)(await command.ExecuteScalarAsync())! > 0;
    }

    private async Task ChangeAsync(string sql, int productId, int quantity)
    {
        await StartAsync();
        await gate.WaitAsync();
        try
        {
            await using (var connection = await database.OpenAsync())
            await using (var command = new SqlCommand($"""
                SET XACT_ABORT ON;
                BEGIN TRANSACTION;
                -- Updating the cart first locks it, so a payment can't be sent halfway through a change.
                DECLARE @UserId NVARCHAR(450);
                UPDATE dbo.Carts SET UpdatedAt = SYSUTCDATETIME(), @UserId = UserId WHERE Id = @CartId;
                IF NOT EXISTS (SELECT 1 FROM dbo.Payments WHERE UserId = @UserId AND Status = N'Pending')
                BEGIN
                    {sql}
                END
                COMMIT;
                """, connection))
            {
                command.Parameters.Add("@CartId", SqlDbType.UniqueIdentifier).Value = cartId;
                command.Parameters.Add("@ProductId", SqlDbType.Int).Value = productId;
                command.Parameters.Add("@Quantity", SqlDbType.Int).Value = quantity;
                command.Parameters.Add(new SqlParameter("@PackWeight", SqlDbType.Decimal) { Precision = 10, Scale = 3, Value = Product.PackWeight });
                await command.ExecuteNonQueryAsync();
            }
            await ReadItemsAsync();
        }
        finally { gate.Release(); }
        Changed?.Invoke();
    }

    private async Task ReadItemsAsync()
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand("""
            SELECT p.*, c.Quantity
            FROM dbo.CartItems c
            JOIN dbo.Products p ON p.Id = c.ProductId
            WHERE c.CartId = @CartId
            ORDER BY c.AddedAt, p.Id;

            SELECT COUNT(*)
            FROM dbo.Payments p
            JOIN dbo.Carts c ON c.UserId = p.UserId
            WHERE c.Id = @CartId AND p.Status = N'Pending';
            """, connection);
        command.Parameters.Add("@CartId", SqlDbType.UniqueIdentifier).Value = cartId;
        await using var reader = await command.ExecuteReaderAsync();

        var items = new List<CartItem>();
        while (await reader.ReadAsync())
            items.Add(new CartItem(ProductStore.Read(reader), reader.GetInt32(reader.GetOrdinal("Quantity"))));
        await reader.NextResultAsync();
        await reader.ReadAsync();
        Waiting = reader.GetInt32(0) > 0;
        Items = items;
    }
}
