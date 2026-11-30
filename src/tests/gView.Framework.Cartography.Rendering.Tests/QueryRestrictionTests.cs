using gView.Framework.Cartography.Rendering.Abstractions;
using gView.Framework.Cartography.Rendering.QueryRestrictions;
using gView.Framework.Core.Carto;
using gView.Framework.Core.Data;
using gView.Framework.Data;
using gView.Framework.Data.Filters;
using gView.Framework.Symbology;

namespace gView.Framework.Cartography.Rendering.Tests;

public class QueryRestrictionTests
{
    private static FeatureLayer Layer() => new(new FakeFeatureClass(
        ("OBJECTID", FieldType.ID),
        ("KATEG", FieldType.String),
        ("KLASSE", FieldType.integer),
        ("BREITE", FieldType.Double),
        ("SHAPE", FieldType.Shape)));

    private static ValueMapRenderer ValueMap(string field, bool queryOnly, params string[] keys)
    {
        var renderer = new ValueMapRenderer { ValueField = field, QueryOnlyClassValues = queryOnly };
        foreach (var key in keys)
        {
            renderer[key] = new SimpleLineSymbol();
        }
        return renderer;
    }

    #region Value Map

    [Fact]
    public void ValueMap_OptionOff_NoRestriction()
    {
        var layer = Layer();
        Assert.True(ValueMap("KATEG", false, "A", "B").GetQueryRestriction(layer, 1000).IsAllFeatures);
    }

    [Fact]
    public void ValueMap_TextField_InListWithEscapedQuotes()
    {
        var restriction = ValueMap("KATEG", true, "A", "B", "O'Brien").GetQueryRestriction(Layer(), 1000);

        Assert.Equal("KATEG IN ('A','B','O''Brien')", restriction!.WhereClause);
    }

    [Fact]
    public void ValueMap_SingleValue_Equals()
    {
        Assert.Equal("KATEG = 'A'", ValueMap("KATEG", true, "A").GetQueryRestriction(Layer(), 1000).WhereClause);
    }

    [Fact]
    public void ValueMap_IntegerField_Unquoted_InvalidValue_NoRestriction()
    {
        var layer = Layer();

        Assert.Equal("KLASSE IN (1,2)", ValueMap("KLASSE", true, "1", "2").GetQueryRestriction(layer, 1000).WhereClause);
        Assert.True(ValueMap("KLASSE", true, "1", "x").GetQueryRestriction(layer, 1000).IsAllFeatures);
    }

    [Fact]
    public void ValueMap_Availability()
    {
        var layer = Layer();

        var allOther = ValueMap("KATEG", true, "A");
        allOther[null!] = new SimpleLineSymbol();

        Assert.Equal(QueryRestrictionAvailability.AllOtherValues, allOther.GetQueryRestrictionAvailability(layer));
        Assert.True(allOther.GetQueryRestriction(layer, 1000).IsAllFeatures);

        Assert.Equal(QueryRestrictionAvailability.FieldType, ValueMap("BREITE", true, "1.5").GetQueryRestrictionAvailability(layer));
        Assert.Equal(QueryRestrictionAvailability.NoValueField, ValueMap("MISSING", true, "A").GetQueryRestrictionAvailability(layer));
        Assert.Equal(QueryRestrictionAvailability.TooManyValues,
            ValueMap("KATEG", true, Enumerable.Range(0, QueryRestrictionBuilder.MaxValues + 1).Select(i => $"v{i}").ToArray())
                .GetQueryRestrictionAvailability(layer));
        Assert.Equal(QueryRestrictionAvailability.Available, ValueMap("KATEG", true, "A").GetQueryRestrictionAvailability(layer));
    }

    [Fact]
    public void ValueMap_OptionIsPersistedAndCloned()
    {
        var renderer = ValueMap("KATEG", true, "A");

        Assert.True(((ValueMapRenderer)renderer.Clone(new Core.Common.CloneOptions(null!, false))).QueryOnlyClassValues);

        // FakePersistStream can't replay repeated keys (the class loop of Load), so only the saved value is checked
        var stream = new FakePersistStream();
        renderer.Save(stream);
        Assert.Equal(true, stream.Load("queryOnlyClassValues", false));

        var off = new FakePersistStream();
        ValueMap("KATEG", false, "A").Save(off);
        Assert.Null(off.Load("queryOnlyClassValues"));
    }

    #endregion

    #region Quantity

    [Fact]
    public void Quantity_Ranges_BothEndsIncluded_InvariantNumbers()
    {
        var renderer = new QuantityRenderer { ValueField = "BREITE", QueryOnlyClassValues = true };
        renderer.AddClass(new QuantityRenderer.QuantityClass(0, 2.5, new SimpleLineSymbol()));
        renderer.AddClass(new QuantityRenderer.QuantityClass(5, 10, new SimpleLineSymbol()));

        Assert.Equal("(BREITE >= 0 AND BREITE <= 2.5) OR (BREITE >= 5 AND BREITE <= 10)",
            renderer.GetQueryRestriction(Layer(), 1000).WhereClause);
    }

    [Fact]
    public void Quantity_DefaultSymbol_NoRestriction()
    {
        var renderer = new QuantityRenderer { ValueField = "BREITE", QueryOnlyClassValues = true, DefaultSymbol = new SimpleLineSymbol() };
        renderer.AddClass(new QuantityRenderer.QuantityClass(0, 2.5, new SimpleLineSymbol()));

        Assert.Equal(QueryRestrictionAvailability.AllOtherValues, renderer.GetQueryRestrictionAvailability(Layer()));
        Assert.True(renderer.GetQueryRestriction(Layer(), 1000).IsAllFeatures);
    }

    #endregion

    #region Groups

    private static ScaleDependentRenderer ScaleGroup(params (IFeatureRenderer renderer, double min, double max)[] items)
    {
        var group = new ScaleDependentRenderer();
        foreach (var (renderer, min, max) in items)
        {
            var item = group.RendererItems.Create(renderer);
            ((IScaledependent)item).MinimumScale = min;
            ((IScaledependent)item).MaximumScale = max;
            group.RendererItems.Add(item);
        }
        return group;
    }

    [Fact]
    public void ScaleDependent_OnlyTheActiveLevelRestricts()
    {
        // 1:1 Mio without Gemeindestraßen (L), the large scales with all classes
        var group = ScaleGroup(
            (ValueMap("KATEG", true, "A", "B"), 707107, 0),
            (ValueMap("KATEG", true, "A", "B", "L"), 0, 707107));

        var layer = Layer();

        Assert.Equal("KATEG IN ('A','B')", group.GetQueryRestriction(layer, 1000000).WhereClause);
        Assert.Equal("KATEG IN ('A','B','L')", group.GetQueryRestriction(layer, 25000).WhereClause);
    }

    [Fact]
    public void ScaleDependent_ActiveItemsAreOrCombined_UnrestrictedItemLifts()
    {
        var layer = Layer();

        var or = ScaleGroup(
            (ValueMap("KATEG", true, "A"), 0, 0),
            (ValueMap("KLASSE", true, "1"), 0, 0));
        Assert.Equal("(KATEG = 'A') OR (KLASSE = 1)", or.GetQueryRestriction(layer, 1000).WhereClause);

        var lifted = ScaleGroup(
            (ValueMap("KATEG", true, "A"), 0, 0),
            (new SimpleRenderer { Symbol = new SimpleLineSymbol() }, 0, 0));
        Assert.True(lifted.GetQueryRestriction(layer, 1000).IsAllFeatures);
    }

    [Fact]
    public void ScaleDependent_NoActiveItem_Nothing()
    {
        var group = ScaleGroup((ValueMap("KATEG", true, "A"), 0, 5000));

        Assert.True(group.GetQueryRestriction(Layer(), 100000).IsNoFeatures);
    }

    [Fact]
    public void FeatureGroup_OrOfAllItems()
    {
        var group = new FeatureGroupRenderer();
        group.RendererItems.Add(group.RendererItems.Create(ValueMap("KATEG", true, "A")));
        group.RendererItems.Add(group.RendererItems.Create(ValueMap("KATEG", true, "B")));

        Assert.Equal("(KATEG = 'A') OR (KATEG = 'B')", group.GetQueryRestriction(Layer(), 1000).WhereClause);
    }

    #endregion

    #region Labels follow the feature renderer

    private static Feature Road(string kateg)
    {
        var feature = new Feature();
        feature.Fields.Add(new FieldValue("KATEG", kateg));
        feature.Fields.Add(new FieldValue("NAME", $"Road {kateg}"));
        return feature;
    }

    private static Display DisplayAt(double scale)
    {
        var display = new Display(null) { MapUnits = GeoUnits.Meters };
        display.MapScale = scale;
        return display;
    }

    [Fact]
    public void DrawsFeature_ValueMap_ClassOrAllOther()
    {
        var valueMap = ValueMap("KATEG", false, "A", "B");

        Assert.True(valueMap.DrawsFeature(Road("A"), 1000));
        Assert.False(valueMap.DrawsFeature(Road("L"), 1000));

        valueMap[null!] = new SimpleLineSymbol();
        Assert.True(valueMap.DrawsFeature(Road("L"), 1000));
    }

    [Fact]
    public void DrawsFeature_ScaleDependent_ActiveLevelOnly()
    {
        var group = ScaleGroup(
            (ValueMap("KATEG", false, "A", "B"), 707107, 0),
            (ValueMap("KATEG", false, "A", "B", "L"), 0, 707107));

        Assert.False(group.DrawsFeature(Road("L"), 1000000));
        Assert.True(group.DrawsFeature(Road("L"), 25000));
    }

    [Fact]
    public void LabelOnlyDrawnFeatures_SkipsFeaturesTheFeatureRendererLeavesOut()
    {
        var layer = Layer();
        layer.FeatureRenderer = ScaleGroup(
            (ValueMap("KATEG", true, "A", "B"), 707107, 0),
            (ValueMap("KATEG", true, "A", "B", "L"), 0, 707107));

        var labels = new SimpleLabelRenderer { FieldName = "NAME", LabelOnlyDrawnFeatures = true };
        var display = DisplayAt(1000000);
        var filter = new QueryFilter();
        labels.PrepareQueryFilter(display, layer, filter);

        Assert.Contains("KATEG", filter.SubFields);                   // field of the feature renderer is queried
        Assert.True(labels.LabelsFeature(display, Road("A")));
        Assert.False(labels.LabelsFeature(display, Road("L")));

        // the label query keeps the restriction of the feature renderer
        Assert.Equal("KATEG IN ('A','B')", labels.GetQueryRestriction(layer, 1000000).WhereClause);
        Assert.Equal("KATEG IN ('A','B')",
            QueryRestriction.ForRenderers(layer, 1000000, [layer.FeatureRenderer, labels]).WhereClause);
    }

    [Fact]
    public void LabelOnlyDrawnFeatures_Off_LabelsEverything()
    {
        var layer = Layer();
        layer.FeatureRenderer = ValueMap("KATEG", true, "A");

        var labels = new SimpleLabelRenderer { FieldName = "NAME" };
        var display = DisplayAt(1000);
        labels.PrepareQueryFilter(display, layer, new QueryFilter());

        Assert.True(labels.LabelsFeature(display, Road("L")));
        Assert.True(labels.GetQueryRestriction(layer, 1000).IsAllFeatures);
    }

    [Fact]
    public void LabelOnlyDrawnFeatures_IsPersistedAndCloned()
    {
        var labels = new SimpleLabelRenderer { FieldName = "NAME", LabelOnlyDrawnFeatures = true };

        Assert.True(((SimpleLabelRenderer)labels.Clone(new Core.Common.CloneOptions(null!, false))).LabelOnlyDrawnFeatures);

        var stream = new FakePersistStream();
        labels.Save(stream);
        var loaded = new SimpleLabelRenderer();
        loaded.Load(stream);
        Assert.True(loaded.LabelOnlyDrawnFeatures);
    }

    #endregion

    #region Shared query (features + labels)

    [Fact]
    public void ForRenderers_LabelWithoutRestriction_LiftsFeatureRestriction()
    {
        var layer = Layer();
        var valueMap = ValueMap("KATEG", true, "A");

        Assert.Equal("KATEG = 'A'", QueryRestriction.ForRenderers(layer, 1000, [valueMap, null]).WhereClause);
        Assert.True(QueryRestriction.ForRenderers(layer, 1000, [valueMap, new SimpleLabelRenderer()]).IsAllFeatures);
        Assert.True(QueryRestriction.ForRenderers(layer, 1000, [null, null]).IsAllFeatures);
    }

    [Fact]
    public void ForRenderers_LabelGroupWithoutActiveItem_DoesNotLift()
    {
        var layer = Layer();
        var labels = new ScaleDependentLabelRenderer();
        var item = labels.RendererItems.Create(new SimpleLabelRenderer());
        ((IScaledependent)item).MaximumScale = 5000;   // labels only up to 1:5000
        labels.RendererItems.Add(item);

        Assert.Equal("KATEG = 'A'",
            QueryRestriction.ForRenderers(layer, 1000000, [ValueMap("KATEG", true, "A"), labels]).WhereClause);
        Assert.True(QueryRestriction.ForRenderers(layer, 1000, [ValueMap("KATEG", true, "A"), labels]).IsAllFeatures);
    }

    [Fact]
    public void Combine_WithLayerFilter()
    {
        var restriction = QueryRestriction.Where("KATEG = 'A'");

        Assert.Equal("KATEG = 'A'", restriction.Combine(null));
        Assert.Equal("(STATUS = 1) AND (KATEG = 'A')", restriction.Combine("STATUS = 1"));
    }

    #endregion

    #region Field names

    [Theory]
    [InlineData("KATEG", SqlDialect.Unknown, "KATEG = 'A'")]
    [InlineData("kateg", SqlDialect.PostgreSql, "kateg = 'A'")]
    [InlineData("Kateg", SqlDialect.PostgreSql, "\"Kateg\" = 'A'")]
    [InlineData("Kateg", SqlDialect.SqlServer, "Kateg = 'A'")]
    [InlineData("Kat eg", SqlDialect.SqlServer, "[Kat eg] = 'A'")]
    [InlineData("Kat\"eg", SqlDialect.SQLite, "\"Kat\"\"eg\" = 'A'")]
    public void InList_FieldName_QuotedWhereTheDialectNeedsIt(string name, SqlDialect dialect, string expected)
    {
        var restriction = QueryRestrictionBuilder.InList(new Field(name, FieldType.String), ["A"], dialect);

        Assert.Equal(expected, restriction.WhereClause);
    }

    [Fact]
    public void InListAndRanges_NotPlainFieldNameWithUnknownDialect_NoRestriction()
    {
        Assert.True(QueryRestrictionBuilder.InList(new Field("Kat eg", FieldType.String), ["A"]).IsAllFeatures);
        Assert.True(QueryRestrictionBuilder.Ranges(new Field("1wert", FieldType.Double), [(0, 1)]).IsAllFeatures);
    }

    #endregion
}
