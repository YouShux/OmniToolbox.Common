using System.ComponentModel;

namespace OmniToolbox.Common.Module.Enums;

public enum ModuleCategory
{
    All,
    Favorites,
    Daily,
    Combat,
    Item,
    Interface,
    Automation,
    [EditorBrowsable(EditorBrowsableState.Never)]
    Debug,
    Local,
    Online,
    [EditorBrowsable(EditorBrowsableState.Never)]
    Enabled,
    Popular = 11,
    New = 12,
    System = 13
}
