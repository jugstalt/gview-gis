using gView.Framework.Cartography.Rendering.Abstractions;
using gView.Framework.Cartography.Rendering.TileScales;
using gView.Framework.Core.Carto;
using gView.Framework.Symbology;

namespace gView.Framework.Cartography.Rendering.Tests;

public class TileScaleRendererPlanTests
{
    private static readonly double[] Ortsplan = MapTileScales.OrtsplanPreset;

    private static SimpleRenderer NewSimpleRenderer() => new() { Symbol = new SimpleLineSymbol() };

    private static (double min, double max, double tileScale)[] Ranges(IRenderer renderer)
        => ((IGroupRenderer)renderer).RendererItems
            .Select(i => (((IScaledependent)i).MinimumScale, ((IScaledependent)i).MaximumScale, ((ITileScaleItem)i).TileScale))
            .ToArray();

    private static IRendererGroupItem AddItem(IGroupRenderer group, IRenderer renderer, double min, double max, double tileScale = 0)
    {
        var item = group.RendererItems.Create(renderer);
        ((IScaledependent)item).MinimumScale = min;
        ((IScaledependent)item).MaximumScale = max;
        ((ITileScaleItem)item).TileScale = tileScale;
        group.RendererItems.Add(item);
        return item;
    }

    #region Levels

    [Fact]
    public void Levels_BoundariesAreGeometricMeans_OuterLevelsOpen()
    {
        var levels = TileScaleLevel.Create([2500, 1000, 5000]);

        Assert.Equal([1000, 2500, 5000], levels.Select(l => l.Scale));

        Assert.Equal(0, levels[0].MinimumScale);
        Assert.Equal(1581, levels[0].MaximumScale);   // sqrt(1000*2500) = 1581.14
        Assert.Equal(1581, levels[1].MinimumScale);
        Assert.Equal(3536, levels[1].MaximumScale);   // sqrt(2500*5000) = 3535.53
        Assert.Equal(3536, levels[2].MinimumScale);
        Assert.Equal(0, levels[2].MaximumScale);
    }

    [Fact]
    public void Levels_EachTileScaleIsInsideItsOwnRangeOnly()
    {
        var levels = TileScaleLevel.Create(Ortsplan);

        foreach (var level in levels)
        {
            Assert.Same(level, Assert.Single(levels, l => level.IsInside(l.MinimumScale, l.MaximumScale)));
        }
    }

    #endregion

    #region Conversion

    [Fact]
    public void Convert_SimpleRenderer_CreatesOneCopyPerLevel()
    {
        var simple = NewSimpleRenderer();

        var plan = TileScaleRendererPlan.Create(simple, [1000, 2500, 5000]);
        var result = plan.Build();

        Assert.True(plan.IsConversion);
        var group = Assert.IsType<ScaleDependentRenderer>(result);
        var items = group.RendererItems.ToArray();
        Assert.Equal(3, items.Length);
        Assert.All(items, i => Assert.IsType<SimpleRenderer>(i.Renderer));
        Assert.All(items, i => Assert.NotSame(simple, i.Renderer));
        Assert.Equal(3, items.Select(i => i.Renderer).Distinct().Count());

        Assert.Equal(
            [(3536.0, 0.0, 5000.0), (1581.0, 3536.0, 2500.0), (0.0, 1581.0, 1000.0)],
            Ranges(result));
    }

    [Fact]
    public void Convert_LabelRenderer_CreatesScaleDependentLabelRenderer()
    {
        var plan = TileScaleRendererPlan.Create(new SimpleLabelRenderer(), [1000, 2500]);

        var result = Assert.IsType<ScaleDependentLabelRenderer>(plan.Build());
        Assert.Equal(2, result.RendererItems.Count);
        Assert.All(result.RendererItems, i => Assert.IsType<SimpleLabelRenderer>(i.Renderer));
    }

    [Fact]
    public void Convert_OnlyLevelsInsideLayerVisibility()
    {
        // layer visible from 1:1000 to 1:25000
        var plan = TileScaleRendererPlan.Create(NewSimpleRenderer(), Ortsplan, 1000, 25000);

        Assert.Equal(
            [25000, 10000, 5000, 2500, 1000],
            plan.Entries.Where(e => e.Status == TileScalePlanStatus.New).Select(e => e.Level!.Scale));
        Assert.Equal(5, plan.Entries.Count(e => e.Status == TileScalePlanStatus.OutsideVisibility));
        Assert.Equal(5, ((IGroupRenderer)plan.Build()).RendererItems.Count);
    }

    #endregion

    #region Sync

    [Fact]
    public void Sync_AlreadyFitting_IsUnchanged()
    {
        var converted = TileScaleRendererPlan.Create(NewSimpleRenderer(), [1000, 2500, 5000]).Build();

        var plan = TileScaleRendererPlan.Create(converted, [1000, 2500, 5000]);

        Assert.False(plan.IsConversion);
        Assert.False(plan.HasChanges);
        Assert.All(plan.Entries, e => Assert.Equal(TileScalePlanStatus.Unchanged, e.Status));
    }

    [Fact]
    public void Sync_InsertedLevel_CopiesNearestLevel_AndAdjustsNeighbours()
    {
        var group = new ScaleDependentRenderer();
        var r1000 = NewSimpleRenderer();
        var r10000 = NewSimpleRenderer();
        AddItem(group, r1000, 0, 3162, 1000);       // sqrt(1000*10000)
        AddItem(group, r10000, 3162, 0, 10000);

        var plan = TileScaleRendererPlan.Create(group, [1000, 2500, 10000]);

        var newEntry = Assert.Single(plan.Entries, e => e.Status == TileScalePlanStatus.New);
        Assert.Equal(2500, newEntry.Level!.Scale);
        Assert.Equal(1000, newEntry.SourceLevel!.Scale);  // log-nearer to 2500 than 10000
        Assert.Equal(2, plan.Entries.Count(e => e.Status == TileScalePlanStatus.Adjusted));

        var result = plan.Build();
        Assert.Equal(
            [(0.0, 1581.0, 1000.0), (5000.0, 0.0, 10000.0), (1581.0, 5000.0, 2500.0)],
            Ranges(result));

        // the source group is not modified
        Assert.Equal([(0.0, 3162.0, 1000.0), (3162.0, 0.0, 10000.0)], Ranges(group));
    }

    [Fact]
    public void Sync_LegacyItemsWithoutTileScale_AreMatchedByRange()
    {
        var group = new ScaleDependentRenderer();
        AddItem(group, NewSimpleRenderer(), 0, 1500);
        AddItem(group, NewSimpleRenderer(), 1500, 4000);
        AddItem(group, NewSimpleRenderer(), 4000, 0);

        var plan = TileScaleRendererPlan.Create(group, [1000, 2500, 5000]);

        Assert.Equal(
            [5000, 2500, 1000],
            plan.Entries.Select(e => e.Level!.Scale));
        Assert.All(plan.Entries, e => Assert.Equal(TileScalePlanStatus.Adjusted, e.Status));
        Assert.Equal(
            [(0.0, 1581.0, 1000.0), (1581.0, 3536.0, 2500.0), (3536.0, 0.0, 5000.0)],
            Ranges(plan.Build()));
    }

    [Fact]
    public void Sync_ItemSpanningSeveralLevels_IsMatchedToLevelNearestToItsCenter()
    {
        var group = new ScaleDependentRenderer();
        AddItem(group, NewSimpleRenderer(), 1000, 10000);   // center sqrt(1000*10000) = 3162

        var plan = TileScaleRendererPlan.Create(group, [1000, 2500, 5000, 10000]);

        var matched = Assert.Single(plan.Entries, e => e.Status == TileScalePlanStatus.Adjusted);
        Assert.Equal(2500, matched.Level!.Scale);
        Assert.Equal(3, plan.Entries.Count(e => e.Status == TileScalePlanStatus.New));
    }

    [Fact]
    public void Sync_UnboundedItem_IsUnmatchedAndKept()
    {
        var group = new ScaleDependentRenderer();
        AddItem(group, NewSimpleRenderer(), 0, 0);
        AddItem(group, NewSimpleRenderer(), 0, 0, 2500);

        var plan = TileScaleRendererPlan.Create(group, [1000, 2500]);

        var unmatched = Assert.Single(plan.Entries, e => e.Status == TileScalePlanStatus.Unmatched);
        Assert.Null(unmatched.Level);

        var result = plan.Build();
        Assert.Equal(3, ((IGroupRenderer)result).RendererItems.Count);
        Assert.Contains((0.0, 0.0, 0.0), Ranges(result));
    }

    [Fact]
    public void Sync_SeveralItemsPerLevel_AreAllCopiedToNewLevel()
    {
        var group = new ScaleDependentLabelRenderer();
        AddItem(group, new SimpleLabelRenderer(), 0, 0, 1000);
        AddItem(group, new SimpleLabelRenderer(), 0, 0, 1000);

        var plan = TileScaleRendererPlan.Create(group, [1000, 2500]);

        var newEntries = plan.Entries.Where(e => e.Status == TileScalePlanStatus.New).ToArray();
        Assert.Equal(2, newEntries.Length);
        Assert.All(newEntries, e => Assert.Equal(2500, e.Level!.Scale));
        Assert.Equal(4, ((IGroupRenderer)plan.Build()).RendererItems.Count);
    }

    [Fact]
    public void Sync_EmptyGroup_HasNoSource()
    {
        var plan = TileScaleRendererPlan.Create(new ScaleDependentRenderer(), [1000, 2500]);

        Assert.All(plan.Entries, e => Assert.Equal(TileScalePlanStatus.NoSource, e.Status));
        Assert.False(plan.HasChanges);
    }

    [Fact]
    public void Clone_KeepsTileScale()
    {
        var converted = TileScaleRendererPlan.Create(NewSimpleRenderer(), [1000, 2500]).Build();

        Assert.Equal(Ranges(converted), Ranges((IRenderer)converted.Clone()));
    }

    #endregion

    #region Layer plans (many layers at once)

    [Fact]
    public void LayerPlan_ConvertsFeatureAndLabelRenderer_RespectingLabelScales()
    {
        var layer = new gView.Framework.Data.FeatureLayer()
        {
            FeatureRenderer = NewSimpleRenderer(),
            LabelRenderer = new SimpleLabelRenderer(),
            MaximumLabelScale = 2500
        };

        var plan = TileScaleLayerPlan.Create(layer, [1000, 2500, 5000]);

        Assert.Equal("convert: 3 levels", plan.FeaturePlan!.Summary);
        Assert.Equal("convert: 2 levels", plan.LabelPlan!.Summary);
        Assert.True(plan.HasChanges(features: false, labels: true));

        Assert.True(plan.Apply(features: true, labels: false));
        Assert.IsType<ScaleDependentRenderer>(layer.FeatureRenderer);
        Assert.IsType<SimpleLabelRenderer>(layer.LabelRenderer);   // labels not selected

        var again = TileScaleLayerPlan.Create(layer, [1000, 2500, 5000]);
        Assert.Equal("up to date", again.FeaturePlan!.Summary);
        Assert.False(again.HasChanges(features: true, labels: false));
    }

    [Fact]
    public void LayerPlan_WithoutRenderers_HasNoPlans()
    {
        var plan = TileScaleLayerPlan.Create(new gView.Framework.Data.FeatureLayer(), [1000]);

        Assert.Null(plan.FeaturePlan);
        Assert.Null(plan.LabelPlan);
        Assert.False(plan.Apply(true, true));
    }

    [Fact]
    public void Summary_Sync_ListsCounts()
    {
        var group = new ScaleDependentRenderer();
        AddItem(group, NewSimpleRenderer(), 0, 0, 1000);
        AddItem(group, NewSimpleRenderer(), 0, 0);

        var plan = TileScaleRendererPlan.Create(group, [1000, 2500]);

        Assert.Equal("sync: 1 new, 1 adjusted, 1 unmatched", plan.Summary);
    }

    [Fact]
    public void Summary_NotVisible()
    {
        var plan = TileScaleRendererPlan.Create(NewSimpleRenderer(), [1000, 2500], 10000, 0);

        Assert.Equal("not visible at any tile scale", plan.Summary);
        Assert.False(plan.HasChanges);
    }

    #endregion

    #region MapTileScales

    [Theory]
    [InlineData("1000\n2500\r\n5000", new double[] { 5000, 2500, 1000 })]
    [InlineData("1:25.000; 1:1.000.000", new double[] { 1000000, 25000 })]
    [InlineData("25'000, 25 000, 25000", new double[] { 25000 })]
    [InlineData("1066.364", new double[] { 1066.364 })]
    public void MapTileScales_Parse(string text, double[] expected)
    {
        var scales = MapTileScales.Parse(text, out var invalid);

        Assert.Equal(expected, scales);
        Assert.Empty(invalid);
    }

    [Fact]
    public void MapTileScales_Parse_ReportsInvalidTokens()
    {
        var scales = MapTileScales.Parse("1000\nabc\n-5", out var invalid);

        Assert.Equal([1000], scales);
        Assert.Equal(["abc", "-5"], invalid);
    }

    [Fact]
    public void Map_TileScales_AreNormalizedAndCloned()
    {
        var map = new Map { TileScales = [1000, 5000, 1000, -1], SnapToTileScales = true };

        Assert.Equal([5000, 1000], map.TileScales);
        var clone = (Map)map.Clone();
        Assert.Equal([5000, 1000], clone.TileScales);
        Assert.True(clone.SnapToTileScales);
    }

    [Theory]
    [InlineData(1414.0, 1000.0, 2500.0)]      // zoomed out from 1:1000 → next level out
    [InlineData(1768.0, 2500.0, 1000.0)]      // zoomed in from 1:2500 → next level in
    [InlineData(3000.0, null, 5000.0)]      // no previous scale (scale set, first view) → next level out
    [InlineData(3000.0, 3000.0, 5000.0)]      // pan / scale unchanged → next level out
    [InlineData(1005.0, 2500.0, null)]      // already a tile scale (within 1 %)
    [InlineData(9000.0, 5000.0, null)]      // zoomed out beyond the outermost level → free
    [InlineData(500.0, 1000.0, null)]       // zoomed in beyond the innermost level → free
    public void MapTileScales_SnapScale(double current, double? previous, double? expected)
    {
        Assert.Equal(expected, MapTileScales.SnapScale([1000, 2500, 5000], current, previous));
    }

    [Theory]
    [InlineData(1580, 1000)]
    [InlineData(1582, 2500)]
    [InlineData(100, 1000)]
    [InlineData(1e7, 5000)]
    public void MapTileScales_CurrentLevel_UsesGeometricMeanBoundaries(double scale, double expected)
    {
        Assert.Equal(expected, MapTileScales.CurrentLevel([1000, 2500, 5000], scale));
    }

    #endregion
}
