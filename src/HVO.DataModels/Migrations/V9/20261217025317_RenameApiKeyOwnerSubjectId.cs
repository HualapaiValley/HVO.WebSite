using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HVO.DataModels.Migrations.V9
{
    /// <inheritdoc />
    public partial class RenameApiKeyOwnerSubjectId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "EntraObjectId",
                schema: "v9",
                table: "ApiKeyOwner",
                newName: "SubjectId");

            migrationBuilder.RenameIndex(
                name: "IX_ApiKeyOwner_EntraObjectId",
                schema: "v9",
                table: "ApiKeyOwner",
                newName: "IX_ApiKeyOwner_SubjectId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "SubjectId",
                schema: "v9",
                table: "ApiKeyOwner",
                newName: "EntraObjectId");

            migrationBuilder.RenameIndex(
                name: "IX_ApiKeyOwner_SubjectId",
                schema: "v9",
                table: "ApiKeyOwner",
                newName: "IX_ApiKeyOwner_EntraObjectId");
        }
    }
}
