using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IIIFAuth2.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class access_servicerole_providers : Migration
    {
        /// <inheritdoc />
        /// <remarks>
        /// access_services.role_provider_id and roles.access_service_id are kept (nullable, unmapped) for a release to
        /// allow rollback, they are dropped in a later migration
        /// </remarks>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "access_service_role_providers",
                columns: table => new
                {
                    access_service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_provider_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_access_service_role_providers", x => new { x.access_service_id, x.role_provider_id });
                    table.ForeignKey(
                        name: "fk_access_service_role_providers_access_services_access_servic",
                        column: x => x.access_service_id,
                        principalTable: "access_services",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_access_service_role_providers_role_providers_role_provider_",
                        column: x => x.role_provider_id,
                        principalTable: "role_providers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_access_service_role_providers_role_provider_id",
                table: "access_service_role_providers",
                column: "role_provider_id");

            migrationBuilder.Sql(@"
insert into access_service_role_providers (access_service_id, role_provider_id)
select id, role_provider_id from access_services where role_provider_id is not null;");

            migrationBuilder.AddColumn<Guid>(
                name: "role_provider_id",
                table: "roles",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql(@"
update roles r
set role_provider_id = a.role_provider_id
from access_services a
where a.id = r.access_service_id;");

            // Every role must be offered by a provider - fail rather than guess
            migrationBuilder.Sql(@"
do $$
declare unresolved text;
begin
    select string_agg(customer || ':' || id, ', ') into unresolved from roles where role_provider_id is null;
    if unresolved is not null then
        raise exception 'Roles whose access_service has no role_provider, fix before migrating: %', unresolved;
    end if;
end $$;");

            migrationBuilder.AlterColumn<Guid>(
                name: "role_provider_id",
                table: "roles",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_roles_role_provider_id",
                table: "roles",
                column: "role_provider_id");

            migrationBuilder.AddForeignKey(
                name: "fk_roles_role_providers_role_provider_id",
                table: "roles",
                column: "role_provider_id",
                principalTable: "role_providers",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Legacy columns: no longer written, so must be nullable and must not block deletes
            migrationBuilder.DropForeignKey(
                name: "fk_access_services_role_providers_role_provider_id",
                table: "access_services");

            migrationBuilder.DropIndex(
                name: "ix_access_services_role_provider_id",
                table: "access_services");

            migrationBuilder.AlterColumn<Guid>(
                name: "access_service_id",
                table: "roles",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");
        }

        /// <inheritdoc />
        /// <remarks>
        /// Lossless for single-provider access services. Legacy columns are backfilled for rows written since Up
        /// </remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Single-provider services only, multi-provider services can't be represented
            migrationBuilder.Sql(@"
update access_services a
set role_provider_id = j.role_provider_id
from access_service_role_providers j
where j.access_service_id = a.id
  and a.role_provider_id is null
  and (select count(*) from access_service_role_providers c where c.access_service_id = a.id) = 1;");

            migrationBuilder.Sql(@"
update roles r
set access_service_id = j.access_service_id
from (select distinct on (role_provider_id) role_provider_id, access_service_id
      from access_service_role_providers
      order by role_provider_id, access_service_id) j
where j.role_provider_id = r.role_provider_id
  and r.access_service_id is null;");

            migrationBuilder.AlterColumn<Guid>(
                name: "access_service_id",
                table: "roles",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_access_services_role_provider_id",
                table: "access_services",
                column: "role_provider_id");

            migrationBuilder.AddForeignKey(
                name: "fk_access_services_role_providers_role_provider_id",
                table: "access_services",
                column: "role_provider_id",
                principalTable: "role_providers",
                principalColumn: "id");

            migrationBuilder.DropForeignKey(
                name: "fk_roles_role_providers_role_provider_id",
                table: "roles");

            migrationBuilder.DropIndex(
                name: "ix_roles_role_provider_id",
                table: "roles");

            migrationBuilder.DropColumn(
                name: "role_provider_id",
                table: "roles");

            migrationBuilder.DropTable(
                name: "access_service_role_providers");
        }
    }
}
