using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenHost.Panel.Data.Migrations
{
    /// <inheritdoc />
    public partial class Provisioning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Error",
                table: "ServiceItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ParentItemId",
                table: "ServiceItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "ServiceItems",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "IpAddresses",
                table: "Servers",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DeletesItem",
                table: "Jobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Sensitive",
                table: "Jobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ServiceItemId",
                table: "Jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServiceItems_ParentItemId",
                table: "ServiceItems",
                column: "ParentItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ServiceItems_ParentItemId",
                table: "ServiceItems");

            migrationBuilder.DropColumn(
                name: "Error",
                table: "ServiceItems");

            migrationBuilder.DropColumn(
                name: "ParentItemId",
                table: "ServiceItems");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "ServiceItems");

            migrationBuilder.DropColumn(
                name: "IpAddresses",
                table: "Servers");

            migrationBuilder.DropColumn(
                name: "DeletesItem",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "Sensitive",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "ServiceItemId",
                table: "Jobs");
        }
    }
}
