using MailInsights.Api.Runs;
using MailInsights.Data.Backup;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Backups;

public static class BackupEndpoints
{
    public static IEndpointRouteBuilder MapBackupEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/backups").WithTags("Backups");

        group.MapPost("/", CreateAsync)
            .WithSummary("Back up now: a verified, dated copy of the database in the backup folder. Includes the Data Protection keys; mailbox connections (refresh tokens) are removed. 409 while a run or another backup is active; 503 when the backup folder is not writable. Old backups beyond the retention days are deleted afterwards.");
        group.MapGet("/", (BackupService backups) => TypedResults.Ok(backups.List()))
            .WithSummary("Backups in the folder, newest first, with the folder, retention days and the last error.");
        return app;
    }

    private static async Task<Results<Created<BackupCreatedDto>, ProblemHttpResult>> CreateAsync(BackupService backups, CancellationToken ct)
    {
        try
        {
            var outcome = await backups.CreateManualAsync(ct).ConfigureAwait(false);
            return outcome.Start.Status switch
            {
                BackupStartStatus.Started => TypedResults.Created("/api/backups", outcome.Created),
                BackupStartStatus.RunActive => TypedResults.Problem(
                    "A run is in progress; back up when it finishes.",
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Run in progress"),
                _ => TypedResults.Problem("A backup is already in progress.", statusCode: StatusCodes.Status409Conflict, title: "Backup in progress"),
            };
        }
        catch (BackupException ex) when (ex.DestinationUnavailable)
        {
            return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable, title: "Backup folder not available");
        }
        catch (BackupException ex)
        {
            return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status500InternalServerError, title: "Backup failed");
        }
    }
}
