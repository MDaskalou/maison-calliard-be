using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MaisonCalliard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProductDesigns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DesignId",
                table: "CartItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DesignImagePosition",
                table: "CartItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DesignImageUrl",
                table: "CartItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DesignName",
                table: "CartItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DesignNameEn",
                table: "CartItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DesignNameSe",
                table: "CartItems",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProductDesigns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NameSe = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    NameEn = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ImageUrl = table.Column<string>(type: "text", nullable: false),
                    ImagePosition = table.Column<string>(type: "text", nullable: false),
                    IsAvailable = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductDesigns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductDesigns_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductDesigns_ProductId_SortOrder",
                table: "ProductDesigns",
                columns: new[] { "ProductId", "SortOrder" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductDesigns");

            migrationBuilder.DropColumn(
                name: "DesignId",
                table: "CartItems");

            migrationBuilder.DropColumn(
                name: "DesignImagePosition",
                table: "CartItems");

            migrationBuilder.DropColumn(
                name: "DesignImageUrl",
                table: "CartItems");

            migrationBuilder.DropColumn(
                name: "DesignName",
                table: "CartItems");

            migrationBuilder.DropColumn(
                name: "DesignNameEn",
                table: "CartItems");

            migrationBuilder.DropColumn(
                name: "DesignNameSe",
                table: "CartItems");
        }
    }
}
