using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HatingKapatid.Migrations
{
    /// <inheritdoc />
    public partial class PersistDormData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "SubmittedById",
                table: "Verifications",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<string>(
                name: "ApprovalsJson",
                table: "Verifications",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "ClientId",
                table: "Verifications",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "RejectionsJson",
                table: "Verifications",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByLabel",
                table: "Verifications",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "CycleOffset",
                table: "Dorms",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "DeletedChoreIdsJson",
                table: "Dorms",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ExternalId",
                table: "Dorms",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StateJson",
                table: "Dorms",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Assigned",
                table: "DormMembers",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "BedLabel",
                table: "DormMembers",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Completed",
                table: "DormMembers",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Area",
                table: "Chores",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "ClientId",
                table: "Chores",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletedAt",
                table: "Chores",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Frequency",
                table: "Chores",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_Dorms_ExternalId",
                table: "Dorms",
                column: "ExternalId",
                unique: true,
                filter: "[ExternalId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Dorms_ExternalId",
                table: "Dorms");

            migrationBuilder.DropColumn(
                name: "ApprovalsJson",
                table: "Verifications");

            migrationBuilder.DropColumn(
                name: "ClientId",
                table: "Verifications");

            migrationBuilder.DropColumn(
                name: "RejectionsJson",
                table: "Verifications");

            migrationBuilder.DropColumn(
                name: "SubmittedByLabel",
                table: "Verifications");

            migrationBuilder.DropColumn(
                name: "CycleOffset",
                table: "Dorms");

            migrationBuilder.DropColumn(
                name: "DeletedChoreIdsJson",
                table: "Dorms");

            migrationBuilder.DropColumn(
                name: "ExternalId",
                table: "Dorms");

            migrationBuilder.DropColumn(
                name: "StateJson",
                table: "Dorms");

            migrationBuilder.DropColumn(
                name: "Assigned",
                table: "DormMembers");

            migrationBuilder.DropColumn(
                name: "BedLabel",
                table: "DormMembers");

            migrationBuilder.DropColumn(
                name: "Completed",
                table: "DormMembers");

            migrationBuilder.DropColumn(
                name: "Area",
                table: "Chores");

            migrationBuilder.DropColumn(
                name: "ClientId",
                table: "Chores");

            migrationBuilder.DropColumn(
                name: "CompletedAt",
                table: "Chores");

            migrationBuilder.DropColumn(
                name: "Frequency",
                table: "Chores");

            migrationBuilder.AlterColumn<int>(
                name: "SubmittedById",
                table: "Verifications",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);
        }
    }
}
