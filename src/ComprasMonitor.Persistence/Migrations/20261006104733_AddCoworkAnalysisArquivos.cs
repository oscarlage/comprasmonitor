using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCoworkAnalysisArquivos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DriveCertameFileId",
                table: "ProcessAnalyses",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DriveDocumentosFaltantesFileId",
                table: "ProcessAnalyses",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DrivePlanilhaFileId",
                table: "ProcessAnalyses",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DriveRelatorioFileId",
                table: "ProcessAnalyses",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DriveCertameFileId",
                table: "ProcessAnalyses");

            migrationBuilder.DropColumn(
                name: "DriveDocumentosFaltantesFileId",
                table: "ProcessAnalyses");

            migrationBuilder.DropColumn(
                name: "DrivePlanilhaFileId",
                table: "ProcessAnalyses");

            migrationBuilder.DropColumn(
                name: "DriveRelatorioFileId",
                table: "ProcessAnalyses");
        }
    }
}
