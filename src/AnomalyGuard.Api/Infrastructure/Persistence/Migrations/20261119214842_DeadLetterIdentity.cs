using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnomalyGuard.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeadLetterIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_dead_letters_topic_event_id",
                table: "dead_letters");

            migrationBuilder.AlterColumn<string>(
                name: "topic",
                table: "dead_letters",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AlterColumn<string>(
                name: "event_id",
                table: "dead_letters",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AddColumn<string>(
                name: "key",
                table: "dead_letters",
                type: "character(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "source",
                table: "dead_letters",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Rows recorded before: the source was not kept, but the CloudEvent is in the body (a row got a
            // topic other than "(unreadable)" only when its body parsed as one). Their keys are computed
            // exactly as DeadLetter.Key does, so a later copy of one of them is still recognised.
            migrationBuilder.Sql("""
                UPDATE dead_letters
                SET source = CASE WHEN jsonb_typeof(body::jsonb -> 'source') = 'string' THEN body::jsonb ->> 'source' ELSE '' END
                WHERE topic <> '(unreadable)';

                UPDATE dead_letters
                SET key = CASE
                    WHEN topic <> '' AND source <> '' AND event_id <> '' THEN encode(sha256(convert_to(
                        'event:' || octet_length(topic) || ':' || topic || octet_length(source) || ':' || source
                        || octet_length(event_id) || ':' || event_id, 'UTF8')), 'hex')
                    ELSE encode(sha256(convert_to('body:' || body, 'UTF8')), 'hex')
                END;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_dead_letters_key",
                table: "dead_letters",
                column: "key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Fails rather than truncating or merging: an id or topic longer than 200 characters, or two
            // events with the same topic and id from different sources, cannot go back to the old schema.
            migrationBuilder.DropIndex(
                name: "ix_dead_letters_key",
                table: "dead_letters");

            migrationBuilder.DropColumn(
                name: "key",
                table: "dead_letters");

            migrationBuilder.DropColumn(
                name: "source",
                table: "dead_letters");

            migrationBuilder.AlterColumn<string>(
                name: "topic",
                table: "dead_letters",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "event_id",
                table: "dead_letters",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.CreateIndex(
                name: "ix_dead_letters_topic_event_id",
                table: "dead_letters",
                columns: new[] { "topic", "event_id" },
                unique: true);
        }
    }
}
