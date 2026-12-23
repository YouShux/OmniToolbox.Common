using System.Text.Json.Serialization;

namespace OmniToolbox.PublicBridge;

public enum HuntSharePhase : byte
{
    Unknown          = 0,
    Alive            = 1,
    Cooldown         = 2,
    InferredCooldown = 3,
    WindowOpen       = 4,
    DueExpected      = 5
}

public static class HuntShareModels
{
    public const string REGION_CN                             = "cn";
    public const long   ALIVE_MAX_LIFETIME_SECONDS            = 86_400;
    public const long   SS_ALIVE_MAX_LIFETIME_SECONDS         = 3_600;
    public const long   SS_MINION_ALIVE_MAX_LIFETIME_SECONDS  = 600;
    public const long   DUE_GRACE_SECONDS                     = 300;

    public static class RanksFilter
    {
        public const string S_ONLY = "s";
        public const string ALL    = "a,s";
    }

    public static class MarkKind
    {
        public const string A         = "a";
        public const string S         = "s";
        public const string SS        = "ss";
        public const string SS_MINION = "ss_minion";
    }

    public static class StreamEventKind
    {
        public const string SPAWNED = "spawned";
        public const string KILLED  = "killed";
        public const string CLEARED = "cleared";
    }

    public static class ObservationKind
    {
        public const string SIGHTING            = "sighting";
        public const string DEATH               = "death";
        public const string POINT_MISS          = "point_miss";
        public const string WINDOW_SWEEP_ABSENT = "window_sweep_absent";
        public const string DUE_SWEEP_ABSENT    = "due_sweep_absent";
    }

    public sealed record ObservationItem(
        [property: JsonPropertyName("kind")]
        string Kind,
        [property: JsonPropertyName("world_id")]
        uint WorldID,
        [property: JsonPropertyName("territory_id")]
        uint TerritoryID,
        [property: JsonPropertyName("instance_id")]
        uint InstanceID,
        [property: JsonPropertyName("name_id")]
        uint NameID,
        [property: JsonPropertyName("actor_id")]
        uint? ActorID = null,
        [property: JsonPropertyName("pos_x")]
        float? PosX = null,
        [property: JsonPropertyName("pos_y")]
        float? PosY = null,
        [property: JsonPropertyName("pos_z")]
        float? PosZ = null,
        [property: JsonPropertyName("current_hp")]
        uint? CurrentHP = null,
        [property: JsonPropertyName("max_hp")]
        uint? MaxHP = null,
        [property: JsonPropertyName("nearby_players")]
        int? NearbyPlayers = null);

    public sealed record InstanceScopeItem(
        [property: JsonPropertyName("world_id")]
        uint WorldID,
        [property: JsonPropertyName("territory_id")]
        uint TerritoryID,
        [property: JsonPropertyName("instance_count")]
        uint InstanceCount);

    public sealed record ObservationBatchRequest(
        [property: JsonPropertyName("schema_version")]
        int SchemaVersion,
        [property: JsonPropertyName("region")]
        string Region,
        [property: JsonPropertyName("observed_at")]
        long ObservedAt,
        [property: JsonPropertyName("observations")]
        ObservationItem[] Observations,
        [property: JsonPropertyName("instance_scopes")]
        InstanceScopeItem[] InstanceScopes);

    public sealed record ObservationUploadResponse(
        [property: JsonPropertyName("ok")]
        bool OK,
        [property: JsonPropertyName("revision")]
        long Revision,
        [property: JsonPropertyName("recorded")]
        int Recorded,
        [property: JsonPropertyName("skipped_duplicate")]
        int SkippedDuplicate,
        [property: JsonPropertyName("skipped_stale")]
        int SkippedStale,
        [property: JsonPropertyName("skipped_noop")]
        int SkippedNoop);

    public sealed record SnapshotRecord(
        [property: JsonPropertyName("world_id")]
        uint WorldID,
        [property: JsonPropertyName("territory_id")]
        uint TerritoryID,
        [property: JsonPropertyName("instance_id")]
        uint InstanceID,
        [property: JsonPropertyName("name_id")]
        uint NameID,
        [property: JsonPropertyName("rank")]
        byte Rank,
        [property: JsonPropertyName("phase")]
        string Phase,
        [property: JsonPropertyName("actor_id")]
        uint? ActorID,
        [property: JsonPropertyName("pos_x")]
        float? PosX,
        [property: JsonPropertyName("pos_y")]
        float? PosY,
        [property: JsonPropertyName("pos_z")]
        float? PosZ,
        [property: JsonPropertyName("current_hp")]
        uint? CurrentHP,
        [property: JsonPropertyName("max_hp")]
        uint? MaxHP,
        [property: JsonPropertyName("nearby_players")]
        int NearbyPlayers,
        [property: JsonPropertyName("first_seen_at")]
        long? FirstSeenAt,
        [property: JsonPropertyName("last_seen_at")]
        long? LastSeenAt,
        [property: JsonPropertyName("killed_at")]
        long? KilledAt,
        [property: JsonPropertyName("last_dead_actor_id")]
        uint? LastDeadActorID,
        [property: JsonPropertyName("window_open_at")]
        long? WindowOpenAt,
        [property: JsonPropertyName("window_close_at")]
        long? WindowCloseAt,
        [property: JsonPropertyName("last_window_sweep_at")]
        long? LastWindowSweepAt,
        [property: JsonPropertyName("updated_at")]
        long UpdatedAt,
        [property: JsonPropertyName("mark_kind")]
        string? MarkKind = null)
    {
        [JsonIgnore]
        public bool HasPosition =>
            PosX.HasValue && PosY.HasValue && PosZ.HasValue &&
            float.IsFinite(PosX.Value) && float.IsFinite(PosY.Value) && float.IsFinite(PosZ.Value);

        [JsonIgnore]
        public Vector3 Position => HasPosition
            ? new(PosX!.Value, PosY!.Value, PosZ!.Value)
            : Vector3.Zero;
    }

    public sealed record SnapshotInstanceScope(
        [property: JsonPropertyName("world_id")]
        uint WorldID,
        [property: JsonPropertyName("territory_id")]
        uint TerritoryID,
        [property: JsonPropertyName("instance_count")]
        uint InstanceCount,
        [property: JsonPropertyName("updated_at")]
        long UpdatedAt);

    public sealed record DeletedKey(
        [property: JsonPropertyName("world_id")]
        uint WorldID,
        [property: JsonPropertyName("territory_id")]
        uint TerritoryID,
        [property: JsonPropertyName("instance_id")]
        uint InstanceID,
        [property: JsonPropertyName("name_id")]
        uint NameID,
        [property: JsonPropertyName("entity_key")]
        uint EntityKey = 0);

    public sealed record SnapshotResponse(
        [property: JsonPropertyName("schema_version")]
        int SchemaVersion,
        [property: JsonPropertyName("server_time")]
        long ServerTime,
        [property: JsonPropertyName("revision")]
        long Revision,
        [property: JsonPropertyName("unchanged")]
        bool Unchanged,
        [property: JsonPropertyName("maintenance_boot_at")]
        long? MaintenanceBootAt,
        [property: JsonPropertyName("records")]
        SnapshotRecord[] Records,
        [property: JsonPropertyName("instance_scopes")]
        SnapshotInstanceScope[] InstanceScopes,
        [property: JsonPropertyName("is_delta")]
        bool IsDelta = false,
        [property: JsonPropertyName("base_revision")]
        long? BaseRevision = null,
        [property: JsonPropertyName("removed_keys")]
        DeletedKey[]? RemovedKeys = null);

    public sealed record StreamReadyMessage(
        [property: JsonPropertyName("mode")]
        string Mode,
        [property: JsonPropertyName("revision")]
        long Revision,
        [property: JsonPropertyName("server_time")]
        long ServerTime);

    public sealed record StreamEvent(
        [property: JsonPropertyName("seq")]
        long Seq,
        [property: JsonPropertyName("revision")]
        long Revision,
        [property: JsonPropertyName("event_kind")]
        string EventKind,
        [property: JsonPropertyName("mark_kind")]
        string MarkKind,
        [property: JsonPropertyName("world_id")]
        uint WorldID,
        [property: JsonPropertyName("territory_id")]
        uint TerritoryID,
        [property: JsonPropertyName("instance_id")]
        uint InstanceID,
        [property: JsonPropertyName("name_id")]
        uint NameID,
        [property: JsonPropertyName("rank")]
        byte Rank,
        [property: JsonPropertyName("phase")]
        string Phase,
        [property: JsonPropertyName("actor_id")]
        uint? ActorID,
        [property: JsonPropertyName("pos_x")]
        float? PosX,
        [property: JsonPropertyName("pos_y")]
        float? PosY,
        [property: JsonPropertyName("pos_z")]
        float? PosZ,
        [property: JsonPropertyName("current_hp")]
        uint? CurrentHP,
        [property: JsonPropertyName("max_hp")]
        uint? MaxHP,
        [property: JsonPropertyName("nearby_players")]
        int NearbyPlayers,
        [property: JsonPropertyName("first_seen_at")]
        long? FirstSeenAt,
        [property: JsonPropertyName("last_seen_at")]
        long? LastSeenAt,
        [property: JsonPropertyName("killed_at")]
        long? KilledAt,
        [property: JsonPropertyName("last_dead_actor_id")]
        uint? LastDeadActorID,
        [property: JsonPropertyName("window_open_at")]
        long? WindowOpenAt,
        [property: JsonPropertyName("window_close_at")]
        long? WindowCloseAt,
        [property: JsonPropertyName("last_window_sweep_at")]
        long? LastWindowSweepAt,
        [property: JsonPropertyName("updated_at")]
        long UpdatedAt)
    {
        [JsonIgnore]
        public bool HasPosition =>
            PosX.HasValue && PosY.HasValue && PosZ.HasValue &&
            float.IsFinite(PosX.Value) && float.IsFinite(PosY.Value) && float.IsFinite(PosZ.Value);

        [JsonIgnore]
        public Vector3 Position => HasPosition
            ? new(PosX!.Value, PosY!.Value, PosZ!.Value)
            : Vector3.Zero;

        public SnapshotRecord ToSnapshotRecord() => new(
            WorldID,
            TerritoryID,
            InstanceID,
            NameID,
            Rank,
            Phase,
            Phase == "alive" ? ActorID : null,
            Phase == "alive" ? PosX : null,
            Phase == "alive" ? PosY : null,
            Phase == "alive" ? PosZ : null,
            Phase == "alive" ? CurrentHP : null,
            Phase == "alive" ? MaxHP : null,
            Phase == "alive" ? NearbyPlayers : 0,
            FirstSeenAt,
            LastSeenAt,
            KilledAt,
            LastDeadActorID,
            WindowOpenAt,
            WindowCloseAt,
            LastWindowSweepAt,
            UpdatedAt,
            MarkKind);
    }

    public sealed record StreamDeltaBatch(
        [property: JsonPropertyName("server_time")]
        long ServerTime,
        [property: JsonPropertyName("events")]
        StreamEvent[] Events);

    public static string GetNormalizedMarkKind(SnapshotRecord record)
    {
        if (!string.IsNullOrEmpty(record.MarkKind))
            return record.MarkKind;
        return record.Rank switch
        {
            2 => MarkKind.A,
            3 => MarkKind.S,
            _ => MarkKind.SS_MINION
        };
    }

    public static bool IsARank(SnapshotRecord record) =>
        GetNormalizedMarkKind(record) == MarkKind.A;

    public static bool IsSRank(SnapshotRecord record) =>
        GetNormalizedMarkKind(record) == MarkKind.S;

    public static bool IsSSRank(SnapshotRecord record) =>
        GetNormalizedMarkKind(record) == MarkKind.SS;

    public static bool IsSSMinion(SnapshotRecord record) =>
        GetNormalizedMarkKind(record) == MarkKind.SS_MINION;

    public static long GetAliveMaxLifetimeSeconds(string markKind) => markKind switch
    {
        MarkKind.SS_MINION => SS_MINION_ALIVE_MAX_LIFETIME_SECONDS,
        MarkKind.SS        => SS_ALIVE_MAX_LIFETIME_SECONDS,
        _                  => ALIVE_MAX_LIFETIME_SECONDS
    };

    public static HuntSharePhase ParsePhase(string? phase) => phase switch
    {
        "alive"             => HuntSharePhase.Alive,
        "cooldown"          => HuntSharePhase.Cooldown,
        "inferred_cooldown" => HuntSharePhase.InferredCooldown,
        "window_open"       => HuntSharePhase.WindowOpen,
        "due_expected"      => HuntSharePhase.DueExpected,
        _                   => HuntSharePhase.Unknown
    };

    public static HuntSharePhase ResolvePhase
    (
        SnapshotRecord record,
        long           nowUnixSeconds
    )
    {
        var markKind = GetNormalizedMarkKind(record);
        var basePhase = ParsePhase(record.Phase);
        switch (basePhase)
        {
            case HuntSharePhase.Alive:
            {
                var anchor = record.FirstSeenAt ?? record.LastSeenAt ?? record.UpdatedAt;
                return nowUnixSeconds - anchor <= GetAliveMaxLifetimeSeconds(markKind)
                    ? HuntSharePhase.Alive
                    : HuntSharePhase.Unknown;
            }

            case HuntSharePhase.Cooldown:
            case HuntSharePhase.WindowOpen:
            case HuntSharePhase.DueExpected:
            {
                if (markKind is not (MarkKind.A or MarkKind.S))
                    return HuntSharePhase.Unknown;
                if (record.WindowOpenAt is not { } openAt || record.WindowCloseAt is not { } closeAt)
                    return basePhase;
                if (nowUnixSeconds < openAt)
                    return record.KilledAt.HasValue
                        ? HuntSharePhase.Cooldown
                        : HuntSharePhase.InferredCooldown;
                if (record.KilledAt.HasValue)
                {
                    return nowUnixSeconds <= closeAt + DUE_GRACE_SECONDS
                        ? HuntSharePhase.WindowOpen
                        : HuntSharePhase.DueExpected;
                }

                return nowUnixSeconds <= closeAt
                    ? HuntSharePhase.WindowOpen
                    : HuntSharePhase.Unknown;
            }

            case HuntSharePhase.InferredCooldown:
            {
                if (markKind != MarkKind.A)
                    return HuntSharePhase.Unknown;
                if (record.WindowOpenAt is not { } safeSkipUntil || record.WindowCloseAt is not { } nextMax)
                    return HuntSharePhase.Unknown;
                if (nowUnixSeconds < safeSkipUntil)
                    return HuntSharePhase.InferredCooldown;
                if (nowUnixSeconds <= nextMax)
                    return HuntSharePhase.WindowOpen;
                return HuntSharePhase.Unknown;
            }

            default:
                return HuntSharePhase.Unknown;
        }
    }
}
