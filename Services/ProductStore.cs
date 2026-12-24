using System.Data;
using System.Globalization;
using BonDemo.Models;
using Microsoft.Data.SqlClient;

namespace BonDemo.Services;

/// <summary>Reads and writes the menu in SQL Server using ADO.NET.</summary>
public class ProductStore(Database database)
{
    public const string Currency = "ج.م";

    /// <summary>Raised after every change so that open pages can refresh.</summary>
    public event Action? Changed;

    /// <summary>For changes made elsewhere, such as an order taking stock.</summary>
    public void NotifyChanged() => Changed?.Invoke();

    public static string FormatPrice(decimal price) =>
        price.ToString("0.##", CultureInfo.InvariantCulture);

    public async Task<List<Product>> GetAllAsync()
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand("SELECT * FROM dbo.Products ORDER BY Id DESC", connection);
        await using var reader = await command.ExecuteReaderAsync();

        var products = new List<Product>();
        while (await reader.ReadAsync()) products.Add(Read(reader));
        return products;
    }

    public async Task AddAsync(Product product)
    {
        await using (var connection = await database.OpenAsync())
            await InsertAsync(product, connection);
        Changed?.Invoke();
    }

    /// <param name="shownWeight">The stock the admin saw. If they left it alone, orders made since then still count.</param>
    /// <returns>False when the product no longer exists.</returns>
    public async Task<bool> UpdateAsync(Product product, decimal shownWeight)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand("""
            UPDATE dbo.Products
            SET Name = @Name, Origin = @Origin, RoastLevel = @RoastLevel, Description = @Description,
                TotalWeight = CASE WHEN @TotalWeight = @ShownWeight THEN TotalWeight ELSE @TotalWeight END,
                KilogramPrice = @KilogramPrice
            WHERE Id = @Id
            """, connection);
        command.Parameters.Add(new SqlParameter("@ShownWeight", SqlDbType.Decimal) { Precision = 10, Scale = 3, Value = shownWeight });
        command.Parameters.Add("@Id", SqlDbType.Int).Value = product.Id;
        AddValues(command, product);
        var updated = await command.ExecuteNonQueryAsync() > 0;
        Changed?.Invoke();
        return updated;
    }

    /// <summary>Deletes a product; the database also removes it from every cart.</summary>
    /// <returns>False when it was ordered, or paid for and waiting, so it has to stay.</returns>
    public async Task<bool> DeleteAsync(int id)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand("""
            IF EXISTS (SELECT 1 FROM dbo.CartItems i
                       JOIN dbo.Carts c ON c.Id = i.CartId
                       JOIN dbo.Payments p ON p.UserId = c.UserId AND p.Status = N'Pending'
                       WHERE i.ProductId = @Id)
                SELECT 0;
            ELSE
            BEGIN
                DELETE FROM dbo.Products WHERE Id = @Id;
                SELECT 1;
            END
            """, connection);
        command.Parameters.Add("@Id", SqlDbType.Int).Value = id;
        try
        {
            if ((int)(await command.ExecuteScalarAsync())! == 0) return false;
        }
        catch (SqlException error) when (error.Number == 547)
        {
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    internal static async Task InsertAsync(Product product, SqlConnection connection, SqlTransaction? transaction = null)
    {
        await using var command = new SqlCommand("""
            INSERT INTO dbo.Products (Name, Origin, RoastLevel, Description, TotalWeight, KilogramPrice)
            VALUES (@Name, @Origin, @RoastLevel, @Description, @TotalWeight, @KilogramPrice)
            """, connection, transaction);
        AddValues(command, product);
        await command.ExecuteNonQueryAsync();
    }

    internal static Product Read(SqlDataReader reader) => new()
    {
        Id = reader.GetInt32(reader.GetOrdinal("Id")),
        Name = reader.GetString(reader.GetOrdinal("Name")),
        Origin = ReadText(reader, "Origin"),
        RoastLevel = Enum.Parse<RoastLevel>(reader.GetString(reader.GetOrdinal("RoastLevel")), ignoreCase: true),
        Description = ReadText(reader, "Description"),
        TotalWeight = reader.GetDecimal(reader.GetOrdinal("TotalWeight")),
        KilogramPrice = reader.GetDecimal(reader.GetOrdinal("KilogramPrice")),
    };

    private static string? ReadText(SqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static void AddValues(SqlCommand command, Product product)
    {
        var p = command.Parameters;
        p.Add("@Name", SqlDbType.NVarChar, 100).Value = product.Name.Trim();
        p.Add("@Origin", SqlDbType.NVarChar, 100).Value = TextOrNull(product.Origin);
        p.Add("@RoastLevel", SqlDbType.NVarChar, 10).Value = product.RoastLevel.ToString();
        p.Add("@Description", SqlDbType.NVarChar, 300).Value = TextOrNull(product.Description);
        p.Add(new SqlParameter("@TotalWeight", SqlDbType.Decimal) { Precision = 10, Scale = 3, Value = product.TotalWeight });
        p.Add(new SqlParameter("@KilogramPrice", SqlDbType.Decimal) { Precision = 10, Scale = 2, Value = product.KilogramPrice });
    }

    private static object TextOrNull(string? text) =>
        string.IsNullOrWhiteSpace(text) ? DBNull.Value : text.Trim();
}
