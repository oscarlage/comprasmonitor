using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompanyNotificationSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CompanyNotificationSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SmtpHost = table.Column<string>(type: "text", nullable: true),
                    SmtpPorta = table.Column<int>(type: "integer", nullable: true),
                    SmtpUsuario = table.Column<string>(type: "text", nullable: true),
                    SmtpSenhaProtegida = table.Column<string>(type: "text", nullable: true),
                    SmtpRemetente = table.Column<string>(type: "text", nullable: true),
                    SmtpUsarSsl = table.Column<bool>(type: "boolean", nullable: false),
                    TelegramBotUsuario = table.Column<string>(type: "text", nullable: true),
                    TelegramBotTokenProtegido = table.Column<string>(type: "text", nullable: true),
                    WhatsAppPhoneNumberId = table.Column<string>(type: "text", nullable: true),
                    WhatsAppBusinessAccountId = table.Column<string>(type: "text", nullable: true),
                    WhatsAppAccessTokenProtegido = table.Column<string>(type: "text", nullable: true),
                    AtualizadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompanyNotificationSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompanyNotificationSettings_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CompanyNotificationSettings_CompanyId",
                table: "CompanyNotificationSettings",
                column: "CompanyId",
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE "CompanyNotificationSettings" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "CompanyNotificationSettings" FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_notification_settings_isolation ON "CompanyNotificationSettings"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS company_notification_settings_isolation ON "CompanyNotificationSettings";
                ALTER TABLE "CompanyNotificationSettings" DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "CompanyNotificationSettings");
        }
    }
}
