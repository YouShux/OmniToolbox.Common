using AddonToolkit.Classes;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace OmniToolbox.NativeUI;

public sealed unsafe class NativeContextMenu : IDisposable
{
    private readonly CustomEventInterface            eventInterface;
    private readonly List<(ReadOnlySeString Name, Action OnClick, bool IsEnabled)> items = [];
    private readonly Dictionary<long, Action>        activeEntries = [];
    private bool                                     disposed;

    public NativeContextMenu() => eventInterface = new(OnMenuEvent);

    public void AddItem(ReadOnlySeString name, Action callback, bool isEnabled = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        items.Add((name, callback, isEnabled));
    }

    public void Clear() => items.Clear();

    public void Open()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var agent = AgentContext.Instance();
        if (agent is null)
            return;

        agent->ClearMenu();
        activeEntries.Clear();

        for (var index = 0; index < items.Count; index++)
        {
            var (name, onClick, isEnabled) = items[index];
            activeEntries[index] = onClick;
            agent->AddMenuItem(name, eventInterface, index, !isEnabled, submenu: false);
        }

        agent->OpenContextMenu();
    }

    public void Close()
    {
        var agent = AgentContext.Instance();
        if (agent is not null)
            agent->ClearMenu();
        activeEntries.Clear();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        activeEntries.Clear();
        items.Clear();
        eventInterface.Dispose();
    }

    private AtkValue* OnMenuEvent
    (
        AtkModuleInterface.AtkEventInterface* thisPtr,
        AtkValue*                             returnValue,
        AtkValue*                             values,
        uint                                  valueCount,
        ulong                                 eventKind
    )
    {
        if (activeEntries.TryGetValue((long)eventKind, out var callback))
        {
            activeEntries.Clear();
            callback();
        }

        returnValue->SetBool(true);
        return returnValue;
    }
}
