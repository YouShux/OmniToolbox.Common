using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Models;
using AgentContentsFinder = FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent.AgentContentsFinder;

namespace OmniToolbox.Game;

public static unsafe class DutyQueueHelper
{
    public static bool TryGetQueueInfo(out ContentsFinderQueueInfo* queueInfo)
    {
        var finder = ContentsFinder.Instance();
        if (finder == null)
        {
            queueInfo = null;
            return false;
        }

        queueInfo = &finder->QueueInfo;
        return true;
    }

    public static ContentsFinderQueueState GetQueueState() =>
        TryGetQueueInfo(out var queue) ? queue->QueueState : ContentsFinderQueueState.None;

    public static bool IsQueueIdle() =>
        TryGetQueueInfo(out var queue) && queue->QueueState == ContentsFinderQueueState.None;

    public static bool IsQueueActive() =>
        TryGetQueueInfo(out var queue) &&
        queue->QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued or
            ContentsFinderQueueState.Ready or ContentsFinderQueueState.Accepted or
            ContentsFinderQueueState.InContent;

    public static bool IsPoppedRegularDuty
    (
        ContentsFinderQueueInfo* queue,
        uint                     dutyID,
        bool                     requireUnrestrictedParty = false
    ) =>
        queue != null &&
        queue->PoppedQueueEntry.ContentType == ContentsType.Regular &&
        queue->PoppedQueueEntry.Id == dutyID &&
        (!requireUnrestrictedParty || queue->PoppedContentIsUnrestrictedParty);

    public static bool IsDutyReady
    (
        uint dutyID                   = 0,
        bool requireUnrestrictedParty = false
    )
    {
        if (!TryGetQueueInfo(out var queue) || queue->QueueState != ContentsFinderQueueState.Ready)
            return false;

        if (dutyID != 0)
            return IsPoppedRegularDuty(queue, dutyID, requireUnrestrictedParty);

        return !requireUnrestrictedParty || queue->PoppedContentIsUnrestrictedParty;
    }

    public static bool MatchesRegularDutyQueue
    (
        ContentsFinderQueueInfo* queue,
        uint                     dutyID
    )
    {
        if (queue == null)
            return false;

        if (queue->QueueState is ContentsFinderQueueState.Ready or ContentsFinderQueueState.Accepted)
            return IsPoppedRegularDuty(queue, dutyID);

        if (queue->QueueState is not (ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued))
            return false;

        var matched = false;
        foreach (var entry in queue->QueuedEntries)
        {
            if (entry.ContentType == ContentsType.None)
                continue;
            if (matched || entry.ContentType != ContentsType.Regular || entry.Id != dutyID)
                return false;
            matched = true;
        }

        return matched;
    }

    public static bool MatchesRegularDutyQueue(uint dutyID) =>
        TryGetQueueInfo(out var queue) && MatchesRegularDutyQueue(queue, dutyID);

    public static bool MatchesAnyContentIDQueue
    (
        ContentsFinderQueueInfo* queue,
        ReadOnlySpan<uint>       contentIDs
    )
    {
        if (queue == null || contentIDs.IsEmpty)
            return false;

        if (queue->QueueState is ContentsFinderQueueState.Ready or ContentsFinderQueueState.Accepted)
            return contentIDs.Contains(queue->PoppedQueueEntry.Id);

        if (queue->QueueState is not (ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued))
            return false;

        var hasEntry = false;
        foreach (var entry in queue->QueuedEntries)
        {
            if (entry.ContentType == ContentsType.None && entry.Id == 0)
                continue;
            if (!contentIDs.Contains(entry.Id))
                return false;
            hasEntry = true;
        }

        return hasEntry;
    }

    public static bool MatchesAnyContentIDQueue(ReadOnlySpan<uint> contentIDs) =>
        TryGetQueueInfo(out var queue) && MatchesAnyContentIDQueue(queue, contentIDs);

    public static bool MatchesRouletteQueue
    (
        ContentsFinderQueueInfo* queue,
        byte                     rouletteID
    )
    {
        if (queue == null || rouletteID == 0)
            return false;

        if (queue->QueueState is ContentsFinderQueueState.Ready or ContentsFinderQueueState.Accepted)
            return queue->QueuedContentRouletteId == rouletteID ||
                   (queue->PoppedQueueEntry.ContentType == ContentsType.Roulette &&
                    queue->PoppedQueueEntry.Id == rouletteID);

        return queue->QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued &&
               queue->QueuedContentRouletteId == rouletteID;
    }

    public static bool MatchesRouletteQueue(byte rouletteID) =>
        TryGetQueueInfo(out var queue) && MatchesRouletteQueue(queue, rouletteID);

    public static bool RequestDutyNormal
    (
        uint                 dutyID,
        ContentsFinderOption option
    ) =>
        ContentsFinderHelper.RequestDutyNormal(dutyID, option);

    public static bool RequestDutyNormal
    (
        uint dutyID,
        bool unrestrictedParty = false
    )
    {
        var option = ContentsFinderOption.Default;
        option.UnrestrictedParty = unrestrictedParty;
        return ContentsFinderHelper.RequestDutyNormal(dutyID, option);
    }

    public static bool RespondToDuty(bool accept)
    {
        var agent = AgentContentsFinder.Instance();
        return agent != null && agent->RespondToDuty(accept);
    }

    public static bool TryCommence
    (
        uint expectedDutyID           = 0,
        bool requireUnrestrictedParty = false
    )
    {
        if (!TryGetQueueInfo(out var queue) || queue->QueueState != ContentsFinderQueueState.Ready)
            return false;

        if (expectedDutyID != 0)
        {
            if (!IsPoppedRegularDuty(queue, expectedDutyID, requireUnrestrictedParty))
                return false;
        }
        else if (requireUnrestrictedParty && !queue->PoppedContentIsUnrestrictedParty)
        {
            return false;
        }

        var playerState = PlayerState.Instance();
        var conditions = Conditions.Instance();
        if (playerState == null || !playerState->IsLoaded || conditions == null || conditions->Dead ||
            playerState->CurrentClassJobId != queue->QueuedClassJobId)
            return false;

        return RespondToDuty(true);
    }

    public static bool DeclineDuty() =>
        TryGetQueueInfo(out var queue) &&
        queue->QueueState == ContentsFinderQueueState.Ready &&
        RespondToDuty(false);

    public static void CancelDutyApply() =>
        ContentsFinderHelper.CancelDutyApply();

    public static bool CancelQueue()
    {
        if (!TryGetQueueInfo(out var queue))
            return false;

        if (queue->QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued)
        {
            ContentsFinderHelper.CancelDutyApply();
            return true;
        }

        return queue->QueueState == ContentsFinderQueueState.Ready && RespondToDuty(false);
    }

    public static bool CancelRegularDutyQueue
    (
        uint dutyID,
        bool requireUnrestrictedPartyOnReady = false
    )
    {
        if (!TryGetQueueInfo(out var queue) || !MatchesRegularDutyQueue(queue, dutyID))
            return false;

        if (queue->QueueState == ContentsFinderQueueState.Ready)
            return (!requireUnrestrictedPartyOnReady || queue->PoppedContentIsUnrestrictedParty) &&
                   RespondToDuty(false);

        if (queue->QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued)
        {
            ContentsFinderHelper.CancelDutyApply();
            return true;
        }

        return false;
    }

    public static bool CancelAnyContentIDQueue(ReadOnlySpan<uint> contentIDs)
    {
        if (!TryGetQueueInfo(out var queue) || !MatchesAnyContentIDQueue(queue, contentIDs))
            return false;

        if (queue->QueueState == ContentsFinderQueueState.Ready)
            return RespondToDuty(false);

        if (queue->QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued)
        {
            ContentsFinderHelper.CancelDutyApply();
            return true;
        }

        return false;
    }
}
