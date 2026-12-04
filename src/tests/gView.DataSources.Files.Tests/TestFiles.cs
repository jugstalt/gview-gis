using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;

namespace gView.DataSources.Files.Tests;

/// <summary>A temporary folder for the files of one test, deleted afterwards.</summary>
public sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gview-files-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name, string content, System.Text.Encoding? encoding = null)
    {
        var path = System.IO.Path.Combine(Path, name);
        System.IO.File.WriteAllText(path, content, encoding ?? new System.Text.UTF8Encoding(false));
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
        }
    }
}

static internal class TestFeatures
{
    public static Feature Feature(IGeometry? shape, params (string Name, object? Value)[] values)
    {
        var feature = new Feature { Shape = shape! };
        foreach (var (name, value) in values)
        {
            feature.Fields.Add(new FieldValue(name, value));
        }
        return feature;
    }

    public static FieldCollection Fields(params IField[] fields)
    {
        var collection = new FieldCollection();
        foreach (var field in fields)
        {
            collection.Add(field);
        }
        return collection;
    }

    public static FileClassInfo Class(this FileScan scan, string name) => scan.Classes.Single(c => c.Name == name);

    public static IField Field(this FileClassInfo info, string name) => info.Fields.FindField(name) ?? throw new Xunit.Sdk.XunitException($"no field {name}");
}
