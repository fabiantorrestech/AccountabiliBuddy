using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Ports;
using AccountabiliBuddy.Core.Storage;

namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>
/// Session records as an app before #51 (ADR 95) left them: a plain end kept its open tasks in the record (Unfinished), where the
/// past-task actions (delete, restore, settle records) still find them on an upgraded PC for the 90 days records are kept. Since #51 a
/// real session's end sends its open tasks back to the task list, so checks that need such a record write it the way the older app did:
/// the sealed <c>session.taskHistory</c> document, before <c>SessionTasksService.LoadBlocking</c> reads it. Temp databases only.
/// </summary>
internal static class PreReturnHistory
{
    // SessionTasksService's own key and sealing: JSON (web defaults) sealed by the protector, as base64, one item per record.
    private const string HistoryKey = "session.taskHistory";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void SeedBlocking(SqliteJsonDocumentStore docs, IDataProtector protector, IReadOnlyList<SessionChecklist> records)
    {
        List<StoredRecord> stored = records
            .Select(record => new StoredRecord(Convert.ToBase64String(protector.Protect(JsonSerializer.Serialize(record, JsonOptions)))))
            .ToList();
        Task.Run(() => docs.SaveAsync(HistoryKey, stored)).GetAwaiter().GetResult();
    }

    private sealed record StoredRecord(string Data);
}
