using Newtonsoft.Json;

namespace OmniToolbox.Config;

public sealed class ProtectedItemExclusionConfig
{
    public HashSet<uint> CustomExcludedItemIDs { get; set; } = [];

    public HashSet<uint> DisabledExcludedItemIDs { get; set; } = [];

    [JsonIgnore]
    internal int Revision { get; set; }
}
