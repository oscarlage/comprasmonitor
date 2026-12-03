using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOpportunityConnectors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ConnectorKeywords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectorId = table.Column<string>(type: "text", nullable: true),
                    Keyword = table.Column<string>(type: "text", nullable: false),
                    NormalizedKeyword = table.Column<string>(type: "text", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    KeywordType = table.Column<string>(type: "text", nullable: false),
                    MatchType = table.Column<string>(type: "text", nullable: false),
                    Weight = table.Column<int>(type: "integer", nullable: false),
                    SearchRemote = table.Column<bool>(type: "boolean", nullable: false),
                    ClassifyLocal = table.Column<bool>(type: "boolean", nullable: false),
                    ScopeObject = table.Column<bool>(type: "boolean", nullable: false),
                    ScopeTitle = table.Column<bool>(type: "boolean", nullable: false),
                    ScopeDescription = table.Column<bool>(type: "boolean", nullable: false),
                    ScopeItems = table.Column<bool>(type: "boolean", nullable: false),
                    ScopeDocuments = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConnectorKeywords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ConnectorRunLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectorId = table.Column<string>(type: "text", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    RecordsScanned = table.Column<int>(type: "integer", nullable: false),
                    RecordsNew = table.Column<int>(type: "integer", nullable: false),
                    RecordsUpdated = table.Column<int>(type: "integer", nullable: false),
                    RecordsUnchanged = table.Column<int>(type: "integer", nullable: false),
                    RecordsFailed = table.Column<int>(type: "integer", nullable: false),
                    DocumentsFound = table.Column<int>(type: "integer", nullable: false),
                    HttpRequests = table.Column<int>(type: "integer", nullable: false),
                    Retries = table.Column<int>(type: "integer", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConnectorRunLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ConnectorSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectorId = table.Column<string>(type: "text", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "integer", nullable: false),
                    LastRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConnectorSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Opportunities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Portal = table.Column<string>(type: "text", nullable: false),
                    Connector = table.Column<string>(type: "text", nullable: false),
                    SourceType = table.Column<string>(type: "text", nullable: false),
                    ExternalId = table.Column<string>(type: "text", nullable: false),
                    ProcessNumber = table.Column<string>(type: "text", nullable: true),
                    Title = table.Column<string>(type: "text", nullable: true),
                    Object = table.Column<string>(type: "text", nullable: true),
                    Description = table.Column<string>(type: "text", nullable: true),
                    BuyerEntity = table.Column<string>(type: "text", nullable: true),
                    BuyerUnit = table.Column<string>(type: "text", nullable: true),
                    Modality = table.Column<string>(type: "text", nullable: true),
                    ProcessType = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ProposalStartAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ProposalEndAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SessionAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SourceUrl = table.Column<string>(type: "text", nullable: true),
                    DetailUrl = table.Column<string>(type: "text", nullable: true),
                    CapturedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RawHash = table.Column<string>(type: "text", nullable: true),
                    ContentHash = table.Column<string>(type: "text", nullable: true),
                    RelevanceScore = table.Column<int>(type: "integer", nullable: false),
                    RelevanceLevel = table.Column<string>(type: "text", nullable: false),
                    DiscoveryKeyword = table.Column<string>(type: "text", nullable: true),
                    DiscoveryMethod = table.Column<string>(type: "text", nullable: true),
                    DetailFetched = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Opportunities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ConnectorKeywordAliases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectorKeywordId = table.Column<Guid>(type: "uuid", nullable: false),
                    Alias = table.Column<string>(type: "text", nullable: false),
                    NormalizedAlias = table.Column<string>(type: "text", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConnectorKeywordAliases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ConnectorKeywordAliases_ConnectorKeywords_ConnectorKeywordId",
                        column: x => x.ConnectorKeywordId,
                        principalTable: "ConnectorKeywords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OpportunityChangeEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventType = table.Column<string>(type: "text", nullable: false),
                    Field = table.Column<string>(type: "text", nullable: true),
                    OldValue = table.Column<string>(type: "text", nullable: true),
                    NewValue = table.Column<string>(type: "text", nullable: true),
                    DetectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpportunityChangeEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpportunityChangeEvents_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OpportunityDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    DocumentType = table.Column<string>(type: "text", nullable: true),
                    Url = table.Column<string>(type: "text", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FileHash = table.Column<string>(type: "text", nullable: true),
                    DownloadStatus = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpportunityDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpportunityDocuments_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OpportunityItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    Unit = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpportunityItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpportunityItems_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OpportunityKeywordHits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectorKeywordId = table.Column<Guid>(type: "uuid", nullable: true),
                    Keyword = table.Column<string>(type: "text", nullable: false),
                    NormalizedKeyword = table.Column<string>(type: "text", nullable: false),
                    SourceSection = table.Column<string>(type: "text", nullable: false),
                    SourceReference = table.Column<string>(type: "text", nullable: true),
                    Weight = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpportunityKeywordHits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpportunityKeywordHits_ConnectorKeywords_ConnectorKeywordId",
                        column: x => x.ConnectorKeywordId,
                        principalTable: "ConnectorKeywords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_OpportunityKeywordHits_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ConnectorKeywordAliases_ConnectorKeywordId",
                table: "ConnectorKeywordAliases",
                column: "ConnectorKeywordId");

            migrationBuilder.CreateIndex(
                name: "IX_ConnectorKeywords_ConnectorId_Active",
                table: "ConnectorKeywords",
                columns: new[] { "ConnectorId", "Active" });

            migrationBuilder.CreateIndex(
                name: "IX_ConnectorRunLogs_ConnectorId_StartedAt",
                table: "ConnectorRunLogs",
                columns: new[] { "ConnectorId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ConnectorSettings_ConnectorId",
                table: "ConnectorSettings",
                column: "ConnectorId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Opportunities_Portal_SourceType_ExternalId",
                table: "Opportunities",
                columns: new[] { "Portal", "SourceType", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Opportunities_RelevanceLevel_LastSeenAt",
                table: "Opportunities",
                columns: new[] { "RelevanceLevel", "LastSeenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityChangeEvents_OpportunityId_DetectedAt",
                table: "OpportunityChangeEvents",
                columns: new[] { "OpportunityId", "DetectedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDocuments_OpportunityId_Url",
                table: "OpportunityDocuments",
                columns: new[] { "OpportunityId", "Url" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityItems_OpportunityId_Number",
                table: "OpportunityItems",
                columns: new[] { "OpportunityId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityKeywordHits_ConnectorKeywordId",
                table: "OpportunityKeywordHits",
                column: "ConnectorKeywordId");

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityKeywordHits_OpportunityId",
                table: "OpportunityKeywordHits",
                column: "OpportunityId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConnectorKeywordAliases");

            migrationBuilder.DropTable(
                name: "ConnectorRunLogs");

            migrationBuilder.DropTable(
                name: "ConnectorSettings");

            migrationBuilder.DropTable(
                name: "OpportunityChangeEvents");

            migrationBuilder.DropTable(
                name: "OpportunityDocuments");

            migrationBuilder.DropTable(
                name: "OpportunityItems");

            migrationBuilder.DropTable(
                name: "OpportunityKeywordHits");

            migrationBuilder.DropTable(
                name: "ConnectorKeywords");

            migrationBuilder.DropTable(
                name: "Opportunities");
        }
    }
}
