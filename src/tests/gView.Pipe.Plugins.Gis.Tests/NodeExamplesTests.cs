using gView.Pipe.Abstraction.Nodes;
using System.Reflection;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>
/// The examples of the GIS nodes load, so the node reference and the Examples tab of Pipe show them. They aren't
/// run here: most need a data source, and the others are marked as not verified.
/// </summary>
public sealed class NodeExamplesTests
{
    static public TheoryData<string> NodeTypes()
    {
        var data = new TheoryData<string>();
        foreach (var type in typeof(GeometryNode).Assembly.GetTypes()
                     .Where(t => t.GetCustomAttribute<PipeNodeExamplesAttribute>() is not null && t.GetCustomAttribute<ObsoleteAttribute>() is null)
                     .OrderBy(t => t.Name))
        {
            data.Add(type.FullName!);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(NodeTypes))]
    public void ExamplesLoad(string nodeType)
    {
        var type = typeof(GeometryNode).Assembly.GetType(nodeType)!;

        var examples = PipeNodeExample.Load(type);

        Assert.NotEmpty(examples);
        Assert.All(examples, e => Assert.False(string.IsNullOrWhiteSpace(e.Title)));
    }

    [Fact]
    public void NewNodesHaveExamples()
    {
        Assert.NotEmpty(PipeNodeExample.Load(typeof(GeometryFieldsNode)));
        Assert.NotEmpty(PipeNodeExample.Load(typeof(ValidateGeometryNode)));
    }
}
