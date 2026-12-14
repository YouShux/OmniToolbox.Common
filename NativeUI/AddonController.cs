using System.Threading.Tasks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace OmniToolbox.NativeUI;

public sealed class AddonController : AddonController<AtkUnitBase>;

public class AddonController<T> : IDisposable, IAsyncDisposable where T : unmanaged
{
    public unsafe delegate void AddonEventCallback(T* addon);

    private bool isEnabled;

    public required string AddonName
    {
        get;
        init
        {
            if (value == "NamePlate")
                throw new ArgumentException("NamePlate 不支持直接挂接，请改用 OverlayScope。", nameof(AddonName));
            field = value;
        }
    }

    public AddonEventCallback? OnPreSetup            { get; init; }
    public AddonEventCallback? OnPostSetup           { get; init; }
    public AddonEventCallback? OnFinalize            { get; init; }
    public AddonEventCallback? OnPreRefresh          { get; init; }
    public AddonEventCallback? OnPostRefresh         { get; init; }
    public AddonEventCallback? OnPreRequestedUpdate  { get; init; }
    public AddonEventCallback? OnPostRequestedUpdate { get; init; }
    public AddonEventCallback? OnPreUpdate           { get; init; }
    public AddonEventCallback? OnPostUpdate          { get; init; }
    public AddonEventCallback? OnPreDraw             { get; init; }
    public AddonEventCallback? OnPostDraw            { get; init; }
    public AddonEventCallback? OnPreReceiveEvent     { get; init; }
    public AddonEventCallback? OnPostReceiveEvent    { get; init; }
    public AddonEventCallback? OnPreClose            { get; init; }
    public AddonEventCallback? OnPostClose           { get; init; }
    public AddonEventCallback? OnPreOpen             { get; init; }
    public AddonEventCallback? OnPostOpen            { get; init; }
    public AddonEventCallback? OnPreShow             { get; init; }
    public AddonEventCallback? OnPostShow            { get; init; }
    public AddonEventCallback? OnPreHide             { get; init; }
    public AddonEventCallback? OnPostHide            { get; init; }
    public AddonEventCallback? OnPreMove             { get; init; }
    public AddonEventCallback? OnPostMove            { get; init; }
    public AddonEventCallback? OnPreMouseOver        { get; init; }
    public AddonEventCallback? OnPostMouseOver       { get; init; }
    public AddonEventCallback? OnPreMouseOut         { get; init; }
    public AddonEventCallback? OnPostMouseOut        { get; init; }
    public AddonEventCallback? OnPreFocus            { get; init; }
    public AddonEventCallback? OnPostFocus           { get; init; }
    public AddonEventCallback? OnPreFocusChanged     { get; init; }
    public AddonEventCallback? OnPostFocusChanged    { get; init; }

    private unsafe T* AddonPointer
    {
        get
        {
            var manager = RaptureAtkUnitManager.Instance();
            return manager is null ? null : (T*)manager->GetAddonByName(AddonName);
        }
    }

    public unsafe void Enable()
    {
        ThreadSafety.AssertMainThread();
        if (isEnabled)
            return;

        RegisterListeners();
        var addon = AddonPointer;
        if (addon is not null)
            OnPostSetup?.Invoke(addon);
        isEnabled = true;
    }

    public async Task EnableAsync()
    {
        if (isEnabled)
            return;

        RegisterListeners();
        await DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            unsafe
            {
                var addon = AddonPointer;
                if (addon is not null)
                    OnPostSetup?.Invoke(addon);
            }
        }).ConfigureAwait(false);
        isEnabled = true;
    }

    public unsafe void Disable()
    {
        ThreadSafety.AssertMainThread();
        if (!isEnabled)
            return;

        isEnabled = false;
        var addon = AddonPointer;
        if (addon is not null)
            OnFinalize?.Invoke(addon);
        UnregisterListeners();
    }

    public async Task DisableAsync()
    {
        if (!isEnabled)
            return;

        isEnabled = false;
        await DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            unsafe
            {
                var addon = AddonPointer;
                if (addon is not null)
                    OnFinalize?.Invoke(addon);
            }
        }).ConfigureAwait(false);
        UnregisterListeners();
    }

    public void Toggle(bool shouldEnable)
    {
        if (shouldEnable)
            Enable();
        else
            Disable();
    }

    public void Dispose() => Disable();

    public async ValueTask DisposeAsync() => await DisableAsync().ConfigureAwait(false);

    private void RegisterListeners()
    {
        var lifecycle = DalamudServices.AddonLifecycle;
        foreach (var type in Enum.GetValues<AddonEvent>())
        {
            if (GetHandler(type) is not null)
                lifecycle.RegisterListener(type, AddonName, OnAddonEvent);
        }
    }

    private void UnregisterListeners()
    {
        var lifecycle = DalamudServices.AddonLifecycle;
        foreach (var type in Enum.GetValues<AddonEvent>())
        {
            if (GetHandler(type) is not null)
                lifecycle.UnregisterListener(type, AddonName, OnAddonEvent);
        }
    }

    private unsafe void OnAddonEvent(AddonEvent type, AddonArgs args)
    {
        if (type is not (AddonEvent.PreSetup or AddonEvent.PostSetup) && !args.Addon.IsReady)
            return;

        GetHandler(type)?.Invoke((T*)args.Addon.Address);
    }

    private AddonEventCallback? GetHandler(AddonEvent type) => type switch
    {
        AddonEvent.PreSetup            => OnPreSetup,
        AddonEvent.PostSetup           => OnPostSetup,
        AddonEvent.PreFinalize         => OnFinalize,
        AddonEvent.PreRefresh          => OnPreRefresh,
        AddonEvent.PostRefresh         => OnPostRefresh,
        AddonEvent.PreRequestedUpdate  => OnPreRequestedUpdate,
        AddonEvent.PostRequestedUpdate => OnPostRequestedUpdate,
        AddonEvent.PreUpdate           => OnPreUpdate,
        AddonEvent.PostUpdate          => OnPostUpdate,
        AddonEvent.PreDraw             => OnPreDraw,
        AddonEvent.PostDraw            => OnPostDraw,
        AddonEvent.PreReceiveEvent     => OnPreReceiveEvent,
        AddonEvent.PostReceiveEvent    => OnPostReceiveEvent,
        AddonEvent.PreClose            => OnPreClose,
        AddonEvent.PostClose           => OnPostClose,
        AddonEvent.PreOpen             => OnPreOpen,
        AddonEvent.PostOpen            => OnPostOpen,
        AddonEvent.PreShow             => OnPreShow,
        AddonEvent.PostShow            => OnPostShow,
        AddonEvent.PreHide             => OnPreHide,
        AddonEvent.PostHide            => OnPostHide,
        AddonEvent.PreMove             => OnPreMove,
        AddonEvent.PostMove            => OnPostMove,
        AddonEvent.PreMouseOver        => OnPreMouseOver,
        AddonEvent.PostMouseOver       => OnPostMouseOver,
        AddonEvent.PreMouseOut         => OnPreMouseOut,
        AddonEvent.PostMouseOut        => OnPostMouseOut,
        AddonEvent.PreFocus            => OnPreFocus,
        AddonEvent.PostFocus           => OnPostFocus,
        AddonEvent.PreFocusChanged     => OnPreFocusChanged,
        AddonEvent.PostFocusChanged    => OnPostFocusChanged,
        _                              => null
    };
}
