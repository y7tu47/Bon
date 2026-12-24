using System.Data;
using Microsoft.Data.SqlClient;

namespace BonDemo.Services;

/// <summary>An order and who made it. The customer's details are null if they deleted their account.</summary>
public record Order(int Id, DateTime CreatedAt, int PaymentId, string? Email, string? Phone, string? Address, List<OrderItem> Items);

public record OrderItem(string Name, decimal Weight);

/// <summary>Reads the orders that confirming a payment creates.</summary>
public class OrderStore(Database database)
{
    /// <summary>All orders, newest first.</summary>
    public Task<List<Order>> GetAllAsync() => ReadAsync("");

    /// <summary>One customer's orders, newest first.</summary>
    public Task<List<Order>> GetForUserAsync(string userId) =>
        ReadAsync("WHERE o.UserId = @UserId", new SqlParameter("@UserId", SqlDbType.NVarChar, 450) { Value = userId });

    private async Task<List<Order>> ReadAsync(string filter, params SqlParameter[] parameters)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand($"""
            SELECT o.Id, o.CreatedAt, o.PaymentId, u.Email, u.PhoneNumber, u.Address, p.Name, i.Weight
            FROM dbo.Orders o
            JOIN dbo.OrderItems i ON i.OrderId = o.Id
            JOIN dbo.Products p ON p.Id = i.ProductId
            LEFT JOIN dbo.AspNetUsers u ON u.Id = o.UserId
            {filter}
            ORDER BY o.Id DESC, p.Name
            """, connection);
        command.Parameters.AddRange(parameters);
        await using var reader = await command.ExecuteReaderAsync();

        // One row per product, so an order's rows follow each other.
        var orders = new List<Order>();
        while (await reader.ReadAsync())
        {
            var id = reader.GetInt32(0);
            if (orders.Count == 0 || orders[^1].Id != id)
                orders.Add(new Order(id, reader.GetDateTime(1), reader.GetInt32(2),
                    reader[3] as string, reader[4] as string, reader[5] as string, []));
            orders[^1].Items.Add(new OrderItem(reader.GetString(6), reader.GetDecimal(7)));
        }
        return orders;
    }
}
