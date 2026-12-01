using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ACI.Infrastructure.Migrations
{
    /// <summary>
    /// The welcome email in a version per language (OnboardingEmailVersions), where each
    /// workspace had one email (OnboardingSettings.EmailSubject and EmailHtml).
    /// </summary>
    public partial class AddWelcomeEmailLanguages : Migration
    {
        /// <summary>
        /// Each workspace's one welcome email becomes the version in its default language, the
        /// one a handoff in any language without its own takes: every handoff gets the email it
        /// got before until a second language is written. Copied, not moved: OnboardingSettings
        /// keeps its two columns for the release before this one, and the app keeps them a copy
        /// of the default language's version. A workspace that already has a version is left
        /// alone, so a second run adds nothing.
        /// </summary>
        public const string CopyTheWelcomeEmailSql = @"
INSERT INTO [OnboardingEmailVersions] ([Id], [OnboardingSettingsId], [Language], [Subject], [Html])
SELECT NEWID(), s.[Id],
       CASE WHEN LOWER(LTRIM(RTRIM(s.[DefaultLanguage]))) = N'en' THEN N'en' ELSE N'fr' END,
       NULLIF(LTRIM(RTRIM(s.[EmailSubject])), N''),
       CASE WHEN LTRIM(RTRIM(s.[EmailHtml])) = N'' THEN NULL ELSE s.[EmailHtml] END
FROM [OnboardingSettings] s
WHERE (NULLIF(LTRIM(RTRIM(s.[EmailSubject])), N'') IS NOT NULL OR LTRIM(RTRIM(s.[EmailHtml])) <> N'')
  AND NOT EXISTS (SELECT 1 FROM [OnboardingEmailVersions] v WHERE v.[OnboardingSettingsId] = s.[Id]);";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OnboardingEmailVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OnboardingSettingsId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Language = table.Column<string>(type: "nvarchar(5)", maxLength: 5, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Html = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OnboardingEmailVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OnboardingEmailVersions_OnboardingSettings_OnboardingSettingsId",
                        column: x => x.OnboardingSettingsId,
                        principalTable: "OnboardingSettings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_OnboardingEmailVersions_Settings_Language",
                table: "OnboardingEmailVersions",
                columns: new[] { "OnboardingSettingsId", "Language" },
                unique: true);

            migrationBuilder.Sql(CopyTheWelcomeEmailSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // OnboardingSettings.EmailSubject and EmailHtml hold the default language's version
            // still: the release before reads that, as it read its one email.
            migrationBuilder.DropTable(
                name: "OnboardingEmailVersions");
        }
    }
}
