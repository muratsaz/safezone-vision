using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafeZoneVision.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddViolationEventModelScoreSubjectConsistency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_ViolationEvents_ModelScore_SubjectConsistency",
                table: "ViolationEvents",
                sql: "(([ModelScore] IS NULL AND [ModelScoreSubject] IS NULL) OR ([ModelScore] IS NOT NULL AND [ModelScoreSubject] IS NOT NULL AND LEN(LTRIM(RTRIM([ModelScoreSubject]))) > 0))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ViolationEvents_ModelScore_SubjectConsistency",
                table: "ViolationEvents");
        }
    }
}
