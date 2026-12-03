using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowManualAgendaEventos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "OrigemMensagemId",
                table: "AgendaEventos",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "CriadoPorUserId",
                table: "AgendaEventos",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgendaEventos_CriadoPorUserId",
                table: "AgendaEventos",
                column: "CriadoPorUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_AgendaEventos_Users_CriadoPorUserId",
                table: "AgendaEventos",
                column: "CriadoPorUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AgendaEventos_Users_CriadoPorUserId",
                table: "AgendaEventos");

            migrationBuilder.DropIndex(
                name: "IX_AgendaEventos_CriadoPorUserId",
                table: "AgendaEventos");

            migrationBuilder.DropColumn(
                name: "CriadoPorUserId",
                table: "AgendaEventos");

            migrationBuilder.AlterColumn<Guid>(
                name: "OrigemMensagemId",
                table: "AgendaEventos",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
