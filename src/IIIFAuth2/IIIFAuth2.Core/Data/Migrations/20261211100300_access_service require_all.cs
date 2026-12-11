using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IIIFAuth2.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class access_servicerequire_all : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "require_all",
                table: "access_services",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "require_all",
                table: "access_services");
        }
    }
}
