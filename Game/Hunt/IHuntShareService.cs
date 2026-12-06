using System.Collections.Generic;
using System.Numerics;

namespace OmniToolbox.PublicBridge;

public interface IHuntShareService
{
    bool IsAvailable { get; }

    bool IsLoading { get; }

    bool IsStreamConnected { get; }

    long Revision { get; }

    long LastSyncUnixSeconds { get; }

    long EstimatedServerUnixNow { get; }

    event Action? SnapshotUpdated;

    event Action<HuntShareModels.StreamEvent>? HuntEventReceived;

    IDisposable RegisterStreamSubscription(bool includeARanks);

    bool TryGetRecord
    (
        uint                              worldID,
        uint                              territoryID,
        uint                              instanceID,
        uint                              nameID,
        out HuntShareModels.SnapshotRecord record
    );

    IReadOnlyList<HuntShareModels.SnapshotRecord> GetSnapshotRecords();

    uint? TryGetInstanceCount
    (
        uint worldID,
        uint territoryID
    );

    void RequestSnapshotRefresh(bool force = false);

    void ReportPointMiss
    (
        uint    worldID,
        uint    territoryID,
        uint    instanceID,
        uint    nameID,
        uint?   actorID,
        Vector3 position
    );

    void ReportSweepAbsent
    (
        uint worldID,
        uint territoryID,
        uint instanceID,
        uint nameID,
        bool isDueExpected
    );

    void ReportInstanceScope
    (
        uint worldID,
        uint territoryID,
        uint instanceCount
    );
}
