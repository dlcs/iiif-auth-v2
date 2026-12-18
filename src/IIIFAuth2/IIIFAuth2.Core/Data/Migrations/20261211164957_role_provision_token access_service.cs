using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IIIFAuth2.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class role_provision_tokenaccess_service : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "access_service_id",
                table: "role_provision_tokens",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "access_service_id",
                table: "role_provision_tokens");
        }
    }
}
