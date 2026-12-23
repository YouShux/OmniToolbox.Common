using FFXIVClientStructs.FFXIV.Client.Game.Control;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.OmenService;

namespace OmniToolbox.Game;

public sealed unsafe class TimelineSpeedAccelerator : IDisposable
{
    public const float DefaultAcceleratedSpeed = 1000f;

    public delegate bool SlotPredicate<TState>(ushort timelineID, uint slot, ref TState state);

    private static readonly object Sync = new();
    private static readonly Dictionary<nint, Dictionary<uint, SlotSpeedState>> ActiveSequencers = [];

    private readonly float targetSpeed;
    private readonly IReadOnlySet<ushort>? excludedTimelineIDs;
    private readonly HashSet<uint> activeSlots = [];
    private nint ownerSequencer;

    public TimelineSpeedAccelerator
    (
        float                  acceleratedSpeed    = DefaultAcceleratedSpeed,
        IReadOnlySet<ushort>?  excludedTimelineIDs = null
    )
    {
        if (!float.IsFinite(acceleratedSpeed) || acceleratedSpeed <= 0f)
            throw new ArgumentOutOfRangeException(nameof(acceleratedSpeed), acceleratedSpeed, "加速倍率必须为正有限数。");

        targetSpeed              = acceleratedSpeed;
        this.excludedTimelineIDs = excludedTimelineIDs;
    }

    public void Update
    (
        IPlayerCharacter?  player,
        Func<ushort, bool> shouldAccelerate
    )
    {
        ArgumentNullException.ThrowIfNull(shouldAccelerate);
        if (player is null)
        {
            Restore();
            return;
        }

        Update(&player.ToStruct()->Timeline.TimelineSequencer, shouldAccelerate);
    }

    public void Update<TState>
    (
        IPlayerCharacter?     player,
        ref TState            state,
        SlotPredicate<TState> shouldAccelerate
    )
    {
        ArgumentNullException.ThrowIfNull(shouldAccelerate);
        if (player is null)
        {
            Restore();
            return;
        }

        Update(&player.ToStruct()->Timeline.TimelineSequencer, ref state, shouldAccelerate);
    }

    public void Update
    (
        ActionTimelineSequencer* sequencer,
        Func<ushort, bool>       shouldAccelerate
    )
    {
        ArgumentNullException.ThrowIfNull(shouldAccelerate);
        var predicate = shouldAccelerate;
        Update(sequencer, ref predicate, static (timelineID, _, ref callback) => callback(timelineID));
    }

    public void Update<TState>
    (
        ActionTimelineSequencer* sequencer,
        ref TState               state,
        SlotPredicate<TState>    shouldAccelerate
    )
    {
        ArgumentNullException.ThrowIfNull(shouldAccelerate);
        if (sequencer == null)
        {
            Restore();
            return;
        }

        lock (Sync)
        {
            var sequencerAddress = (nint)sequencer;
            if (ownerSequencer != sequencerAddress)
            {
                // 角色重建或切图后旧指针可能已失效，仅摘除旧租约记录而不解引用旧地址。
                ReleaseAllOwnedLocked(null);
                ownerSequencer = sequencerAddress;
            }

            for (uint slot = 0; slot < sequencer->TimelineIds.Length; slot++)
            {
                var timelineID = sequencer->TimelineIds[(int)slot];
                var accelerate = timelineID != 0 &&
                                 (excludedTimelineIDs is null || !excludedTimelineIDs.Contains(timelineID)) &&
                                 shouldAccelerate(timelineID, slot, ref state);
                if (!accelerate)
                {
                    if (activeSlots.Remove(slot))
                        ReleaseSlotLocked(sequencerAddress, slot, sequencer);
                    continue;
                }

                AcquireSlotLocked(sequencer, sequencerAddress, slot);
            }
        }
    }

    public void Restore()
    {
        lock (Sync)
        {
            if (ownerSequencer == 0 && activeSlots.Count == 0)
                return;
        }

        var liveSequencer = LocalPlayerState.Object is { } player
            ? &player.ToStruct()->Timeline.TimelineSequencer
            : null;
        Restore(liveSequencer);
    }

    public void Restore(ActionTimelineSequencer* liveSequencer)
    {
        lock (Sync)
        {
            ReleaseAllOwnedLocked(liveSequencer);
        }
    }

    public void Dispose() => Restore();

    private void AcquireSlotLocked
    (
        ActionTimelineSequencer* sequencer,
        nint                     sequencerAddress,
        uint                     slot
    )
    {
        if (!ActiveSequencers.TryGetValue(sequencerAddress, out var slotMap))
        {
            slotMap = [];
            ActiveSequencers.Add(sequencerAddress, slotMap);
        }

        if (!slotMap.TryGetValue(slot, out var slotState))
        {
            // 多模块共用同一时间轴槽位时，仅在首个租约进入时记录规范原始倍率，避免后续租约误存倍速值。
            slotState = new(sequencer->GetSlotSpeed(slot));
            slotMap.Add(slot, slotState);
        }

        slotState.Requests[this] = targetSpeed;
        activeSlots.Add(slot);

        var desiredSpeed = ComputeTargetSpeed(slotState);
        sequencer->SetSlotSpeed(slot, desiredSpeed);
        slotState.AppliedSpeed = desiredSpeed;
    }

    private void ReleaseAllOwnedLocked(ActionTimelineSequencer* liveSequencer)
    {
        if (ownerSequencer != 0 && activeSlots.Count > 0)
        {
            foreach (var slot in activeSlots)
                ReleaseSlotLocked(ownerSequencer, slot, liveSequencer);
        }

        activeSlots.Clear();
        ownerSequencer = 0;
    }

    private void ReleaseSlotLocked
    (
        nint                     sequencerAddress,
        uint                     slot,
        ActionTimelineSequencer* liveSequencer
    )
    {
        if (!ActiveSequencers.TryGetValue(sequencerAddress, out var slotMap) ||
            !slotMap.TryGetValue(slot, out var slotState))
            return;

        slotState.Requests.Remove(this);
        var canWrite = liveSequencer != null && (nint)liveSequencer == sequencerAddress;
        if (slotState.Requests.Count == 0)
        {
            if (canWrite && liveSequencer->GetSlotSpeed(slot).Equals(slotState.AppliedSpeed))
                liveSequencer->SetSlotSpeed(slot, slotState.OriginalSpeed);

            slotMap.Remove(slot);
            if (slotMap.Count == 0)
                ActiveSequencers.Remove(sequencerAddress);
            return;
        }

        var desiredSpeed = ComputeTargetSpeed(slotState);
        if (canWrite && !slotState.AppliedSpeed.Equals(desiredSpeed) &&
            liveSequencer->GetSlotSpeed(slot).Equals(slotState.AppliedSpeed))
        {
            liveSequencer->SetSlotSpeed(slot, desiredSpeed);
            slotState.AppliedSpeed = desiredSpeed;
        }
    }

    private static float ComputeTargetSpeed(SlotSpeedState slotState)
    {
        var maxRequested = slotState.OriginalSpeed;
        foreach (var speed in slotState.Requests.Values)
            maxRequested = MathF.Max(maxRequested, speed);
        return maxRequested;
    }

    private sealed class SlotSpeedState(float originalSpeed)
    {
        public float OriginalSpeed { get; } = originalSpeed;
        public float AppliedSpeed { get; set; } = originalSpeed;
        public Dictionary<TimelineSpeedAccelerator, float> Requests { get; } = [];
    }
}
