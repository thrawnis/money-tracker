using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MoneyTracker.Migrations
{
    /// <inheritdoc />
    public partial class Investments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InvestmentTrades",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    AccountId = table.Column<int>(type: "integer", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SymbolEncrypted = table.Column<string>(type: "text", nullable: false),
                    NameEncrypted = table.Column<string>(type: "text", nullable: true),
                    Shares = table.Column<decimal>(type: "numeric(20,8)", precision: 20, scale: 8, nullable: false),
                    Price = table.Column<decimal>(type: "numeric(20,6)", precision: 20, scale: 6, nullable: true),
                    Fees = table.Column<decimal>(type: "numeric", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: true),
                    SplitRatio = table.Column<decimal>(type: "numeric(20,8)", precision: 20, scale: 8, nullable: true),
                    AcquiredDate = table.Column<DateOnly>(type: "date", nullable: true),
                    NotesEncrypted = table.Column<string>(type: "text", nullable: true),
                    ImportKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvestmentTrades", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvestmentTrades_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Securities",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Exchange = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PricesFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    PricesThrough = table.Column<DateOnly>(type: "date", nullable: true),
                    LastFetchedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Securities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvestmentLotPicks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SellTradeId = table.Column<int>(type: "integer", nullable: false),
                    LotTradeId = table.Column<int>(type: "integer", nullable: false),
                    Shares = table.Column<decimal>(type: "numeric(20,8)", precision: 20, scale: 8, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvestmentLotPicks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvestmentLotPicks_InvestmentTrades_LotTradeId",
                        column: x => x.LotTradeId,
                        principalTable: "InvestmentTrades",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InvestmentLotPicks_InvestmentTrades_SellTradeId",
                        column: x => x.SellTradeId,
                        principalTable: "InvestmentTrades",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SecurityPrices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SecurityId = table.Column<int>(type: "integer", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Close = table.Column<decimal>(type: "numeric(20,6)", precision: 20, scale: 6, nullable: false),
                    AdjClose = table.Column<decimal>(type: "numeric(20,6)", precision: 20, scale: 6, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecurityPrices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SecurityPrices_Securities_SecurityId",
                        column: x => x.SecurityId,
                        principalTable: "Securities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InvestmentLotPicks_LotTradeId",
                table: "InvestmentLotPicks",
                column: "LotTradeId");

            migrationBuilder.CreateIndex(
                name: "IX_InvestmentLotPicks_SellTradeId",
                table: "InvestmentLotPicks",
                column: "SellTradeId");

            migrationBuilder.CreateIndex(
                name: "IX_InvestmentTrades_AccountId",
                table: "InvestmentTrades",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_InvestmentTrades_UserId_AccountId_Date",
                table: "InvestmentTrades",
                columns: new[] { "UserId", "AccountId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_Securities_Symbol",
                table: "Securities",
                column: "Symbol",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SecurityPrices_SecurityId_Date",
                table: "SecurityPrices",
                columns: new[] { "SecurityId", "Date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InvestmentLotPicks");

            migrationBuilder.DropTable(
                name: "SecurityPrices");

            migrationBuilder.DropTable(
                name: "InvestmentTrades");

            migrationBuilder.DropTable(
                name: "Securities");
        }
    }
}
