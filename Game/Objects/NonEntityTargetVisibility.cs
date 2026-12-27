using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using OmenTools.Interop.Game.Models;
using TreeTools.Lifecycle;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace OmniToolbox.TreeHouse;

public sealed unsafe class NonEntityTargetVisibility(HookRegistry hookRegistry) : IDisposable
{
    private static readonly CompSig GetIsTargetableSignature = new(
        "40 53 48 83 EC 20 F3 0F 10 81 ?? ?? ?? ?? 0F 57 C9 0F 2E C1 48 8B D9 7A 02 74 35");
    private Hook<Character.Delegates.GetIsTargetable>? GetIsTargetableHook;
    private bool                                       overlayEnabled;
    private bool                                       showNonEntityTargets;
    private bool                                       blockOtherTreasureTargets;
    private bool                                       blockOtherTreasureAutomationTargets;

    public event Action<nint>? NonEntityTargetDetected;

    public void SetOverlayPolicy
    (
        bool enabled,
        bool showTargets
    )
    {
        if (overlayEnabled == enabled && showNonEntityTargets == (enabled && showTargets))
        {
            return;
        }

        overlayEnabled       = enabled;
        showNonEntityTargets = enabled && showTargets;
        UpdateHook();
    }

    public void SetTreasureMapPolicy(bool blockOthers)
    {
        if (blockOtherTreasureTargets == blockOthers)
        {
            return;
        }

        blockOtherTreasureTargets = blockOthers;
        UpdateHook();
    }

    public void SetTreasureMapAutomationPolicy(bool blockOthers)
    {
        if (blockOtherTreasureAutomationTargets == blockOthers)
            return;

        blockOtherTreasureAutomationTargets = blockOthers;
        UpdateHook();
    }

    public static bool IsNonEntityTreasureTarget(Character* target) =>
        target != null &&
        (int)target->ObjectKind == (int)ObjectKind.BattleNpc &&
        target->NamePlateIconId is not 60094 and not 60096;

    public void Dispose()
    {
        NonEntityTargetDetected            = null;
        overlayEnabled                     = false;
        showNonEntityTargets               = false;
        blockOtherTreasureTargets          = false;
        blockOtherTreasureAutomationTargets = false;
        ReleaseHook();
    }

    private void UpdateHook()
    {
        if (showNonEntityTargets || blockOtherTreasureTargets || blockOtherTreasureAutomationTargets)
        {
            GetIsTargetableHook ??= hookRegistry.Register<Character.Delegates.GetIsTargetable>(
                GetIsTargetableSignature,
                IsTargetableDetour);
            return;
        }

        ReleaseHook();
    }

    private void ReleaseHook()
    {
        if (GetIsTargetableHook is null)
        {
            return;
        }

        hookRegistry.Release(GetIsTargetableHook);
        GetIsTargetableHook = null;
    }

    private bool IsTargetableDetour(Character* target)
    {
        var original = GetIsTargetableHook!.Original(target);
        if ((blockOtherTreasureTargets || blockOtherTreasureAutomationTargets) && IsOtherTreasureTarget(target))
        {
            return false;
        }

        if (!showNonEntityTargets || !IsNonEntityTreasureTarget(target))
        {
            return original;
        }

        NonEntityTargetDetected?.Invoke((nint)target);
        return true;
    }

    private static bool IsOtherTreasureTarget(Character* target) =>
        target != null &&
        (int)target->ObjectKind == (int)ObjectKind.BattleNpc &&
        target->SubKind == 5 &&
        target->EventId.ContentId == EventHandlerContent.TreasureHuntDirector &&
        target->NamePlateIconId is not 60094 and not 60096;
}
