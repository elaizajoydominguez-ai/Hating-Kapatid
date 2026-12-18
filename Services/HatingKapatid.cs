using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;

namespace HatingKapatid.Services;

public sealed partial class HatingKapatid
{
    private readonly object _gate = new();

    private readonly Dictionary<string, AccountRecord> _accounts =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly PasswordHasher<AccountRecord> _passwordHasher = new();

    private JsonArray _rooms = new();

    private readonly HashSet<(string RoomId, long ChoreId)> _deletedChores = new();

    private readonly Dictionary<string, (string Code, DateTimeOffset Expires, int Attempts)> _resets =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, (DateTimeOffset WindowStart, DateTimeOffset LastSent, int Count)> _resetRequests =
        new(StringComparer.OrdinalIgnoreCase);

    public string? CreateReset(string email)
    {
        if (_db is not null) return CreateDatabaseReset(email);

        lock (_gate)
        {
            if (!_accounts.ContainsKey(email))
                return null;

            var now = DateTimeOffset.UtcNow;

            if (!_resetRequests.TryGetValue(email, out var requests) ||
                now - requests.WindowStart >= TimeSpan.FromHours(1))
            {
                requests = (now, DateTimeOffset.MinValue, 0);
            }

            if (requests.Count >= 10 ||
                now - requests.LastSent < TimeSpan.FromSeconds(30))
                return null;

            _resetRequests[email] =
                (requests.WindowStart, now, requests.Count + 1);

            var code = RandomNumberGenerator
                .GetInt32(100000, 1000000).ToString();

            _resets[email] = (code, now.AddMinutes(15), 0);

            return code;
        }
    }

    public bool ResetPassword(string email, string code, string password)
    {
        if (_db is not null) return ResetDatabasePassword(email, code, password);

        lock (_gate)
        {
            if (!_resets.TryGetValue(email, out var reset) ||
                !_accounts.TryGetValue(email, out var account))
                return false;

            if (reset.Expires <= DateTimeOffset.UtcNow)
            {
                _resets.Remove(email);
                return false;
            }

            if (reset.Code != code)
            {
                reset.Attempts++;

                if (reset.Attempts >= 5)
                    _resets.Remove(email);
                else
                    _resets[email] = reset;

                return false;
            }

            _resets.Remove(email);

            account.PasswordHash =
                _passwordHasher.HashPassword(account, password);

            account.SessionVersion = Guid.NewGuid().ToString("N");

            return true;
        }
    }

    public bool Register(
        string name,
        string nickname,
        string email,
        string password,
        out string error)
    {
        if (_db is not null) return RegisterDatabaseAccount(name, nickname, email, password, out error);

        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(nickname))
            {
                error = "Full name and nickname are required.";
                return false;
            }

            if (_accounts.ContainsKey(email))
            {
                error = "An account with this email already exists.";
                return false;
            }

            if (_accounts.Values.Any(account =>
                SameLabel(account.Nickname, nickname)))
            {
                error = "That nickname is already taken.";
                return false;
            }

            var account = new AccountRecord(name, nickname, email);

            account.PasswordHash =
                _passwordHasher.HashPassword(account, password);

            _accounts.Add(email, account);

            error = string.Empty;

            return true;
        }
    }

    public AccountProfile? Authenticate(string email, string password)
    {
        if (_db is not null) return AuthenticateDatabaseAccount(email, password);

        lock (_gate)
        {
            if (!_accounts.TryGetValue(email, out var account))
                return null;

            var verification = _passwordHasher.VerifyHashedPassword(
                account, account.PasswordHash, password);

            return verification == PasswordVerificationResult.Failed
                ? null
                : new AccountProfile(
                    account.Name,
                    account.Nickname,
                    account.Email);
        }
    }

    public string? GetSessionVersion(string email)
    {
        if (_db is not null) return FindDatabaseAccount(email, track: false)?.SessionVersion;

        lock (_gate)
        {
            return GetAccountUnsafe(email)?.SessionVersion;
        }
    }

    public AccountProfile? GetAccount(string email)
    {
        if (_db is not null)
        {
            var a = FindDatabaseAccount(email, track: false);
            return a is null ? null : new AccountProfile(a.Name, a.Nickname, a.Email);
        }

        lock (_gate)
        {
            return _accounts.TryGetValue(email, out var account)
                ? new AccountProfile(
                    account.Name,
                    account.Nickname,
                    account.Email)
                : null;
        }
    }

    public JsonArray GetRoomsFor(string email)
    {
        if (_db is not null) return GetDatabaseRooms(email);

        lock (_gate)
        {
            var result = new JsonArray();

            foreach (var room in _rooms.OfType<JsonObject>()
                .Where(room => FindMember(room, email) != null))
            {
                result.Add(room.DeepClone());
            }

            return result;
        }
    }

    public OperationResult CreateRoom(
        string email,
        string hall,
        string roomName)
    {
        if (_db is not null) return MutateDatabaseRooms(s => s.CreateRoom(email, hall, roomName));

        lock (_gate)
        {
            var account = GetAccountUnsafe(email);

            if (account == null)
                return OperationResult.Fail("Account not found.");

            if (FindRoomForUser(email) != null)
            {
                return OperationResult.Fail(
                    "Leave your current dorm before creating another one.");
            }

            hall = NormalizeLabel(hall);
            roomName = NormalizeLabel(roomName);

            if (hall.Length == 0 || roomName.Length == 0)
            {
                return OperationResult.Fail(
                    "Dormitory/unit name and dorm number are required.");
            }

            if (_rooms.OfType<JsonObject>().Any(r =>
                SameLabel(GetString(r, "hall"), hall) &&
                SameLabel(GetString(r, "room"), roomName)))
            {
                return OperationResult.Fail(
                    "This dormitory/unit and dorm number already exist. Join with the dorm code instead.");
            }

            var code = CreateUniqueCode();

            var room = new JsonObject
            {
                ["id"] = $"dorm_{Guid.NewGuid():N}",
                ["code"] = code,
                ["hall"] = hall.Trim(),
                ["room"] = roomName.Trim(),
                ["cycleOffset"] = 0,
                ["customAreas"] = new JsonArray(),
                ["settings"] = DefaultSettings(),
                ["roommates"] = new JsonArray(
                    CreateMember(account, "Bed 1", "Room Admin")),
                ["chores"] = new JsonArray(),
                ["verificationQueue"] = new JsonArray(),
                ["historyLogs"] = new JsonArray(),
                ["notifications"] = new JsonArray()
            };

            _rooms.Add(room);

            return OperationResult.Ok((JsonObject)room.DeepClone());
        }
    }

    public OperationResult JoinRoom(
        string email,
        string code,
        string bed)
    {
        if (_db is not null) return MutateDatabaseRooms(s => s.JoinRoom(email, code, bed));

        lock (_gate)
        {
            var account = GetAccountUnsafe(email);

            if (account == null)
                return OperationResult.Fail("Account not found.");

            if (FindRoomForUser(email) != null)
            {
                return OperationResult.Fail(
                    "You already belong to a dorm.");
            }

            var room = _rooms.OfType<JsonObject>()
                .FirstOrDefault(candidate =>
                    string.Equals(
                        GetString(candidate, "code"),
                        code,
                        StringComparison.OrdinalIgnoreCase));

            if (room == null)
                return OperationResult.Fail("Invalid dorm invite code.");

            var members = GetArray(room, "roommates");

            if (members.OfType<JsonObject>().Any(member =>
                string.Equals(
                    GetString(member, "bed"),
                    bed,
                    StringComparison.OrdinalIgnoreCase)))
            {
                return OperationResult.Fail(
                    "That bed is already occupied.");
            }

            members.Add(CreateMember(account, bed, "Dormmate"));

            NormalizeCycleOffset(room);

            AddNotification(room,
                $"{account.Name} ({bed}) joined " +
                $"{GetString(room, "hall")} · {GetString(room, "room")}.");

            return OperationResult.Ok((JsonObject)room.DeepClone());
        }
    }

    public OperationResult UpdateMember(
        string actorEmail,
        string targetEmail,
        string bed,
        string name,
        string nickname)
    {
        if (_db is not null) return MutateDatabaseRooms(s => s.UpdateMember(actorEmail, targetEmail, bed, name, nickname));

        lock (_gate)
        {
            var room = FindRoomForUser(actorEmail);

            if (room == null)
            {
                return OperationResult.Fail(
                    "You are not a member of a dorm.");
            }

            var actor = FindMember(room, actorEmail)!;

            var isAdmin = string.Equals(
                GetString(actor, "role"),
                "Room Admin",
                StringComparison.Ordinal);

            if (!isAdmin &&
                !string.Equals(actorEmail, targetEmail,
                    StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Forbidden(
                    "You may only edit your own bed assignment.");
            }

            var target = FindMember(room, targetEmail);

            if (target == null)
            {
                return OperationResult.Fail(
                    "The selected dormmate was not found.");
            }

            if (GetArray(room, "roommates").OfType<JsonObject>()
                .Any(member =>
                    !ReferenceEquals(member, target) &&
                    string.Equals(
                        GetString(member, "bed"),
                        bed,
                        StringComparison.OrdinalIgnoreCase)))
            {
                return OperationResult.Fail(
                    "That bed is already occupied.");
            }

            if (string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(nickname))
            {
                return OperationResult.Fail(
                    "Name and nickname are required.");
            }

            if (_accounts.Values.Any(a =>
                !a.Email.Equals(targetEmail,
                    StringComparison.OrdinalIgnoreCase) &&
                SameLabel(a.Nickname, nickname)))
            {
                return OperationResult.Fail(
                    "That nickname is already taken.");
            }

            var account = GetAccountUnsafe(targetEmail)!;

            var oldLabel =
                $"{GetString(target, "name")} ({GetString(target, "bed")})";

            var newLabel = $"{name} ({bed})";

            foreach (var item in GetArray(room, "verificationQueue")
                .OfType<JsonObject>())
            {
                if (GetString(item, "submitter") == oldLabel)
                {
                    item["submitter"] = newLabel;
                    item["submitterName"] = name;
                    item["submitterBed"] = bed;
                }

                foreach (var key in new[] { "approvals", "rejections" })
                {
                    var votes = GetArray(item, key);

                    for (int i = 0; i < votes.Count; i++)
                    {
                        if (votes[i]?.ToString() == oldLabel)
                            votes[i] = newLabel;
                    }
                }
            }

            account.Name = name;
            account.Nickname = nickname;

            target["name"] = name;
            target["short"] = nickname;
            target["bed"] = bed;

            AddNotification(room,
                $"{GetString(target, "name")} is now assigned to {bed}.");

            return OperationResult.Ok((JsonObject)room.DeepClone());
        }
    }

    public OperationResult LeaveRoom(string email)
    {
        if (_db is not null) return MutateDatabaseRooms(s => s.LeaveRoom(email));

        lock (_gate)
        {
            var room = FindRoomForUser(email);

            if (room == null)
            {
                return OperationResult.Fail(
                    "You are not a member of a dorm.");
            }

            var member = FindMember(room, email)!;

            var wasAdmin = string.Equals(
                GetString(member, "role"),
                "Room Admin",
                StringComparison.Ordinal);

            var members = GetArray(room, "roommates");
            var index = members.IndexOf(member);

            if (index >= 0)
                members.RemoveAt(index);

            if (wasAdmin &&
                members.OfType<JsonObject>().FirstOrDefault()
                    is JsonObject nextAdmin)
            {
                nextAdmin["role"] = "Room Admin";
            }

            if (members.Count == 0)
            {
                _deletedChores.RemoveWhere(entry =>
                    entry.RoomId == GetString(room, "id"));

                _rooms.Remove(room);

                return OperationResult.Ok();
            }

            NormalizeCycleOffset(room);

            AddNotification(room,
                $"{GetString(member, "name")} left the dorm.");

            return OperationResult.Ok();
        }
    }

    public OperationResult DeleteChore(
        string email,
        string roomId,
        long choreId)
    {
        if (_db is not null) return MutateDatabaseRooms(s => s.DeleteChore(email, roomId, choreId));

        lock (_gate)
        {
            var room = FindRoomForUser(email);

            if (room == null || GetString(room, "id") != roomId)
            {
                return OperationResult.Forbidden(
                    "Dorm not found or access denied.");
            }

            var member = FindMember(room, email)!;

            if (GetString(member, "role") != "Room Admin")
            {
                return OperationResult.Forbidden(
                    "Only dorm admins can delete chores.");
            }

            var chores = GetArray(room, "chores");

            var chore = chores.OfType<JsonObject>()
                .FirstOrDefault(c => GetLong(c, "id") == choreId);

            if (chore == null)
                return OperationResult.Fail("This chore no longer exists.");

            if (GetString(chore, "status") is
                    "Completed" or "Pending Verification" ||
                GetArray(room, "verificationQueue")
                    .OfType<JsonObject>()
                    .Any(v => GetLong(v, "choreId") == choreId))
            {
                return OperationResult.Fail(
                    "Completed or submitted chores cannot be deleted.");
            }

            // Preserve existing chore assignments.
            for (var index = 0; index < chores.Count; index++)
            {
                if (chores[index] is JsonObject existing &&
                    existing["assignedIndex"] == null)
                {
                    existing["assignedIndex"] = index;
                }
            }

            chores.Remove(chore);

            _deletedChores.Add((roomId, choreId));

            return OperationResult.Ok((JsonObject)room.DeepClone());
        }
    }

    public OperationResult SaveRooms(
        string email,
        JsonArray submittedRooms)
    {
        if (_db is not null) return MutateDatabaseRooms(s => s.SaveRooms(email, submittedRooms));

        lock (_gate)
        {
            var changedRooms =
                new List<(int Index, JsonObject Room)>();

            foreach (var submittedRoom in
                submittedRooms.OfType<JsonObject>())
            {
                var id = GetString(submittedRoom, "id");
                var roomIndex = -1;

                for (var index = 0; index < _rooms.Count; index++)
                {
                    if (_rooms[index] is JsonObject candidate &&
                        GetString(candidate, "id") == id)
                    {
                        roomIndex = index;
                        break;
                    }
                }

                if (roomIndex < 0 ||
                    _rooms[roomIndex] is not JsonObject savedRoom)
                {
                    return OperationResult.Forbidden(
                        "Dorm not found or access denied.");
                }

                var savedMember = FindMember(savedRoom, email);

                if (savedMember == null)
                {
                    return OperationResult.Forbidden(
                        "You are not a member of this dorm.");
                }

                var submittedMembers =
                    GetArray(submittedRoom, "roommates");

                if (!MembershipMatches(
                    GetArray(savedRoom, "roommates"),
                    submittedMembers))
                {
                    return OperationResult.Forbidden(
                        "Membership and bed changes must use the authorized dorm management actions.");
                }

                // Settings are fixed system policies.
                if (!JsonNode.DeepEquals(
                    savedRoom["settings"],
                    submittedRoom["settings"]))
                {
                    return OperationResult.Forbidden(
                        "Dorm notification and reminder policies are automatic.");
                }

                var savedChores = GetArray(savedRoom, "chores")
                    .OfType<JsonObject>().ToArray();

                var submittedChores = GetArray(submittedRoom, "chores")
                    .OfType<JsonObject>().ToArray();

                var submittedIds = submittedChores
                    .Select(c => GetLong(c, "id"))
                    .ToHashSet();

                if (submittedIds.Contains(null) ||
                    submittedIds.Count != submittedChores.Length)
                {
                    return OperationResult.Fail(
                        "Invalid or duplicate chore identifier.");
                }

                if (savedChores.Any(c =>
                    !submittedIds.Contains(GetLong(c, "id"))))
                {
                    return OperationResult.Fail(
                        "The chore list has changed. Refresh and try again.");
                }

                if (submittedChores.Any(c =>
                    GetLong(c, "id") is long choreId &&
                    _deletedChores.Contains((id!, choreId))))
                {
                    return OperationResult.Fail(
                        "A chore was deleted. Refresh and try again.");
                }

                // Enforce the same edit restriction as the chores screen
                // and reject a stale snapshot that would undo completion.
                var submittedById = submittedChores.ToDictionary(c => GetLong(c, "id")!.Value);
                foreach (var savedChore in savedChores)
                {
                    if (GetLong(savedChore, "id") is not long choreId ||
                        !submittedById.TryGetValue(choreId, out var submittedChore))
                        continue;
                    var oldStatus = GetString(savedChore, "status");
                    var newStatus = GetString(submittedChore, "status");
                    if (oldStatus == "Completed" && newStatus != "Completed")
                        return OperationResult.Fail("This chore is already completed. Refresh and try again.");
                    if (oldStatus is "Completed" or "Pending Verification")
                    {
                        foreach (var field in new[] { "title", "area", "assignedIndex", "deadlineIso", "freq" })
                            if (!JsonNode.DeepEquals(savedChore[field], submittedChore[field]))
                                return OperationResult.Fail("Submitted or completed chores cannot be edited.");
                    }
                }

                var updatedRoom =
                    (JsonObject)submittedRoom.DeepClone();

                updatedRoom["roommates"] =
                    GetArray(savedRoom, "roommates").DeepClone();

                ApplyCompletionCounters(savedRoom, updatedRoom);
                NormalizeCycleOffset(updatedRoom);

                updatedRoom["settings"] =
                    savedRoom["settings"]?.DeepClone();

                updatedRoom["code"] =
                    savedRoom["code"]?.DeepClone();

                updatedRoom["hall"] =
                    savedRoom["hall"]?.DeepClone();

                updatedRoom["room"] =
                    savedRoom["room"]?.DeepClone();

                changedRooms.Add((roomIndex, updatedRoom));
            }

            foreach (var (index, room) in changedRooms)
            {
                _rooms[index] = room;
            }

            return OperationResult.Ok();
        }
    }

    private static string NormalizeLabel(string? value)
    {
        return System.Text.RegularExpressions.Regex.Replace(
            (value ?? "").Trim(), @"\s+", " ");
    }

    private static bool SameLabel(string? a, string? b)
    {
        return string.Equals(
            NormalizeLabel(a),
            NormalizeLabel(b),
            StringComparison.OrdinalIgnoreCase);
    }

    private AccountRecord? GetAccountUnsafe(string email)
    {
        return _accounts.TryGetValue(email, out var account)
            ? account
            : null;
    }

    private JsonObject? FindRoomForUser(string email)
    {
        return _rooms.OfType<JsonObject>()
            .FirstOrDefault(room => FindMember(room, email) != null);
    }

    private static JsonObject? FindMember(
        JsonObject room,
        string email)
    {
        return GetArray(room, "roommates")
            .OfType<JsonObject>()
            .FirstOrDefault(member =>
                string.Equals(
                    GetString(member, "email"),
                    email,
                    StringComparison.OrdinalIgnoreCase));
    }

    private string CreateUniqueCode()
    {
        string code;

        do
        {
            code = $"HK-{RandomNumberGenerator.GetInt32(1000, 10000)}";
        }
        while (_rooms.OfType<JsonObject>().Any(room =>
            string.Equals(
                GetString(room, "code"),
                code,
                StringComparison.OrdinalIgnoreCase)));

        return code;
    }

    private static JsonObject DefaultSettings() => new()
    {
        ["notifyOnTaskSubmission"] = true,
        ["deadlineRunsUntilMajorityApproval"] = true,
        ["crossSessionSync"] = true
    };

    private static JsonObject CreateMember(
        AccountRecord account,
        string bed,
        string role) => new()
        {
            ["email"] = account.Email,
            ["name"] = account.Name,
            ["short"] = account.Nickname,
            ["bed"] = bed,
            ["role"] = role,
            ["assigned"] = 0,
            ["completed"] = 0
        };

    private static void AddNotification(
        JsonObject room,
        string message)
    {
        var members = GetArray(room, "roommates");

        var unreadBy = new JsonArray(
            members.OfType<JsonObject>()
                .Select(member => (JsonNode?)JsonValue.Create(
                    GetString(member, "email") ??
                    GetString(member, "name")))
                .ToArray());

        GetArray(room, "notifications").Insert(0, new JsonObject
        {
            ["id"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() +
                RandomNumberGenerator.GetInt32(0, 1000) / 1000.0,

            ["text"] = message,
            ["time"] = DateTime.Now.ToString("hh:mm tt"),
            ["unreadBy"] = unreadBy,
            ["verificationId"] = null,
            ["targetVerificationId"] = null,
            ["choreTitle"] = null,
            ["userVotes"] = new JsonObject(),
            ["ringOnceForOthers"] = false,
            ["actorKey"] = null
        });
    }

    private static JsonArray GetArray(
        JsonObject value,
        string name)
    {
        if (value[name] is JsonArray array)
            return array;

        var created = new JsonArray();

        value[name] = created;

        return created;
    }

    private static void NormalizeCycleOffset(JsonObject room)
    {
        var count = GetArray(room, "roommates").Count;

        long offset = 0;

        if (room["cycleOffset"] is JsonValue value)
        {
            if (!value.TryGetValue<long>(out offset) &&
                value.TryGetValue<int>(out var intOffset))
            {
                offset = intOffset;
            }
        }

        room["cycleOffset"] = count > 0
            ? ((offset % count) + count) % count
            : 0L;
    }

    private static long? GetLong(
        JsonObject value,
        string name)
    {
        if (value[name] is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<long>(out var number)) return number;
            if (jsonValue.TryGetValue<int>(out var intNumber)) return intNumber;
        }
        return null;
    }

    private static string? GetString(
        JsonObject value,
        string name)
    {
        return value[name] is JsonValue jsonValue &&
            jsonValue.TryGetValue<string>(out var text)
            ? text
            : null;
    }

    private sealed class AccountRecord(
        string name,
        string nickname,
        string email)
    {
        public string Name { get; set; } = name;

        public string Nickname { get; set; } = nickname;

        public string Email { get; } = email;

        public string SessionVersion { get; set; } =
            Guid.NewGuid().ToString("N");

        public string PasswordHash { get; set; } = string.Empty;
    }
}

public sealed record AccountProfile(
    string Name,
    string Nickname,
    string Email);

public sealed record OperationResult(
    bool Succeeded,
    bool IsForbidden,
    string? Error,
    JsonObject? Room)
{
    public static OperationResult Ok(JsonObject? room = null)
        => new(true, false, null, room);

    public static OperationResult Fail(string error)
        => new(false, false, error, null);

    public static OperationResult Forbidden(string error)
        => new(false, true, error, null);
}