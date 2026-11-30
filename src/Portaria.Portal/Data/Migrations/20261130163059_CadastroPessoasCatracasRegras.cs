using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Portaria.Portal.Data.Migrations
{
    /// <inheritdoc />
    public partial class CadastroPessoasCatracasRegras : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Photo",
                table: "AccessRequests");

            migrationBuilder.DropColumn(
                name: "PhotoContentType",
                table: "AccessRequests");

            // Colunas antigas (foto no pedido) saem; as novas de saída nascem vazias. NÃO é
            // renomeação: o gerador sugeriu renomear, o que daria "saiu às" a pedidos antigos.
            migrationBuilder.DropColumn(
                name: "PhotoPurgedAtUtc",
                table: "AccessRequests");

            migrationBuilder.DropColumn(
                name: "ConsentAtUtc",
                table: "AccessRequests");

            migrationBuilder.AddColumn<DateTime>(
                name: "ExitedAtUtc",
                table: "AccessRequests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExitReleasedAtUtc",
                table: "AccessRequests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Rule",
                table: "Offices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "SingleUse");

            migrationBuilder.AddColumn<string>(
                name: "ExitReleasedByName",
                table: "AccessRequests",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PersonId",
                table: "AccessRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Rule",
                table: "AccessRequests",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "SingleUse");

            migrationBuilder.CreateTable(
                name: "AccessEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PersonId = table.Column<Guid>(type: "uuid", nullable: true),
                    AccessRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    OfficeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TurnstileId = table.Column<Guid>(type: "uuid", nullable: true),
                    TurnstileName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccessEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "People",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Cpf = table.Column<string>(type: "character(11)", fixedLength: true, maxLength: 11, nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    PhotoUpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConsentAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    LastVisitAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_People", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Turnstiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Turnstiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PersonPhotos",
                columns: table => new
                {
                    PersonId = table.Column<Guid>(type: "uuid", nullable: false),
                    Bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonPhotos", x => x.PersonId);
                    table.ForeignKey(
                        name: "FK_PersonPhotos_People_PersonId",
                        column: x => x.PersonId,
                        principalTable: "People",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccessRequests_PersonId",
                table: "AccessRequests",
                column: "PersonId");

            migrationBuilder.CreateIndex(
                name: "IX_AccessEvents_AccessRequestId",
                table: "AccessEvents",
                column: "AccessRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_AccessEvents_PersonId_OccurredAtUtc",
                table: "AccessEvents",
                columns: new[] { "PersonId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_People_Cpf",
                table: "People",
                column: "Cpf",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_People_Name",
                table: "People",
                column: "Name");

            migrationBuilder.AddForeignKey(
                name: "FK_AccessRequests_People_PersonId",
                table: "AccessRequests",
                column: "PersonId",
                principalTable: "People",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AccessRequests_People_PersonId",
                table: "AccessRequests");

            migrationBuilder.DropTable(
                name: "AccessEvents");

            migrationBuilder.DropTable(
                name: "PersonPhotos");

            migrationBuilder.DropTable(
                name: "Turnstiles");

            migrationBuilder.DropTable(
                name: "People");

            migrationBuilder.DropIndex(
                name: "IX_AccessRequests_PersonId",
                table: "AccessRequests");

            migrationBuilder.DropColumn(
                name: "Rule",
                table: "Offices");

            migrationBuilder.DropColumn(
                name: "ExitReleasedByName",
                table: "AccessRequests");

            migrationBuilder.DropColumn(
                name: "PersonId",
                table: "AccessRequests");

            migrationBuilder.DropColumn(
                name: "Rule",
                table: "AccessRequests");

            migrationBuilder.DropColumn(
                name: "ExitedAtUtc",
                table: "AccessRequests");

            migrationBuilder.DropColumn(
                name: "ExitReleasedAtUtc",
                table: "AccessRequests");

            migrationBuilder.AddColumn<DateTime>(
                name: "PhotoPurgedAtUtc",
                table: "AccessRequests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ConsentAtUtc",
                table: "AccessRequests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "Photo",
                table: "AccessRequests",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoContentType",
                table: "AccessRequests",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }
    }
}
