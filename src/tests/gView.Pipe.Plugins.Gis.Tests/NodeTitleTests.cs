using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.Tests;

public class NodeTitleTests
{
    static private JsonObject Parameters(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Feature_class_node_is_named_after_feature_class_and_operation()
    {
        var node = new FeatureClassNode();

        Assert.Equal("BEN_DISSOLVED (Create if not exists)", node.GetTitle(Parameters("""{"featureClass":"BEN_DISSOLVED","operation":"createIfNotExists"}""")));
        Assert.Equal("lines (Truncate)", node.GetTitle(Parameters("""{"featureClass":"lines","operation":"truncate"}""")));
        Assert.Equal("List feature classes", node.GetTitle(Parameters("""{"operation":"list"}""")));
        Assert.Null(node.GetTitle(Parameters("""{"operation":"describe","featureClass":""}""")));
    }

    [Fact]
    public void Read_write_and_copy_nodes_have_titles()
    {
        Assert.Equal("lv_lines (Read)", new ReadFeaturesNode().GetTitle(Parameters("""{"featureClass":"lv_lines"}""")));
        Assert.Equal("lv_lines (Insert)", new WriteFeaturesNode().GetTitle(Parameters("""{"featureClass":"lv_lines"}""")));
        Assert.Equal("lv_lines → copy (Replace)", new CopyFeatureClassNode().GetTitle(Parameters("""{"sourceFeatureClass":"lv_lines","targetFeatureClass":"copy","mode":"replace"}""")));
        Assert.Equal("lv_lines → lv_lines (Create)", new CopyFeatureClassNode().GetTitle(Parameters("""{"sourceFeatureClass":"lv_lines"}""")));
    }
}
