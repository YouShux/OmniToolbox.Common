using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace OmniToolbox.Data;

internal static class GameDataPackageCodec
{
    internal const byte KIND_ITEM_CATALOG = 1;
    internal const byte KIND_WIKI_ITEMS = 2;
    internal const byte KIND_DUNGEON_SOURCES = 3;
    internal const byte KIND_QUEST_TURNINS = 4;
    internal const byte KIND_RUNTIME_CACHE_BUNDLE = 5;

    private static readonly byte[] Magic = "OGDP"u8.ToArray();
    private const byte FORMAT_VERSION = 1;
    private const byte COMPRESSION_BROTLI = 1;
    private const int HEADER_LENGTH = 11;
    private const int MAX_PACKAGE_BYTES = 64 * 1024 * 1024;
    private const int MAX_COLLECTION_COUNT = 2_000_000;

    internal static byte[] Serialize(ItemCatalogData value, CancellationToken cancellationToken = default, CompressionLevel compressionLevel = CompressionLevel.SmallestSize) =>
        SerializePayload(KIND_ITEM_CATALOG, writer => WriteItemCatalog(writer, value, cancellationToken), cancellationToken, compressionLevel);

    internal static byte[] Serialize(WikiItemData value, CancellationToken cancellationToken = default, CompressionLevel compressionLevel = CompressionLevel.SmallestSize) =>
        SerializePayload(KIND_WIKI_ITEMS, writer => WriteWikiItems(writer, value, cancellationToken), cancellationToken, compressionLevel);

    internal static byte[] Serialize(DungeonSourceData value, CancellationToken cancellationToken = default, CompressionLevel compressionLevel = CompressionLevel.SmallestSize) =>
        SerializePayload(KIND_DUNGEON_SOURCES, writer => WriteDungeonSources(writer, value, cancellationToken), cancellationToken, compressionLevel);

    internal static byte[] Serialize(QuestTurnInData value, CancellationToken cancellationToken = default, CompressionLevel compressionLevel = CompressionLevel.SmallestSize) =>
        SerializePayload(KIND_QUEST_TURNINS, writer => WriteQuestTurnIns(writer, value, cancellationToken), cancellationToken, compressionLevel);

    internal static T Deserialize<T>(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        if (typeof(T) == typeof(ItemCatalogData))
            return (T)(object)DeserializePayload(bytes, KIND_ITEM_CATALOG, reader => ReadItemCatalog(reader, cancellationToken), cancellationToken);
        if (typeof(T) == typeof(WikiItemData))
            return (T)(object)DeserializePayload(bytes, KIND_WIKI_ITEMS, reader => ReadWikiItems(reader, cancellationToken), cancellationToken);
        if (typeof(T) == typeof(DungeonSourceData))
            return (T)(object)DeserializePayload(bytes, KIND_DUNGEON_SOURCES, reader => ReadDungeonSources(reader, cancellationToken), cancellationToken);
        if (typeof(T) == typeof(QuestTurnInData))
            return (T)(object)DeserializePayload(bytes, KIND_QUEST_TURNINS, reader => ReadQuestTurnIns(reader, cancellationToken), cancellationToken);
        throw new InvalidDataException($"Unsupported game data package type: {typeof(T).Name}");
    }

    internal static byte[] SerializePayload(byte kind, Action<BinaryWriter> write, CancellationToken cancellationToken = default, CompressionLevel compressionLevel = CompressionLevel.SmallestSize)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var raw = new MemoryStream();
        using (var writer = new BinaryWriter(raw, Encoding.UTF8, leaveOpen: true))
            write(writer);

        if (raw.Length is 0 or > MAX_PACKAGE_BYTES)
            throw new InvalidDataException("Invalid game data package payload size.");

        var rawSpan = raw.GetBuffer().AsSpan(0, checked((int)raw.Length));
        using var output = new MemoryStream(HEADER_LENGTH + Math.Max(64, rawSpan.Length / 4));
        output.Write(Magic);
        output.WriteByte(FORMAT_VERSION);
        output.WriteByte(kind);
        output.WriteByte(COMPRESSION_BROTLI);
        Span<byte> lengthBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lengthBytes, rawSpan.Length);
        output.Write(lengthBytes);

        using (var brotli = new BrotliStream(output, compressionLevel, leaveOpen: true))
            brotli.Write(rawSpan);

        return output.ToArray();
    }

    internal static T DeserializePayload<T>
    (
        ReadOnlyMemory<byte>      bytes,
        byte                      expectedKind,
        Func<BinaryReader, T>     read,
        CancellationToken         cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bytes.Length < HEADER_LENGTH + 1 || bytes.Length > MAX_PACKAGE_BYTES)
            throw new InvalidDataException("Invalid game data package size.");

        var span = bytes.Span;
        if (!span[..4].SequenceEqual(Magic) || span[4] != FORMAT_VERSION || span[5] != expectedKind || span[6] != COMPRESSION_BROTLI)
            throw new InvalidDataException("Invalid game data package header.");

        var expectedLength = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(7, 4));
        if (expectedLength <= 0 || expectedLength > MAX_PACKAGE_BYTES)
            throw new InvalidDataException("Invalid game data package uncompressed size.");

        var raw = new byte[expectedLength];
        using (var compressed = new MemoryStream(bytes.ToArray(), HEADER_LENGTH, bytes.Length - HEADER_LENGTH, writable: false))
        using (var brotli = new BrotliStream(compressed, CompressionMode.Decompress))
        {
            var offset = 0;
            while (offset < expectedLength)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var readCount = brotli.Read(raw, offset, expectedLength - offset);
                if (readCount == 0)
                    throw new InvalidDataException("Truncated game data package stream.");
                offset += readCount;
            }
            if (brotli.ReadByte() != -1)
                throw new InvalidDataException("Game data package stream exceeded declared size.");
        }

        try
        {
            using var stream = new MemoryStream(raw, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
            var value = read(reader);
            if (stream.Position != expectedLength)
                throw new InvalidDataException("Unexpected trailing data in game data package.");
            return value;
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("Unexpected end of game data package.", exception);
        }
    }

    internal static int ReadCount(BinaryReader reader, int maxCount = MAX_COLLECTION_COUNT)
    {
        var count = reader.Read7BitEncodedInt();
        if (count < 0 || count > maxCount)
            throw new InvalidDataException("Invalid collection length in game data package.");
        return count;
    }

    internal static void WriteNullableString(BinaryWriter writer, string? value)
    {
        if (value is null)
        {
            writer.Write(false);
            return;
        }
        writer.Write(true);
        writer.Write(value);
    }

    internal static string? ReadNullableString(BinaryReader reader) =>
        reader.ReadBoolean() ? reader.ReadString() : null;

    internal static void WriteNullableUInt32(BinaryWriter writer, uint? value)
    {
        if (!value.HasValue)
        {
            writer.Write(false);
            return;
        }
        writer.Write(true);
        writer.Write7BitEncodedInt64(value.Value);
    }

    internal static uint? ReadNullableUInt32(BinaryReader reader) =>
        reader.ReadBoolean() ? ReadUInt32(reader) : null;

    internal static void WriteNullableDecimal(BinaryWriter writer, decimal? value)
    {
        if (!value.HasValue)
        {
            writer.Write(false);
            return;
        }
        writer.Write(true);
        writer.Write(value.Value);
    }

    internal static decimal? ReadNullableDecimal(BinaryReader reader) =>
        reader.ReadBoolean() ? reader.ReadDecimal() : null;

    internal static void WriteNullableBool(BinaryWriter writer, bool? value)
    {
        writer.Write((byte)(value switch { null => 0, false => 1, true => 2 }));
    }

    internal static bool? ReadNullableBool(BinaryReader reader) => reader.ReadByte() switch
    {
        0 => null,
        1 => false,
        2 => true,
        _ => throw new InvalidDataException("Invalid nullable boolean tag in game data package.")
    };

    internal static void WriteUInt32(BinaryWriter writer, uint value) =>
        writer.Write7BitEncodedInt64(value);

    internal static uint ReadUInt32(BinaryReader reader)
    {
        var value = reader.Read7BitEncodedInt64();
        if ((ulong)value > uint.MaxValue)
            throw new InvalidDataException("Invalid unsigned integer in game data package.");
        return (uint)value;
    }

    private static void WriteUInt32Array(BinaryWriter writer, uint[] values)
    {
        writer.Write7BitEncodedInt(values.Length);
        foreach (var item in values)
            WriteUInt32(writer, item);
    }

    private static uint[] ReadUInt32Array(BinaryReader reader)
    {
        var count = ReadCount(reader);
        var values = new uint[count];
        for (var index = 0; index < count; index++)
            values[index] = ReadUInt32(reader);
        return values;
    }

    private static void WriteNullableUInt32Array(BinaryWriter writer, uint[]? values)
    {
        if (values is null)
        {
            writer.Write(false);
            return;
        }
        writer.Write(true);
        WriteUInt32Array(writer, values);
    }

    private static uint[]? ReadNullableUInt32Array(BinaryReader reader) =>
        reader.ReadBoolean() ? ReadUInt32Array(reader) : null;

    private static void WriteItemCatalog(BinaryWriter writer, ItemCatalogData data, CancellationToken cancellationToken)
    {
        writer.Write7BitEncodedInt(data.ItemSupplements.Length);
        for (var index = 0; index < data.ItemSupplements.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var row = data.ItemSupplements[index];
            WriteUInt32(writer, row.ItemID);
            WriteUInt32(writer, row.SourceItemID);
            WriteUInt32(writer, row.Source);
            WriteNullableUInt32(writer, row.Min);
            WriteNullableUInt32(writer, row.Max);
            WriteNullableDecimal(writer, row.Probability);
        }

        writer.Write7BitEncodedInt(data.PatchRanges.Length);
        for (var index = 0; index < data.PatchRanges.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var row = data.PatchRanges[index];
            WriteUInt32(writer, row.StartItemID);
            WriteUInt32(writer, row.EndItemID);
            writer.Write(row.Patch);
        }
    }

    private static ItemCatalogData ReadItemCatalog(BinaryReader reader, CancellationToken cancellationToken)
    {
        var supplements = new ItemSupplementRow[ReadCount(reader)];
        for (var index = 0; index < supplements.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            supplements[index] = new()
            {
                ItemID = ReadUInt32(reader),
                SourceItemID = ReadUInt32(reader),
                Source = ReadUInt32(reader),
                Min = ReadNullableUInt32(reader),
                Max = ReadNullableUInt32(reader),
                Probability = ReadNullableDecimal(reader)
            };
        }

        var patches = new ItemPatchRow[ReadCount(reader)];
        for (var index = 0; index < patches.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            patches[index] = new()
            {
                StartItemID = ReadUInt32(reader),
                EndItemID = ReadUInt32(reader),
                Patch = reader.ReadDecimal()
            };
        }

        return new() { ItemSupplements = supplements, PatchRanges = patches };
    }

    private static void WriteWikiItems(BinaryWriter writer, WikiItemData data, CancellationToken cancellationToken)
    {
        writer.Write7BitEncodedInt(data.SchemaVersion);
        writer.Write(data.Source);
        writer.Write(data.GeneratedAtUTC);
        writer.Write7BitEncodedInt(data.ItemCount);

        writer.Write7BitEncodedInt(data.Patches.Length);
        for (var index = 0; index < data.Patches.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            writer.Write7BitEncodedInt64(data.Patches[index].ItemID);
            writer.Write(data.Patches[index].Patch);
        }

        WriteUInt32Array(writer, data.UnobtainableItemIDs);

        writer.Write7BitEncodedInt(data.Sources.Length);
        for (var index = 0; index < data.Sources.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var row = data.Sources[index];
            writer.Write7BitEncodedInt(row.Category);
            WriteUInt32(writer, row.SourceID);
            WriteNullableString(writer, row.Name);
            WriteNullableString(writer, row.Detail);
            WriteNullableUInt32(writer, row.MapID);
            WriteNullableDecimal(writer, row.X);
            WriteNullableDecimal(writer, row.Y);
            WriteNullableUInt32Array(writer, row.RequiredQuestIDs);
            WriteNullableUInt32Array(writer, row.CostItemIDs);
            WriteNullableBool(writer, row.IsGilShop);
            writer.Write((byte)row.Fields);
        }

        writer.Write7BitEncodedInt(data.Items.Length);
        for (var index = 0; index < data.Items.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var row = data.Items[index];
            WriteUInt32(writer, row.ItemID);
            writer.Write7BitEncodedInt(row.SourceIndices.Length);
            foreach (var sourceIndex in row.SourceIndices)
                writer.Write7BitEncodedInt(sourceIndex);
        }
    }

    private static WikiItemData ReadWikiItems(BinaryReader reader, CancellationToken cancellationToken)
    {
        var schemaVersion = reader.Read7BitEncodedInt();
        var source = reader.ReadString();
        var generatedAtUTC = reader.ReadString();
        var itemCount = reader.Read7BitEncodedInt();

        var patches = new WikiPatchRow[ReadCount(reader)];
        for (var index = 0; index < patches.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            patches[index] = new()
            {
                ItemID = ReadUInt32(reader),
                Patch = reader.ReadDecimal()
            };
        }

        var unobtainable = ReadUInt32Array(reader);

        var sources = new WikiSourceRow[ReadCount(reader)];
        for (var index = 0; index < sources.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            sources[index] = new()
            {
                Category = reader.Read7BitEncodedInt(),
                SourceID = ReadUInt32(reader),
                Name = ReadNullableString(reader),
                Detail = ReadNullableString(reader),
                MapID = ReadNullableUInt32(reader),
                X = ReadNullableDecimal(reader),
                Y = ReadNullableDecimal(reader),
                RequiredQuestIDs = ReadNullableUInt32Array(reader),
                CostItemIDs = ReadNullableUInt32Array(reader),
                IsGilShop = ReadNullableBool(reader),
                Fields = (WikiSourceFields)reader.ReadByte()
            };
        }

        var items = new WikiItemRow[ReadCount(reader)];
        for (var index = 0; index < items.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var itemID = ReadUInt32(reader);
            var indices = new int[ReadCount(reader)];
            for (var i = 0; i < indices.Length; i++)
                indices[i] = reader.Read7BitEncodedInt();
            items[index] = new() { ItemID = itemID, SourceIndices = indices };
        }

        return new()
        {
            SchemaVersion = schemaVersion,
            Source = source,
            GeneratedAtUTC = generatedAtUTC,
            ItemCount = itemCount,
            Patches = patches,
            UnobtainableItemIDs = unobtainable,
            Sources = sources,
            Items = items
        };
    }

    private static void WriteDungeonSources(BinaryWriter writer, DungeonSourceData data, CancellationToken cancellationToken)
    {
        writer.Write7BitEncodedInt(data.Bosses.Length);
        foreach (var row in data.Bosses)
        {
            WriteUInt32(writer, row.RowID);
            WriteUInt32(writer, row.BNPCNameID);
            WriteUInt32(writer, row.ContentFinderConditionID);
            WriteUInt32(writer, row.FightNo);
        }

        writer.Write7BitEncodedInt(data.Chests.Length);
        foreach (var row in data.Chests)
        {
            WriteUInt32(writer, row.RowID);
            WriteUInt32(writer, row.ChestNo);
            WriteUInt32(writer, row.ContentFinderConditionID);
            WriteUInt32(writer, row.MapID);
            WriteUInt32(writer, row.TerritoryTypeID);
            WriteUInt32(writer, row.TreasureID);
            WriteUInt32(writer, row.DungeonBossID);
            writer.Write(row.Position);
        }

        writer.Write7BitEncodedInt(data.BossDrops.Length);
        foreach (var row in data.BossDrops)
        {
            WriteUInt32(writer, row.RowID);
            WriteUInt32(writer, row.ContentFinderConditionID);
            WriteUInt32(writer, row.FightNo);
            WriteUInt32(writer, row.ItemID);
            WriteUInt32(writer, row.Quantity);
        }

        writer.Write7BitEncodedInt(data.BossChests.Length);
        for (var index = 0; index < data.BossChests.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var row = data.BossChests[index];
            WriteUInt32(writer, row.RowID);
            WriteUInt32(writer, row.ItemID);
            WriteUInt32(writer, row.ContentFinderConditionID);
            WriteUInt32(writer, row.Quantity);
            WriteUInt32(writer, row.FightNo);
            WriteUInt32(writer, row.CofferNo);
        }

        writer.Write7BitEncodedInt(data.ChestItems.Length);
        for (var index = 0; index < data.ChestItems.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var row = data.ChestItems[index];
            WriteUInt32(writer, row.RowID);
            WriteUInt32(writer, row.ItemID);
            WriteUInt32(writer, row.ChestID);
            WriteUInt32(writer, row.Min);
            WriteUInt32(writer, row.Max);
            writer.Write(row.Probability);
        }
    }

    private static DungeonSourceData ReadDungeonSources(BinaryReader reader, CancellationToken cancellationToken)
    {
        var bosses = new DungeonBossRow[ReadCount(reader)];
        for (var index = 0; index < bosses.Length; index++)
        {
            bosses[index] = new()
            {
                RowID = ReadUInt32(reader),
                BNPCNameID = ReadUInt32(reader),
                ContentFinderConditionID = ReadUInt32(reader),
                FightNo = ReadUInt32(reader)
            };
        }

        var chests = new DungeonChestRow[ReadCount(reader)];
        for (var index = 0; index < chests.Length; index++)
        {
            chests[index] = new()
            {
                RowID = ReadUInt32(reader),
                ChestNo = ReadUInt32(reader),
                ContentFinderConditionID = ReadUInt32(reader),
                MapID = ReadUInt32(reader),
                TerritoryTypeID = ReadUInt32(reader),
                TreasureID = ReadUInt32(reader),
                DungeonBossID = ReadUInt32(reader),
                Position = reader.ReadString()
            };
        }

        var bossDrops = new DungeonBossDropRow[ReadCount(reader)];
        for (var index = 0; index < bossDrops.Length; index++)
        {
            bossDrops[index] = new()
            {
                RowID = ReadUInt32(reader),
                ContentFinderConditionID = ReadUInt32(reader),
                FightNo = ReadUInt32(reader),
                ItemID = ReadUInt32(reader),
                Quantity = ReadUInt32(reader)
            };
        }

        var bossChests = new DungeonBossChestRow[ReadCount(reader)];
        for (var index = 0; index < bossChests.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            bossChests[index] = new()
            {
                RowID = ReadUInt32(reader),
                ItemID = ReadUInt32(reader),
                ContentFinderConditionID = ReadUInt32(reader),
                Quantity = ReadUInt32(reader),
                FightNo = ReadUInt32(reader),
                CofferNo = ReadUInt32(reader)
            };
        }

        var chestItems = new DungeonChestItemRow[ReadCount(reader)];
        for (var index = 0; index < chestItems.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            chestItems[index] = new()
            {
                RowID = ReadUInt32(reader),
                ItemID = ReadUInt32(reader),
                ChestID = ReadUInt32(reader),
                Min = ReadUInt32(reader),
                Max = ReadUInt32(reader),
                Probability = reader.ReadDecimal()
            };
        }

        return new()
        {
            Bosses = bosses,
            Chests = chests,
            BossDrops = bossDrops,
            BossChests = bossChests,
            ChestItems = chestItems
        };
    }

    private static void WriteQuestTurnIns(BinaryWriter writer, QuestTurnInData data, CancellationToken cancellationToken)
    {
        writer.Write7BitEncodedInt(data.Items.Length);
        for (var index = 0; index < data.Items.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var row = data.Items[index];
            WriteUInt32(writer, row.ItemID);
            WriteUInt32(writer, row.QuestID);
            WriteUInt32(writer, row.Quantity);
            WriteUInt32(writer, row.IsHQ);
        }
    }

    private static QuestTurnInData ReadQuestTurnIns(BinaryReader reader, CancellationToken cancellationToken)
    {
        var items = new QuestTurnInRow[ReadCount(reader)];
        for (var index = 0; index < items.Length; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            items[index] = new()
            {
                ItemID = ReadUInt32(reader),
                QuestID = ReadUInt32(reader),
                Quantity = ReadUInt32(reader),
                IsHQ = ReadUInt32(reader)
            };
        }
        return new() { Items = items };
    }
}
