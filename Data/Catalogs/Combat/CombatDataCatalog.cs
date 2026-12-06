using System.Collections.Frozen;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Data;

namespace OmniToolbox.Combat;

public sealed class CombatDataCatalog
{
    private static readonly object             CurrentLock = new();
    private static          CombatDataCatalog? current;

    public static CombatDataCatalog Empty { get; } = new();

    public static CombatDataCatalog Current
    {
        get
        {
            var cached = Volatile.Read(ref current);
            if (cached is not null)
                return cached;

            lock (CurrentLock)
            {
                cached = current;
                if (cached is not null)
                    return cached;

                cached = Load(null);
                Volatile.Write(ref current, cached);
                return cached;
            }
        }
    }

    public string ActionsGeneratedAtUTC { get; }

    public string StatusesGeneratedAtUTC { get; }

    public string GeneratedAtUTC =>
        string.CompareOrdinal(ActionsGeneratedAtUTC, StatusesGeneratedAtUTC) >= 0
            ? ActionsGeneratedAtUTC
            : StatusesGeneratedAtUTC;

    public FrozenSet<uint> ExcludedUltimateActions { get; }

    public FrozenSet<uint> AoeActions { get; }

    public FrozenSet<uint> TankbusterActions { get; }

    public FrozenDictionary<uint, uint[]> VisualCastToDamage { get; }

    public FrozenSet<uint> DamageDownStatuses { get; }

    public FrozenSet<uint> BleedStatuses { get; }

    public FrozenSet<uint> InvincibleStatuses { get; }

    public FrozenSet<uint> MagicReflectStatuses { get; }

    public FrozenSet<uint> PhysicalReflectStatuses { get; }

    public FrozenSet<uint> NoCastingStatuses { get; }

    public FrozenSet<uint> NoMoveStatuses { get; }

    public FrozenSet<uint> ImmobilizeStatuses { get; }

    public FrozenSet<uint> ActionLockedStatuses { get; }

    public FrozenDictionary<uint, uint[]> ForceSelectStatus2Status { get; }

    private CombatDataCatalog()
    {
        ActionsGeneratedAtUTC    = string.Empty;
        StatusesGeneratedAtUTC   = string.Empty;
        ExcludedUltimateActions  = FrozenSet<uint>.Empty;
        AoeActions               = FrozenSet<uint>.Empty;
        TankbusterActions        = FrozenSet<uint>.Empty;
        VisualCastToDamage       = FrozenDictionary<uint, uint[]>.Empty;
        DamageDownStatuses       = FrozenSet<uint>.Empty;
        BleedStatuses            = FrozenSet<uint>.Empty;
        InvincibleStatuses       = FrozenSet<uint>.Empty;
        MagicReflectStatuses     = FrozenSet<uint>.Empty;
        PhysicalReflectStatuses  = FrozenSet<uint>.Empty;
        NoCastingStatuses        = FrozenSet<uint>.Empty;
        NoMoveStatuses           = FrozenSet<uint>.Empty;
        ImmobilizeStatuses       = FrozenSet<uint>.Empty;
        ActionLockedStatuses     = FrozenSet<uint>.Empty;
        ForceSelectStatus2Status = FrozenDictionary<uint, uint[]>.Empty;
    }

    private CombatDataCatalog(JsonElement actionsRoot, JsonElement statusesRoot)
    {
        if (actionsRoot.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidDataException("Unsupported CombatActions schema version.");
        if (statusesRoot.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidDataException("Unsupported CombatStatuses schema version.");

        ActionsGeneratedAtUTC    = actionsRoot.GetProperty("generatedAtUtc").GetString() ?? string.Empty;
        ExcludedUltimateActions  = ReadIDSet(actionsRoot, "excludedUltimateActions");
        AoeActions               = ReadIDSet(actionsRoot, "aoeActions");
        TankbusterActions        = ReadIDSet(actionsRoot, "tankbusterActions");
        VisualCastToDamage       = ReadIDMap(actionsRoot, "visualCastToDamage");

        StatusesGeneratedAtUTC   = statusesRoot.GetProperty("generatedAtUtc").GetString() ?? string.Empty;
        DamageDownStatuses       = ReadIDSet(statusesRoot, "damageDownStatuses");
        BleedStatuses            = ReadIDSet(statusesRoot, "bleedStatuses");
        InvincibleStatuses       = ReadIDSet(statusesRoot, "invincibleStatuses");
        MagicReflectStatuses     = ReadIDSet(statusesRoot, "magicReflectStatuses");
        PhysicalReflectStatuses  = ReadIDSet(statusesRoot, "physicalReflectStatuses");
        NoCastingStatuses        = ReadIDSet(statusesRoot, "noCastingStatuses");
        NoMoveStatuses           = ReadIDSet(statusesRoot, "noMoveStatuses");
        ImmobilizeStatuses       = ReadIDSet(statusesRoot, "immobilizeStatuses");
        ActionLockedStatuses     = ReadIDSet(statusesRoot, "actionLockedStatuses");
        ForceSelectStatus2Status = ReadIDMap(statusesRoot, "forceSelectStatus2Status");
    }

    public static CombatDataCatalog Load() => Load(null);

    internal static CombatDataCatalog Refresh(GameDataSnapshot? snapshot = null)
    {
        var loaded = Load(snapshot);
        lock (CurrentLock)
            Volatile.Write(ref current, loaded);
        return loaded;
    }

    internal static void Reset()
    {
        lock (CurrentLock)
            Volatile.Write(ref current, null);
    }

    internal static CombatDataCatalog Load(GameDataSnapshot? snapshot)
    {
        using var actionsDoc = OpenJSONDocument(ACTIONS_RESOURCE_NAME, snapshot);
        using var statusesDoc = OpenJSONDocument(STATUSES_RESOURCE_NAME, snapshot);
        return new(actionsDoc.RootElement, statusesDoc.RootElement);
    }

    public bool IsAoeAction(uint actionID) => AoeActions.Contains(actionID);

    public bool IsTankbusterAction(uint actionID) => TankbusterActions.Contains(actionID);

    public bool IsExcludedUltimateAction(uint actionID) => ExcludedUltimateActions.Contains(actionID);

    public bool IsKnownCombatAction(uint actionID) =>
        AoeActions.Contains(actionID) ||
        TankbusterActions.Contains(actionID) ||
        ExcludedUltimateActions.Contains(actionID);

    public bool IsDamageDownStatus(uint statusID) => DamageDownStatuses.Contains(statusID);

    public bool IsBleedStatus(uint statusID) => BleedStatuses.Contains(statusID);

    public bool IsInvincibleStatus(uint statusID) => InvincibleStatuses.Contains(statusID);

    public bool IsMagicReflectStatus(uint statusID) => MagicReflectStatuses.Contains(statusID);

    public bool IsPhysicalReflectStatus(uint statusID) => PhysicalReflectStatuses.Contains(statusID);

    public bool IsNoCastingStatus(uint statusID) => NoCastingStatuses.Contains(statusID);

    public bool IsNoMoveStatus(uint statusID) => NoMoveStatuses.Contains(statusID);

    public bool IsImmobilizedStatus(uint statusID) =>
        ImmobilizeStatuses.Contains(statusID) || IsMovementLockedStatus(statusID);

    public bool IsActionLocked(uint statusID) =>
        ActionLockedStatuses.Contains(statusID) || IsActionLockedStatus(statusID);

    public static bool IsMovementLockedStatus(uint statusID) =>
        LuminaGetter.GetRow<Status>(statusID) is { LockMovement: true };

    public static bool IsActionLockedStatus(uint statusID) =>
        LuminaGetter.GetRow<Status>(statusID) is { LockActions: true } or { LockControl: true };

    private static JsonDocument OpenJSONDocument(string resourceName, GameDataSnapshot? snapshot)
    {
        if (snapshot is not null)
        {
            var input = snapshot.GetSelected(resourceName);
            return JsonDocument.Parse(input.Bytes);
        }

        using var stream = EmbeddedData.Open(resourceName);
        return JsonDocument.Parse(stream);
    }

    private static FrozenSet<uint> ReadIDSet(JsonElement root, string propertyName)
    {
        var values = new HashSet<uint>();
        if (root.TryGetProperty(propertyName, out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                var id = item.GetUInt32();
                if (id != 0)
                    values.Add(id);
            }
        }
        return values.ToFrozenSet();
    }

    private static FrozenDictionary<uint, uint[]> ReadIDMap(JsonElement root, string propertyName)
    {
        var map = new Dictionary<uint, uint[]>();
        if (root.TryGetProperty(propertyName, out var obj) && obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in obj.EnumerateObject())
            {
                if (!uint.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var key) || key == 0)
                    continue;
                var list = new List<uint>();
                foreach (var item in entry.Value.EnumerateArray())
                {
                    var id = item.GetUInt32();
                    if (id != 0)
                        list.Add(id);
                }
                if (list.Count > 0)
                    map[key] = list.ToArray();
            }
        }
        return map.ToFrozenDictionary();
    }

    #region 常量

    internal const string ACTIONS_RESOURCE_NAME  = "CombatActions.json";
    internal const string STATUSES_RESOURCE_NAME = "CombatStatuses.json";

    #endregion
}
