namespace OmniToolbox.Game.Crafting.SirenCraft;

public static class CraftEncoder
{
    public const int MAX_ACTIVE = 128;

    private const int   MAX_CHARGES = 4;
    private const float ODDS_SCALE  = 4f;

    private static readonly Scale Quality;
    private static readonly Scale Progress;
    private static readonly Scale Durability;
    private static readonly Scale CP;
    private static readonly Scale Miracle;
    private static readonly Scale MaxDurability;
    private static readonly int   InnerQuiet;
    private static readonly int   StridesInnovation;
    private static readonly int   WasteNot;
    private static readonly int   Manipulation;
    private static readonly int   Veneration;
    private static readonly int   MuscleMemory;
    private static readonly int   FinalAppraisal;
    private static readonly int   Expedience;
    private static readonly int   Perfection;
    private static readonly int   Combos;
    private static readonly int   NextSturdy;
    private static readonly int   NextGood;
    private static readonly int   NextPoor;
    private static readonly int   NextNormal;
    private static readonly int   Observations;
    private static readonly int   Heart;
    private static readonly int   Quick;
    private static readonly int   Finishers;
    private static readonly int   MiracleLeft;
    private static readonly int   SteadyLeft;
    private static readonly int   SteadyHand;
    private static readonly int   Odds;
    private static readonly int   StrongGood;
    private static readonly int   Unlocks;

    private static readonly int[] UnlockLevels =
    [
        .. CraftActionInfo.All.ToArray()
            .Select(static a => (int)a.Level)
            .Concat([31, 63, 82, 86, 94])
            .Where(static level => level > 1)
            .Distinct()
            .Order()
    ];

    private static readonly int ManipulationLevel = CraftActionInfo.Of(CraftSkill.Manipulation).Level;

    public static readonly int Size;
    public static readonly (string Name, int Offset, int Size)[] Layout;

    // 块名与分段刻度必须与 expert.net 训练权重二进制格式完全一致。
    static CraftEncoder()
    {
        var n = 0;
        var layout = new List<(string, int, int)>();

        Scale Line(string name, float perUnit, params (float, float)[] segments)
        {
            var from = n;
            var scale = new Scale(ref n, perUnit, segments);
            layout.Add((name, from, n - from));
            return scale;
        }

        int Block(string name, int size)
        {
            layout.Add((name, n, size));
            n += size;
            return n - size;
        }

        Quality           = Line("品质", 2f, (24f, 1f), (50f, 2f), (102f, 4f), (150f, 6f));
        Progress          = Line("进展", 5f, (6f, 0.6f), (18f, 1.2f), (42f, 3f), (66f, 4f));
        Durability        = Line("耐久", 1f, (80f, 5f));
        CP                = Line("制作力", 0.25f, (120f, 8f), (400f, 20f), (840f, 40f));
        Miracle           = Line("奇迹之材剩余", 1f, (36f, 4f));
        MaxDurability     = Line("最大耐久", 1f, (80f, 10f));
        InnerQuiet        = Block("内静", 11);
        StridesInnovation = Block("阔步×改革", 6 * 7);
        WasteNot          = Block("俭约", 11);
        Manipulation      = Block("掌握", 11);
        Veneration        = Block("崇敬", 7);
        MuscleMemory      = Block("坚信", 8);
        FinalAppraisal    = Block("最终确认", 2);
        Expedience        = Block("良机", 1);
        Perfection        = Block("绝技", 2);
        Combos            = Block("连击", 4);
        NextSturdy        = Block("下一球色结实", 1);
        NextGood          = Block("下一球色高品质", 1);
        NextPoor          = Block("下一球色低品质", 1);
        NextNormal        = Block("下一球色通常", 1);
        Observations      = Block("设计变动", 4);
        Heart             = Block("专心致志", 2);
        Quick             = Block("快速改革", 1);
        Finishers         = Block("一下做完", 3);
        MiracleLeft       = Block("奇迹之材次数", MAX_CHARGES + 1);
        SteadyLeft        = Block("宇宙稳手次数", MAX_CHARGES + 1);
        SteadyHand        = Block("宇宙稳手", 6);
        Odds              = Block("球色概率", 11);
        StrongGood        = Block("高品质加强", 1);
        Unlocks           = Block("等级", UnlockLevels.Length);
        Layout            = [.. layout];
        Size              = n;
    }

    public static int EncodeCraft(CraftSpec spec, Span<int> index, Span<float> weight)
    {
        var n = 0;
        MaxDurability.Add(spec.MaxDurability, index, weight, ref n);
        for (var c = 0; c < spec.ConditionOdds.Length; c++)
        {
            if (spec.ConditionOdds[c] > 0)
            {
                index[n]    = Odds + c;
                weight[n++] = (float)spec.ConditionOdds[c] * ODDS_SCALE;
            }
        }

        if (spec.GoodMultiplier > 1.6f)
        {
            index[n]    = StrongGood;
            weight[n++] = 1f;
        }

        for (var i = 0; i < UnlockLevels.Length && spec.Level >= UnlockLevels[i]; i++)
        {
            if (UnlockLevels[i] == ManipulationLevel && !spec.ManipulationUnlocked)
                continue;
            index[n]    = Unlocks + i;
            weight[n++] = 1f;
        }

        return n;
    }

    public static int Encode(CraftSpec spec, in CraftState after, Span<int> index, Span<float> weight)
    {
        var n = 0;
        var left = spec.MaxProgress - after.Progress;
        Quality.Add(Math.Max(0, spec.MinimumQuality - after.Quality) / (float)Math.Max(1, spec.BaseQuality), index, weight, ref n);
        Progress.Add(left / (float)Math.Max(1, spec.BaseProgress), index, weight, ref n);
        Durability.Add(after.Durability, index, weight, ref n);
        CP.Add(after.CP, index, weight, ref n);

        void On(int slot, Span<int> idx, Span<float> w)
        {
            idx[n] = slot;
            w[n++] = 1f;
        }

        On(InnerQuiet + after.InnerQuiet, index, weight);
        On(StridesInnovation + (after.GreatStrides * 7) + after.Innovation, index, weight);
        On(WasteNot + after.WasteNot, index, weight);
        On(Manipulation + after.Manipulation, index, weight);
        On(Veneration + after.Veneration, index, weight);
        On(MuscleMemory + after.MuscleMemory, index, weight);
        On(Combos + (int)after.Combo, index, weight);
        if (after.FinalAppraisal > 0) On(FinalAppraisal + (after.FinalAppraisal > 1 ? 1 : 0), index, weight);
        if (after.Expedience > 0) On(Expedience, index, weight);
        if (after.TrainedPerfectionReady) On(Perfection, index, weight);
        if (after.TrainedPerfectionActive) On(Perfection + 1, index, weight);
        if (after.Condition == CraftCondition.Sturdy) On(NextSturdy, index, weight);
        if (after.Condition == CraftCondition.Good) On(NextGood, index, weight);
        if (after.Condition == CraftCondition.Poor) On(NextPoor, index, weight);
        if (after.Condition == CraftPlanner.CERTAINLY_NORMAL) On(NextNormal, index, weight);
        if (after.CarefulObservationLeft > 0) On(Observations + after.CarefulObservationLeft, index, weight);
        if (after.HeartAndSoulReady) On(Heart, index, weight);
        if (after.HeartAndSoulActive) On(Heart + 1, index, weight);
        if (after.QuickInnovationLeft > 0) On(Quick, index, weight);
        if (after.MaterialMiracleLeft > 0) On(MiracleLeft + Math.Min(MAX_CHARGES, (int)after.MaterialMiracleLeft), index, weight);
        if (after.SteadyHandLeft > 0) On(SteadyLeft + Math.Min(MAX_CHARGES, (int)after.SteadyHandLeft), index, weight);
        // 网络训练时稳手上限为 3 次，长持续触发的 4~5 次按 3 次编码。
        if (after.SteadyHand > 0) On(SteadyHand + Math.Min(3, (int)after.SteadyHand), index, weight);
        if (after.MaterialMiracleMs > 0) Miracle.Add(after.MaterialMiracleMs / 1250f, index, weight, ref n);

        if (left * 100L <= spec.BaseProgress * 120L) On(Finishers, index, weight);
        else if (left * 100L <= spec.BaseProgress * 180L) On(Finishers + 1, index, weight);
        else if (left * 100L <= spec.BaseProgress * 360L) On(Finishers + 2, index, weight);

        return n;
    }

    private sealed class Scale
    {
        private readonly float[] knots;
        private readonly float[] inverse;
        private readonly byte[]  bucket;
        private readonly float   perUnit;
        private readonly int     offset;

        public Scale(ref int currentOffset, float perUnit, params (float To, float Step)[] segments)
        {
            var list = new List<float> { 0f };
            foreach (var (to, step) in segments)
            {
                while (list[^1] + step <= to + 1e-4f)
                    list.Add(list[^1] + step);
            }

            knots   = [.. list];
            inverse = [.. list.Zip(list.Skip(1), static (a, b) => 1f / (b - a))];
            this.perUnit = perUnit;
            var bucketCount = (int)Math.Round(list[^1] * perUnit);
            bucket = new byte[bucketCount];
            for (var i = 0; i < bucketCount; i++)
            {
                var probe = (i + 0.001f) / perUnit;
                bucket[i] = (byte)list.FindLastIndex(x => x <= probe);
            }

            offset        = currentOffset;
            currentOffset += knots.Length;
        }

        public void Add(float x, Span<int> index, Span<float> weight, ref int n)
        {
            var clamped = Math.Max(0f, x);
            var b = (int)(clamped * perUnit);
            if (b >= bucket.Length)
            {
                index[n]    = offset + knots.Length - 1;
                weight[n++] = 1f;
                return;
            }

            int i = bucket[b];
            var f = (clamped - knots[i]) * inverse[i];
            index[n]    = offset + i;
            weight[n++] = 1f - f;
            index[n]    = offset + i + 1;
            weight[n++] = f;
        }
    }
}
