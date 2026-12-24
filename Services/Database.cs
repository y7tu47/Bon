using System.Data;
using BonDemo.Models;
using Microsoft.Data.SqlClient;

namespace BonDemo.Services;

/// <summary>Opens SQL Server connections, and creates the shop's tables on first run.</summary>
public class Database(IConfiguration configuration)
{
    private readonly string connectionString = configuration.GetConnectionString("BonDemo")
        ?? throw new InvalidOperationException("Connection string 'BonDemo' is missing from the settings.");

    public async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task InitializeAsync()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        // The sample menu is only added together with the table, so a menu emptied by the admin stays empty.
        await using (var create = new SqlCommand(CreateProducts, connection, transaction))
        {
            if ((int)(await create.ExecuteScalarAsync())! == 1)
            {
                // The menu lists the newest product first, so insert in reverse.
                foreach (var product in SampleMenu.Products.Reverse())
                    await ProductStore.InsertAsync(product, connection, transaction);
            }
        }

        foreach (var sql in new[] { CreateCarts, CreateCartItems, CreatePayments, CreateOrders, CreateOrderItems, CreatePushSubscriptions })
        {
            await using var create = new SqlCommand(sql, connection, transaction);
            await create.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    private const string CreateProducts = """
        IF OBJECT_ID(N'dbo.Products') IS NULL
        BEGIN
            CREATE TABLE dbo.Products
            (
                Id            INT IDENTITY PRIMARY KEY,
                Name          NVARCHAR(100) NOT NULL,
                Origin        NVARCHAR(100) NULL,
                RoastLevel    NVARCHAR(10)  NOT NULL,  -- Light, Medium or Dark
                Description   NVARCHAR(300) NULL,
                TotalWeight   DECIMAL(10,3) NOT NULL,  -- kilograms in stock
                KilogramPrice DECIMAL(10,2) NOT NULL
            );
            SELECT 1;
        END
        ELSE SELECT 0;
        """;

    // UserId points at the Identity tables, which Program.cs creates first.
    private const string CreateCarts = """
        IF OBJECT_ID(N'dbo.Carts') IS NULL
        BEGIN
            CREATE TABLE dbo.Carts
            (
                Id        UNIQUEIDENTIFIER PRIMARY KEY,
                UserId    NVARCHAR(450) NULL REFERENCES dbo.AspNetUsers (Id) ON DELETE CASCADE,  -- NULL for a visitor
                CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
                UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
            );
            -- One cart per signed-in customer.
            CREATE UNIQUE INDEX UX_Carts_UserId ON dbo.Carts (UserId) WHERE UserId IS NOT NULL;
        END
        """;

    private const string CreateCartItems = """
        IF OBJECT_ID(N'dbo.CartItems') IS NULL
            CREATE TABLE dbo.CartItems
            (
                CartId    UNIQUEIDENTIFIER NOT NULL
                    CONSTRAINT FK_CartItems_Carts REFERENCES dbo.Carts (Id) ON DELETE CASCADE,
                ProductId INT NOT NULL REFERENCES dbo.Products (Id) ON DELETE CASCADE,
                Quantity  INT NOT NULL CHECK (Quantity BETWEEN 1 AND 99),  -- 250 g packs
                AddedAt   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
                PRIMARY KEY (CartId, ProductId)
            );
        ELSE IF OBJECT_ID(N'dbo.FK_CartItems_Carts') IS NULL
        BEGIN
            -- The table is older than dbo.Carts: keep its carts and link them.
            INSERT INTO dbo.Carts (Id) SELECT DISTINCT CartId FROM dbo.CartItems;
            ALTER TABLE dbo.CartItems ADD CONSTRAINT FK_CartItems_Carts
                FOREIGN KEY (CartId) REFERENCES dbo.Carts (Id) ON DELETE CASCADE;
        END
        """;

    // Deleting an account empties UserId, so the sales records stay.
    private const string CreatePayments = """
        IF OBJECT_ID(N'dbo.Payments') IS NULL
        BEGIN
            CREATE TABLE dbo.Payments
            (
                Id         INT IDENTITY PRIMARY KEY,
                UserId     NVARCHAR(450) NULL REFERENCES dbo.AspNetUsers (Id) ON DELETE SET NULL,
                Status     NVARCHAR(10)  NOT NULL DEFAULT N'Pending' CHECK (Status IN (N'Pending', N'Confirmed', N'Rejected')),
                CreatedAt  DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
                ReviewedAt DATETIME2     NULL
            );
        END
        ELSE IF COLUMNPROPERTY(OBJECT_ID(N'dbo.Payments'), N'Reference', 'AllowsNull') = 0
        BEGIN
            -- Older tables have a transfer number that is no longer asked for: keep the saved ones, and allow none.
            DROP INDEX IF EXISTS UX_Payments_Reference ON dbo.Payments;
            ALTER TABLE dbo.Payments ALTER COLUMN Reference NVARCHAR(50) NULL;
        END
        """;

    private const string CreateOrders = """
        IF OBJECT_ID(N'dbo.Orders') IS NULL
            CREATE TABLE dbo.Orders
            (
                Id        INT IDENTITY PRIMARY KEY,
                UserId    NVARCHAR(450) NULL REFERENCES dbo.AspNetUsers (Id) ON DELETE SET NULL,
                PaymentId INT       NOT NULL UNIQUE REFERENCES dbo.Payments (Id),
                CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
            );
        """;

    private const string CreateOrderItems = """
        IF OBJECT_ID(N'dbo.OrderItems') IS NULL
            CREATE TABLE dbo.OrderItems
            (
                OrderId   INT NOT NULL REFERENCES dbo.Orders (Id) ON DELETE CASCADE,
                ProductId INT NOT NULL REFERENCES dbo.Products (Id),
                Weight    DECIMAL(10,3) NOT NULL CHECK (Weight > 0),  -- kilograms
                PRIMARY KEY (OrderId, ProductId)
            );
        """;

    private const string CreatePushSubscriptions = """
        IF OBJECT_ID(N'dbo.PushSubscriptions') IS NULL
            CREATE TABLE dbo.PushSubscriptions
            (
                Id       INT IDENTITY PRIMARY KEY,
                UserId   NVARCHAR(450) NOT NULL REFERENCES dbo.AspNetUsers (Id) ON DELETE CASCADE,
                Endpoint VARCHAR(1000) NOT NULL UNIQUE,  -- the device's address at its browser's push service
                P256dh   VARCHAR(100)  NOT NULL,         -- the two keys that encrypt messages to the device
                Auth     VARCHAR(50)   NOT NULL
            );
        """;
}
