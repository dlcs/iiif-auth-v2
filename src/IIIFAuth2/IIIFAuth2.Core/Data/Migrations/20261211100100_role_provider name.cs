using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IIIFAuth2.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class role_providername : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "name",
                table: "role_providers",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Name after the access service the provider is the only provider of (1:1 until multi-provider services),
            // service names are unique per customer. Otherwise fall back to the id, which is unique
            migrationBuilder.Sql(@"
update role_providers rp
set name = coalesce(
    (select min(a.name)
     from access_services a
     join access_service_role_providers j on j.access_service_id = a.id
     where j.role_provider_id = rp.id
       and (select count(*) from access_service_role_providers c where c.access_service_id = a.id) = 1),
    'provider-' || rp.id::text);");

            // Default was only required for backfilling existing rows
            migrationBuilder.Sql("alter table role_providers alter column name drop default;");

            migrationBuilder.CreateIndex(
                name: "ix_role_providers_customer_name",
                table: "role_providers",
                columns: new[] { "customer", "name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_role_providers_customer_name",
                table: "role_providers");

            migrationBuilder.DropColumn(
                name: "name",
                table: "role_providers");
        }
    }
}
