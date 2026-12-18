using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IIIFAuth2.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class access_service_role_providerlabel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "label",
                table: "access_service_role_providers",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ordinal",
                table: "access_service_role_providers",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "label",
                table: "access_service_role_providers");

            migrationBuilder.DropColumn(
                name: "ordinal",
                table: "access_service_role_providers");
        }
    }
}
