using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using global::HatingKapatid.Data;
using global::HatingKapatid.Models;

namespace HatingKapatid.Services;

// SQL Server adapter for the existing business rules and JSON API.
// The parameterless constructor is retained ONLY for isolated NUnit tests.
public sealed partial class HatingKapatid
{
    private readonly ApplicationDbContext? _db;
    private readonly PasswordHasher<Account> _dbHasher = new();

    public HatingKapatid() { }

    public HatingKapatid(ApplicationDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    // Serializes mutations across application processes, not only threads in
    // one process. The database transaction also covers the reporting tables.
    private T DatabaseWrite<T>(Func<ApplicationDbContext, T> operation)
    {
        var db = _db!;
        db.ChangeTracker.Clear();
        using var transaction = db.Database.BeginTransaction();
        try
        {
            db.Database.ExecuteSqlRaw("""
                DECLARE @lockResult int;
                EXEC @lockResult = sp_getapplock
                    @Resource = N'HatingKapatid.StateWrite',
                    @LockMode = N'Exclusive',
                    @LockOwner = N'Transaction',
                    @LockTimeout = 15000;
                IF @lockResult < 0
                    THROW 51000, 'Unable to acquire the Hating Kapatid write lock.', 1;
                """);
            T result = operation(db);
            db.SaveChanges();
            transaction.Commit();
            return result;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private Account? FindDatabaseAccount(string email, bool track)
    {
        string normalized = email.Trim().ToLowerInvariant();
        IQueryable<Account> accounts = track ? _db!.Accounts : _db!.Accounts.AsNoTracking();
        return accounts.FirstOrDefault(a => a.Email.ToLower() == normalized);
    }

    private bool RegisterDatabaseAccount(
        string name, string nickname, string email, string password, out string error)
    {
        try
        {
            var outcome = DatabaseWrite(db =>
            {
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(nickname))
                    return (Succeeded: false, Error: "Full name and nickname are required.");

                var normalizedEmail = email.Trim().ToLowerInvariant();
                if (db.Accounts.Any(a => a.Email.ToLower() == normalizedEmail))
                    return (Succeeded: false, Error: "An account with this email already exists.");

                if (db.Accounts.Select(a => a.Nickname).AsEnumerable().Any(n => SameLabel(n, nickname)))
                    return (Succeeded: false, Error: "That nickname is already taken.");

                var account = new Account
                {
                    Name = name,
                    Nickname = nickname,
                    Email = normalizedEmail,
                    SessionVersion = Guid.NewGuid().ToString("N")
                };
                account.PasswordHash = _dbHasher.HashPassword(account, password);
                db.Accounts.Add(account);
                return (Succeeded: true, Error: string.Empty);
            });

            error = outcome.Error;
            return outcome.Succeeded;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            error = "An account with this email or nickname already exists.";
            return false;
        }
    }

    private AccountProfile? AuthenticateDatabaseAccount(string email, string password)
    {
        var account = FindDatabaseAccount(email, track: false);
        if (account is null) return null;
        var verification = _dbHasher.VerifyHashedPassword(account, account.PasswordHash, password);
        return verification == PasswordVerificationResult.Failed
            ? null
            : new AccountProfile(account.Name, account.Nickname, account.Email);
    }

    private string? CreateDatabaseReset(string email)
    {
        return DatabaseWrite<string?>(db =>
        {
            var account = FindDatabaseAccount(email, track: true);
            if (account is null) return null;

            var now = DateTime.UtcNow;
            var lastHour = now.AddHours(-1);
            var cooldown = now.AddSeconds(-30);
            var recentRequests = db.PasswordResets
                .Where(r => r.AccountId == account.Id && r.CreatedAt >= lastHour)
                .ToList();
            if (recentRequests.Count >= 10 || recentRequests.Any(r => r.CreatedAt > cooldown))
                return null;

            // Only the newest code can be used. The plaintext code is returned
            // to the email sender but is never written to SQL Server.
            foreach (var old in db.PasswordResets.Where(r => r.AccountId == account.Id && !r.IsUsed))
                old.IsUsed = true;

            string code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(CultureInfo.InvariantCulture);
            db.PasswordResets.Add(new PasswordReset
            {
                AccountId = account.Id,
                CodeHash = _dbHasher.HashPassword(account, code),
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(15),
                FailedAttempts = 0,
                IsUsed = false
            });
            return code;
        });
    }

    private bool ResetDatabasePassword(string email, string code, string password)
    {
        return DatabaseWrite(db =>
        {
            var account = FindDatabaseAccount(email, track: true);
            if (account is null) return false;
            var reset = db.PasswordResets.Where(r => r.AccountId == account.Id && !r.IsUsed)
                .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefault();
            if (reset is null) return false;

            if (reset.ExpiresAt <= DateTime.UtcNow || reset.FailedAttempts >= 5)
            {
                reset.IsUsed = true;
                return false;
            }

            if (_dbHasher.VerifyHashedPassword(account, reset.CodeHash, code) == PasswordVerificationResult.Failed)
            {
                reset.FailedAttempts++;
                if (reset.FailedAttempts >= 5) reset.IsUsed = true;
                return false;
            }

            reset.IsUsed = true;
            account.PasswordHash = _dbHasher.HashPassword(account, password);
            account.SessionVersion = Guid.NewGuid().ToString("N");
            return true;
        });
    }

    private static JsonObject ParseRoom(Dorm dorm)
    {
        if (string.IsNullOrWhiteSpace(dorm.ExternalId) ||
            JsonNode.Parse(dorm.StateJson) is not JsonObject room ||
            GetString(room, "id") != dorm.ExternalId)
        {
            throw new RoomPayloadException("Existing dorm data has no compatible room document. Contact the administrator before changing it.");
        }

        return room;
    }

    private JsonArray GetDatabaseRooms(string email)
    {
        var db = _db!;
        string normalized = email.Trim().ToLowerInvariant();
        // Enforce membership using SQL, then cross-check the persisted room document.
        var records = db.Dorms.AsNoTracking()
            .Where(d => db.DormMembers.Any(m => m.DormId == d.Id &&
                db.Accounts.Any(a => a.Id == m.AccountId && a.Email.ToLower() == normalized)))
            .ToList();
        var result = new JsonArray();
        foreach (var record in records)
        {
            var room = ParseRoom(record);
            if (FindMember(room, normalized) != null) result.Add(room);
        }
        return result;
    }

    private OperationResult MutateDatabaseRooms(Func<HatingKapatid, OperationResult> mutation)
    {
        try
        {
            return DatabaseWrite(db =>
            {
                // Rehydrate the rules engine within the transaction. There is
                // no application-lifetime cache and no in-memory fallback.
                var engine = new HatingKapatid();
                var accounts = db.Accounts.ToList();
                var accountByEmail = accounts.ToDictionary(a => a.Email, StringComparer.OrdinalIgnoreCase);
                foreach (var a in accounts)
                {
                    engine._accounts.Add(a.Email, new AccountRecord(a.Name, a.Nickname, a.Email)
                    {
                        PasswordHash = a.PasswordHash,
                        SessionVersion = a.SessionVersion
                    });
                }

                var stored = db.Dorms.ToList();
                var recordsById = new Dictionary<string, Dorm>(StringComparer.Ordinal);
                foreach (var d in stored)
                {
                    var room = ParseRoom(d);
                    engine._rooms.Add(room);
                    recordsById.Add(d.ExternalId!, d);
                    var deletedIds = JsonSerializer.Deserialize<long[]>(d.DeletedChoreIdsJson) ?? Array.Empty<long>();
                    foreach (var id in deletedIds) engine._deletedChores.Add((d.ExternalId!, id));
                }

                var result = mutation(engine);
                if (!result.Succeeded) return result;

                // Member profile edits also update the normalized account row.
                foreach (var record in accounts)
                {
                    var updated = engine._accounts[record.Email];
                    record.Name = updated.Name;
                    record.Nickname = updated.Nickname;
                }

                var remaining = engine._rooms.OfType<JsonObject>()
                    .Select(r => GetString(r, "id")!).ToHashSet(StringComparer.Ordinal);

                // Remove only rooms explicitly removed by the existing leave rule.
                foreach (var d in stored.Where(d => !remaining.Contains(d.ExternalId!)))
                {
                    ClearRoomProjection(db, d.Id);
                    db.Dorms.Remove(d);
                }
                db.SaveChanges();

                foreach (var room in engine._rooms.OfType<JsonObject>())
                {
                    var externalId = GetString(room, "id")!;
                    string snapshot = room.ToJsonString();
                    string deletedJson = JsonSerializer.Serialize(engine._deletedChores
                        .Where(x => x.RoomId == externalId).Select(x => x.ChoreId).OrderBy(x => x).ToArray());

                    if (recordsById.TryGetValue(externalId, out var old) &&
                        old.StateJson == snapshot && old.DeletedChoreIdsJson == deletedJson)
                        continue; // Do not rewrite unrelated, unchanged rooms.

                    var members = GetArray(room, "roommates").OfType<JsonObject>().ToList();
                    var admin = members.FirstOrDefault(m => GetString(m, "role") == "Room Admin");
                    if (admin is null || !accountByEmail.TryGetValue(GetString(admin, "email") ?? "", out var adminAccount))
                        throw new RoomPayloadException("The dorm administrator is missing.");

                    var record = old ?? new Dorm { ExternalId = externalId };
                    record.Name = GetString(room, "hall") ?? "";
                    record.Unit = GetString(room, "room") ?? "";
                    record.InviteCode = GetString(room, "code") ?? "";
                    record.AdminId = adminAccount.Id;
                    record.CycleOffset = ReadInt(room, "cycleOffset");
                    record.StateJson = snapshot;
                    record.DeletedChoreIdsJson = deletedJson;

                    if (old is null) db.Dorms.Add(record);
                    else ClearRoomProjection(db, record.Id);
                    db.SaveChanges(); // Obtain the dorm's SQL identity.

                    WriteRoomProjection(db, record, room, members, accountByEmail);
                }

                return result;
            });
        }
        catch (RoomPayloadException ex)
        {
            return OperationResult.Fail(ex.Message);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return OperationResult.Fail("This value is already in use. Refresh the dorm and try again.");
        }
    }

    // The room JSON is the authoritative API representation (including
    // flexible metadata). These relational rows are its reporting projection.
    // Rebuild only a changed room, in foreign-key order, inside the transaction.
    private static void ClearRoomProjection(ApplicationDbContext db, int dormId)
    {
        // VerificationImages cascade when Verifications are deleted.
        db.Verifications.Where(v => v.Chore.DormId == dormId).ExecuteDelete();
        db.Notifications.Where(n => n.DormId == dormId).ExecuteDelete();
        db.Chores.Where(c => c.DormId == dormId).ExecuteDelete();
        db.DormMembers.Where(m => m.DormId == dormId).ExecuteDelete();
    }

    private static void WriteRoomProjection(
        ApplicationDbContext db, Dorm dorm, JsonObject room,
        List<JsonObject> members, Dictionary<string, Account> accounts)
    {
        var memberRows = new List<DormMember>();
        var usedBedNumbers = new HashSet<int>();
        // Preserve actual labels, including non-numeric beds. A negative
        // internal number prevents collisions for custom/ambiguous labels.
        int customBedNumber = -1;

        foreach (var member in members)
        {
            string email = GetString(member, "email") ?? "";
            if (!accounts.TryGetValue(email, out var account))
                throw new RoomPayloadException("A dormmate account could not be found.");

            string bed = GetString(member, "bed") ?? "";
            var match = Regex.Match(bed, @"^Bed\s+(\d+)$", RegexOptions.IgnoreCase);
            int number;
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out number) ||
                number <= 0 || !usedBedNumbers.Add(number))
            {
                number = customBedNumber--;
                usedBedNumbers.Add(number);
            }

            var row = new DormMember
            {
                DormId = dorm.Id,
                AccountId = account.Id,
                Name = account.Name,
                Nickname = account.Nickname,
                BedNumber = number,
                BedLabel = bed,
                IsAdmin = GetString(member, "role") == "Room Admin",
                Assigned = ReadInt(member, "assigned"),
                Completed = ReadInt(member, "completed")
            };
            memberRows.Add(row);
            db.DormMembers.Add(row);
        }
        db.SaveChanges();

        var choresById = new Dictionary<long, Chore>();
        int index = 0;
        foreach (var item in GetArray(room, "chores").OfType<JsonObject>())
        {
            if (GetLong(item, "id") is not long clientId)
                throw new RoomPayloadException("Invalid chore identifier.");

            int assignmentIndex = item["assignedIndex"] is null ? index : ReadInt(item, "assignedIndex");
            int? assignedMemberId = memberRows.Count == 0 ? null :
                memberRows[(int)(((long)assignmentIndex + dorm.CycleOffset) % memberRows.Count + memberRows.Count) % memberRows.Count].Id;
            string area = GetString(item, "area") ?? "";
            var row = new Chore
            {
                DormId = dorm.Id,
                AssignedMemberId = assignedMemberId,
                Title = GetString(item, "title") ?? "",
                Description = GetString(item, "description") ?? area,
                Area = area,
                Frequency = GetString(item, "freq") ?? "",
                Deadline = ReadDate(item, "deadlineIso") ?? DateTime.UnixEpoch,
                Status = GetString(item, "status") ?? "Assigned",
                AssignmentIndex = assignmentIndex,
                ClientId = clientId,
                CompletedAt = ReadDate(item, "completedAt")
            };
            if (!choresById.TryAdd(clientId, row))
                throw new RoomPayloadException("A chore identifier is duplicated.");
            db.Chores.Add(row);
            index++;
        }
        db.SaveChanges();

        foreach (var item in GetArray(room, "verificationQueue").OfType<JsonObject>())
        {
            if (GetLong(item, "choreId") is not long choreId || !choresById.TryGetValue(choreId, out var chore))
                throw new RoomPayloadException("A verification must reference an existing chore.");
            if (GetLong(item, "id") is not long verificationId)
                throw new RoomPayloadException("Invalid verification identifier.");

            string submitterBed = GetString(item, "submitterBed") ?? "";
            var submitter = memberRows.FirstOrDefault(m => string.Equals(m.BedLabel, submitterBed, StringComparison.OrdinalIgnoreCase));
            var verification = new Verification
            {
                ChoreId = chore.Id,
                ClientId = verificationId,
                // A pending submission can remain when its submitter leaves.
                SubmittedById = submitter?.Id,
                SubmittedByLabel = GetString(item, "submitter") ?? "",
                SubmittedAt = DateFromTimestamp(verificationId),
                Status = "Pending",
                Remarks = GetString(item, "note") ?? "",
                ApprovalsJson = (item["approvals"] as JsonArray)?.ToJsonString() ?? "[]",
                RejectionsJson = (item["rejections"] as JsonArray)?.ToJsonString() ?? "[]"
            };
            db.Verifications.Add(verification);

            // Store the actual image bytes in the existing image table.
            var images = item["images"] as JsonArray ?? new JsonArray();
            if (images.Count > 5) throw new RoomPayloadException("A maximum of five photos is allowed per verification.");
            for (int i = 0; i < images.Count; i++)
            {
                if (images[i] is not JsonValue value || !value.TryGetValue<string>(out var source))
                    throw new RoomPayloadException("Invalid photo evidence.");
                var photo = DecodeEvidence(source);
                db.VerificationImages.Add(new VerificationImage
                {
                    Verification = verification,
                    FileName = $"evidence-{i + 1}.{photo.Extension}",
                    ContentType = photo.ContentType,
                    ImageData = photo.Data
                });
            }
        }

        foreach (var item in GetArray(room, "notifications").OfType<JsonObject>())
        {
            var unread = item["unreadBy"] as JsonArray;
            foreach (var member in memberRows)
            {
                var account = accounts.Values.First(a => a.Id == member.AccountId);
                bool isUnread = unread is not null
                    ? unread.Any(n => string.Equals(n?.ToString(), account.Email, StringComparison.OrdinalIgnoreCase))
                    : item["unread"]?.ToString() == "true";
                db.Notifications.Add(new Notification
                {
                    DormId = dorm.Id,
                    AccountId = member.AccountId,
                    Message = GetString(item, "text") ?? "",
                    Type = item["verificationId"] is null ? "Dorm" : "Verification",
                    IsRead = !isUnread,
                    CreatedAt = ReadEventDate(item)
                });
            }
        }
        db.SaveChanges();
    }

    private static int ReadInt(JsonObject value, string key)
    {
        if (value[key] is JsonValue v)
        {
            if (v.TryGetValue<int>(out int i)) return i;
            if (v.TryGetValue<long>(out long l) && l >= int.MinValue && l <= int.MaxValue) return (int)l;
        }
        return 0;
    }

    private static DateTime? ReadDate(JsonObject value, string key)
        => DateTimeOffset.TryParse(GetString(value, key), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date.UtcDateTime : null;

    private static DateTime DateFromTimestamp(long timestamp)
        => timestamp >= 0 && timestamp <= 253402300799999L
            ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp).UtcDateTime : DateTime.UnixEpoch;

    private static DateTime ReadEventDate(JsonObject item)
        => double.TryParse(item["id"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var id)
            && double.IsFinite(id) && id >= 0 && id <= 253402300799999d
            ? DateFromTimestamp((long)id) : DateTime.UnixEpoch;

    private static (byte[] Data, string ContentType, string Extension) DecodeEvidence(string source)
    {
        int separator = source.IndexOf(',');
        if (separator < 0 || source.Length > 2_800_000)
            throw new RoomPayloadException("Invalid or oversized photo evidence.");
        string header = source[..separator];
        var media = header switch
        {
            "data:image/jpeg;base64" => ("image/jpeg", "jpg"),
            "data:image/png;base64" => ("image/png", "png"),
            "data:image/webp;base64" => ("image/webp", "webp"),
            _ => throw new RoomPayloadException("Only JPG, PNG, and WebP evidence is supported.")
        };
        try
        {
            var bytes = Convert.FromBase64String(source[(separator + 1)..]);
            if (bytes.Length == 0 || bytes.Length > 2 * 1024 * 1024)
                throw new RoomPayloadException("Each photo must be no larger than 2 MB.");
            return (bytes, media.Item1, media.Item2);
        }
        catch (FormatException)
        {
            throw new RoomPayloadException("Invalid photo evidence.");
        }
    }

    private static bool MembershipMatches(JsonArray saved, JsonArray submitted)
    {
        // The only mutable counters are derived by the server below. Remain
        // strict about identities, order, names, nicknames, beds and roles.
        var left = (JsonArray)saved.DeepClone();
        var right = (JsonArray)submitted.DeepClone();
        foreach (var m in left.OfType<JsonObject>()) { m.Remove("assigned"); m.Remove("completed"); }
        foreach (var m in right.OfType<JsonObject>()) { m.Remove("assigned"); m.Remove("completed"); }
        return JsonNode.DeepEquals(left, right);
    }

    private static void ApplyCompletionCounters(JsonObject previous, JsonObject updated)
    {
        // Count each transition from a saved pending submission to completed
        // once. Do not accept arbitrary statistics from a client snapshot.
        foreach (var old in GetArray(previous, "chores").OfType<JsonObject>())
        {
            if (GetString(old, "status") != "Pending Verification") continue;
            long? id = GetLong(old, "id");
            if (!id.HasValue) continue;
            var completed = GetArray(updated, "chores").OfType<JsonObject>()
                .Any(c => GetLong(c, "id") == id && GetString(c, "status") == "Completed");
            if (!completed) continue;
            var proof = GetArray(previous, "verificationQueue").OfType<JsonObject>()
                .FirstOrDefault(v => GetLong(v, "choreId") == id);
            if (proof is null) continue;
            string? bed = GetString(proof, "submitterBed");
            var member = GetArray(updated, "roommates").OfType<JsonObject>()
                .FirstOrDefault(m => string.Equals(GetString(m, "bed"), bed, StringComparison.OrdinalIgnoreCase));
            if (member is null) continue;
            member["assigned"] = ReadInt(member, "assigned") + 1;
            member["completed"] = ReadInt(member, "completed") + 1;
        }
    }

    private sealed class RoomPayloadException(string message) : Exception(message) { }
}
