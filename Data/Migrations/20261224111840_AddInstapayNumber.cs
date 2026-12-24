using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BonDemo.Data.Migrations;

/// <inheritdoc />
public partial class _20261224111840_AddInstapayNumber : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "InstapayNumber",
            table: "AspNetUsers",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "InstapayNumber",
            table: "AspNetUsers");
    }
}
