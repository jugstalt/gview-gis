using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Plugins.Gis.FeatureSets;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Path = System.IO.Path;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>Files as data sources of Read, Write and Copy (ADR 0010): attachments in, new files out.</summary>
public sealed class FileSourceTests : IDisposable
{
    private readonly TestBinaryStore _store = new();
    private readonly Dictionary<string, object> _credentials = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gview-pipe-gis-tests", Guid.NewGuid().ToString("N"));

    public FileSourceTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static private PipeItem Stop(string name, int count, double share, bool open, double x, double y)
        => new(new JsonObject
        {
            ["type"] = "Feature",
            ["srs"] = 4326,
            ["geometry"] = new JsonObject { ["type"] = "Point", ["coordinates"] = new JsonArray(x, y) },
            ["properties"] = new JsonObject { ["name"] = name, ["count"] = count, ["share"] = share, ["open"] = open }
        });

    static private PipeItem[] Stops() =>
    [
        Stop("Main station", 12, 0.5, true, 16.37, 48.21),
        Stop("Harbour", 3, 1.25, false, 16.40, 48.22),
        Stop("Airport", 7, 2, true, 16.56, 48.11)
    ];

    private async Task<PipeItem> AttachAsync(string fileName, byte[] content)
    {
        var item = new PipeItem(new JsonObject { ["fileName"] = fileName });
        item.Binary["data"] = await _store.StoreAsync(new MemoryStream(content), fileName, "application/octet-stream");
        return item;
    }

    private const string GeoJson = """
        { "type": "FeatureCollection", "features": [
          { "type": "Feature", "geometry": { "type": "Point", "coordinates": [ 16.37, 48.21 ] }, "properties": { "name": "A", "rank": 1 } },
          { "type": "Feature", "geometry": { "type": "Point", "coordinates": [ 16.40, 48.22 ] }, "properties": { "name": "B", "rank": 2 } } ] }
        """;

    private async Task<PipeItem> WriteFileAsync(object parameters, params PipeItem[] items)
        => Assert.Single(await FakeNodeContext.RunItemsAsync(new WriteFeaturesNode(), parameters, _credentials, _store, items));

    private Task<IReadOnlyList<PipeItem>> ReadFileAsync(PipeItem item, object? parameters = null)
        => FakeNodeContext.RunItemsAsync(new ReadFeaturesNode(), parameters ?? new { source = "file" }, _credentials, _store, item);

    #region Write and read back

    [Theory]
    [InlineData("stops.gpkg", "stops.gpkg")]
    [InlineData("stops.fdb", "stops.fdb")]
    [InlineData("stops.zip", "stops.zip")]
    [InlineData("stops.gml", "stops.zip")]
    [InlineData("stops.kml", "stops.kml")]
    [InlineData("stops.kmz", "stops.kmz")]
    public async Task A_written_file_is_attached_and_reads_back(string fileName, string attached)
    {
        var file = await WriteFileAsync(new { target = "file", fileName, featureClass = "stops" }, Stops());

        Assert.Equal(3, file.Json["written"]!.GetValue<long>());
        Assert.Equal(0, file.Json["failed"]!.GetValue<long>());
        Assert.Equal(attached, file.Json["fileName"]!.GetValue<string>());
        Assert.Equal(attached, file.Binary["data"].FileName);

        var features = await ReadFileAsync(file, new { source = "file", featureClass = "", orderBy = "" });
        Assert.Equal(3, features.Count);
        var names = features.Select(f => f.Json["properties"]!["name"]!.ToString()).Order().ToList();
        Assert.Equal(["Airport", "Harbour", "Main station"], names);
        var main = features.Single(f => f.Json["properties"]!["name"]!.ToString() == "Main station");
        // GML gives its values back as text
        Assert.Equal("12", main.Json["properties"]!["count"]!.ToString());
        Assert.Equal(16.37, main.Json["geometry"]!["coordinates"]![0]!.GetValue<double>(), 6);
    }

    [Fact]
    public async Task Without_a_feature_class_the_file_and_its_class_take_the_file_name()
    {
        var file = await WriteFileAsync(new { target = "file", fileName = "export.gpkg" }, Stops());

        Assert.Equal("export", file.Json["featureClass"]!.GetValue<string>());
        Assert.Equal("export.gpkg", file.Json["fileName"]!.GetValue<string>());
        Assert.Equal("application/geopackage+sqlite3", file.Binary["data"].MimeType);
    }

    [Fact]
    public async Task No_file_name_makes_a_geopackage_named_after_the_feature_class()
    {
        var file = await WriteFileAsync(new { target = "file", featureClass = "stops" }, Stops());

        Assert.Equal("stops.gpkg", file.Json["fileName"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_shape_zip_holds_the_files_of_the_shape()
    {
        var file = await WriteFileAsync(new { target = "file", fileName = "stops.zip" }, Stops());

        await using var stream = await _store.OpenReadAsync(file.Binary["data"]);
        using var zip = new ZipArchive(stream);
        var extensions = zip.Entries.Select(e => Path.GetExtension(e.Name).ToLowerInvariant()).ToHashSet();
        Assert.Contains(".shp", extensions);
        Assert.Contains(".shx", extensions);
        Assert.Contains(".dbf", extensions);
    }

    [Fact]
    public async Task A_record_set_is_written_into_a_file_and_read_as_one()
    {
        var set = Assert.Single(await FakeNodeContext.RunItemsAsync(new ReadFeaturesNode(), new { source = "file", output = "recordSet" }, _credentials, _store,
            await AttachAsync("stops.geojson", Encoding.UTF8.GetBytes(GeoJson))));
        Assert.Equal("RecordSet", set.Json["type"]!.GetValue<string>());
        Assert.Equal(2, set.Json["count"]!.GetValue<long>());

        var file = await WriteFileAsync(new { target = "file", fileName = "copy.gpkg" }, set);

        Assert.Equal(2, file.Json["written"]!.GetValue<long>());
        Assert.Equal(2, (await ReadFileAsync(file)).Count);
    }

    [Fact]
    public async Task A_schema_wins_over_the_guess()
    {
        var schema = new JsonObject
        {
            ["geometryType"] = "point",
            ["srs"] = 4326,
            ["fields"] = new JsonArray(new JsonObject { ["name"] = "name", ["type"] = "text", ["size"] = 40 }, new JsonObject { ["name"] = "code", ["type"] = "text", ["size"] = 10 })
        };
        var item = Stop("A", 1, 1, true, 16, 48);
        item.Json["properties"]!["code"] = "007";

        var file = await WriteFileAsync(new { target = "file", fileName = "codes.gpkg", schema }, item);

        var feature = Assert.Single(await ReadFileAsync(file));
        Assert.Equal("007", feature.Json["properties"]!["code"]!.GetValue<string>());
        Assert.Null(feature.Json["properties"]!["count"]);
    }

    #endregion

    #region Read

    [Fact]
    public async Task A_geojson_attachment_is_read_without_a_feature_class()
    {
        var features = await ReadFileAsync(await AttachAsync("stops.geojson", Encoding.UTF8.GetBytes(GeoJson)));

        Assert.Equal(["A", "B"], features.Select(f => f.Json["properties"]!["name"]!.ToString()).Order());
        Assert.All(features, f => Assert.Equal(4326, f.Json["srs"]!.GetValue<int>()));
    }

    [Fact]
    public async Task Features_of_a_geojson_taken_as_items_keep_their_numbers()
    {
        // what HTTP Request and Split Out on features give: the gView GeoJSON dataset itself has text fields only
        var features = JsonNode.Parse(GeoJson)!["features"]!.AsArray().Select(f => new PipeItem(f!.DeepClone().AsObject())).ToArray();

        var file = await WriteFileAsync(new { target = "file", fileName = "stops.gpkg" }, features);

        var b = (await ReadFileAsync(file)).Single(f => f.Json["properties"]!["name"]!.ToString() == "B");
        Assert.Equal(System.Text.Json.JsonValueKind.Number, b.Json["properties"]!["rank"]!.GetValueKind());
    }

    [Fact]
    public async Task A_zip_with_one_geojson_is_that_file()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("data/stops.geojson").Open());
            writer.Write(GeoJson);
        }

        Assert.Equal(2, (await ReadFileAsync(await AttachAsync("stops.zip", buffer.ToArray()))).Count);
    }

    [Fact]
    public async Task Each_item_reads_its_own_file()
    {
        var first = await WriteFileAsync(new { target = "file", fileName = "a.gpkg" }, Stops());
        var second = await WriteFileAsync(new { target = "file", fileName = "b.gpkg" }, Stops()[0]);

        var counts = await FakeNodeContext.RunItemsAsync(new ReadFeaturesNode(), new { source = "file", output = "count" }, _credentials, _store, first, second);

        Assert.Equal([3, 1], counts.Select(c => c.Json["count"]!.GetValue<int>()));
    }

    [Fact]
    public async Task Several_feature_classes_need_a_name_and_the_error_lists_them()
    {
        const string mixed = """
            { "type": "FeatureCollection", "features": [
              { "type": "Feature", "geometry": { "type": "Point", "coordinates": [ 16, 48 ] }, "properties": {} },
              { "type": "Feature", "geometry": { "type": "LineString", "coordinates": [ [ 16, 48 ], [ 17, 48 ] ] }, "properties": {} } ] }
            """;

        var error = await Assert.ThrowsAsync<PipeException>(async () => await ReadFileAsync(await AttachAsync("mixed.geojson", Encoding.UTF8.GetBytes(mixed))));

        Assert.Contains("2 feature classes", error.Message);
        Assert.Contains("mixed-point", error.Message);
    }

    [Fact]
    public async Task An_item_without_the_attachment_names_the_ones_it_has()
    {
        var item = await AttachAsync("stops.geojson", Encoding.UTF8.GetBytes(GeoJson));

        var error = await Assert.ThrowsAsync<PipeException>(() => ReadFileAsync(item, new { source = "file", attachment = "upload" }));

        Assert.Contains("no attachment 'upload'", error.Message);
        Assert.Contains("data", error.Message);
    }

    [Fact]
    public async Task A_file_is_not_read_on_demand()
    {
        var item = await AttachAsync("stops.geojson", Encoding.UTF8.GetBytes(GeoJson));

        var error = await Assert.ThrowsAsync<PipeException>(() => ReadFileAsync(item, new { source = "file", output = "recordSetOnDemand" }));

        Assert.Contains("Record set", error.Message);
    }

    [Fact]
    public async Task A_gml_file_without_its_schema_takes_the_types_from_the_values()
    {
        var gml = """
            <wfs:FeatureCollection xmlns:wfs="http://www.opengis.net/wfs/2.0" xmlns:gml="http://www.opengis.net/gml/3.2" xmlns:app="http://example.com/app">
              <wfs:member><app:parcels gml:id="p1"><app:nr>17</app:nr><app:code>007</app:code>
                <app:geom><gml:Point gml:id="g1"><gml:pos>10 20</gml:pos></gml:Point></app:geom></app:parcels></wfs:member>
            </wfs:FeatureCollection>
            """;

        var features = await ReadFileAsync(await AttachAsync("parcels.gml", Encoding.UTF8.GetBytes(gml)), new { source = "file", fileSrs = 31256 });

        var parcel = Assert.Single(features);
        Assert.Equal(17, parcel.Json["properties"]!["nr"]!.GetValue<long>());
        Assert.Equal("007", parcel.Json["properties"]!["code"]!.GetValue<string>());
        Assert.Equal(31256, parcel.Json["srs"]!.GetValue<int>());   // no srsName: File SRS
        Assert.Equal(10, parcel.Json["geometry"]!["coordinates"]![0]!.GetValue<double>());
    }

    [Fact]
    public async Task A_dxf_is_written_with_its_layers_and_read_with_the_file_srs()
    {
        var items = Stops();
        items[0].Json["properties"]!["layer"] = "Stations";
        var file = await WriteFileAsync(new { target = "file", fileName = "stops.dxf" }, items);
        Assert.Equal("stops.dxf", file.Binary["data"].FileName);
        Assert.Equal("image/vnd.dxf", file.Binary["data"].MimeType);

        var features = await ReadFileAsync(file, new { source = "file", featureClass = "points", fileSrs = 4326, orderBy = "" });

        Assert.Equal(3, features.Count);
        Assert.Equal(["Stations", "stops", "stops"], features.Select(f => f.Json["properties"]!["layer"]!.GetValue<string>()).Order());
        Assert.All(features, f => Assert.Equal(4326, f.Json["srs"]!.GetValue<int>()));
    }

    [Fact]
    public async Task A_dxf_without_file_srs_has_no_srs()
    {
        var file = await WriteFileAsync(new { target = "file", fileName = "stops.dxf" }, Stops());

        var features = await ReadFileAsync(file, new { source = "file", featureClass = "points", orderBy = "" });

        Assert.Equal(3, features.Count);
        Assert.All(features, f => Assert.Null(f.Json["srs"]));
    }

    [Fact]
    public async Task The_temp_folder_is_gone_when_the_node_ends()
    {
        var root = Path.Combine(GisTempFolder.Root, "test");
        await ReadFileAsync(await AttachAsync("stops.geojson", Encoding.UTF8.GetBytes(GeoJson)));
        await WriteFileAsync(new { target = "file", fileName = "stops.gpkg" }, Stops());

        Assert.False(Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any());
    }

    #endregion

    #region Write: what a file can't do

    [Fact]
    public async Task A_file_is_written_with_insert_only()
    {
        var error = await Assert.ThrowsAsync<PipeException>(() => WriteFileAsync(new { target = "file", fileName = "x.gpkg", mode = "update" }, Stops()));

        Assert.Contains("Insert", error.Message);
    }

    [Fact]
    public async Task Geojson_is_not_written()
    {
        var error = await Assert.ThrowsAsync<PipeException>(() => WriteFileAsync(new { target = "file", fileName = "x.geojson" }, Stops()));

        Assert.Contains("Convert to File", error.Message);
    }

    [Fact]
    public async Task Mixed_geometry_types_are_split_first()
    {
        var line = new PipeItem(JsonNode.Parse("""{ "type": "Feature", "geometry": { "type": "LineString", "coordinates": [ [ 16, 48 ], [ 17, 48 ] ] }, "properties": {} }""")!.AsObject());

        var error = await Assert.ThrowsAsync<PipeException>(() => WriteFileAsync(new { target = "file", fileName = "x.gpkg" }, Stops()[0], line));

        Assert.Contains("different geometry types", error.Message);
    }

    #endregion

    #region Copy

    [Fact]
    public async Task Copy_converts_a_geojson_into_a_geopackage()
    {
        var item = await AttachAsync("stops.geojson", Encoding.UTF8.GetBytes(GeoJson));

        var result = Assert.Single(await FakeNodeContext.RunItemsAsync(new CopyFeatureClassNode(),
            new { source = "file", target = "file", targetFileName = "stops.gpkg", targetFeatureClass = "stops" }, _credentials, _store, item));

        Assert.Equal(2, result.Json["copied"]!.GetValue<int>());
        Assert.Equal("stops.gpkg", result.Json["fileName"]!.GetValue<string>());
        var features = await ReadFileAsync(result);
        Assert.Equal(["A", "B"], features.Select(f => f.Json["properties"]!["name"]!.ToString()).Order());
        // the GeoJSON dataset of gView has text fields only, and Copy takes the schema of its source
        Assert.Equal("2", features.Single(f => f.Json["properties"]!["name"]!.ToString() == "B").Json["properties"]!["rank"]!.ToString());
    }

    [Fact]
    public async Task Copy_loads_a_file_into_a_credential_once_per_item()
    {
        var target = Path.Combine(_folder, "target.gpkg");
        new gView.DataSources.GeoPackage.GeoPackageDataset().Create(target);
        _credentials["target"] = new GisDatasourceCredential { Type = GisDatasourceType.GeoPackage, ConnectionString = target, AllowSchemaChanges = true };
        var first = await WriteFileAsync(new { target = "file", fileName = "a.zip", featureClass = "stops" }, Stops());

        var result = Assert.Single(await FakeNodeContext.RunItemsAsync(new CopyFeatureClassNode(),
            new { source = "file", targetCredentialId = "target", targetFeatureClass = "imported" }, _credentials, _store, first));

        Assert.Equal(3, result.Json["copied"]!.GetValue<int>());
        Assert.False(result.Binary.ContainsKey("data"));
        var read = await FakeNodeContext.RunItemsAsync(new ReadFeaturesNode(), new { credentialId = "target", featureClass = "imported", output = "count" }, _credentials, _store, new PipeItem());
        Assert.Equal(3, Assert.Single(read).Json["count"]!.GetValue<int>());
    }

    [Fact]
    public async Task Copy_into_a_new_file_does_not_append()
    {
        var item = await AttachAsync("stops.geojson", Encoding.UTF8.GetBytes(GeoJson));

        var error = await Assert.ThrowsAsync<PipeException>(() => FakeNodeContext.RunItemsAsync(new CopyFeatureClassNode(),
            new { source = "file", target = "file", mode = "append" }, _credentials, _store, item));

        Assert.Contains("nothing to append", error.Message);
    }

    #endregion

    #region ZIP and schema guess

    [Fact]
    public void A_zip_entry_outside_the_archive_is_refused()
    {
        var zip = Path.Combine(_folder, "evil.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("../outside.txt").Open());
            writer.Write("x");
        }

        var error = Assert.Throws<PipeException>(() => GisFiles.Unzip(zip, Path.Combine(_folder, "out")));

        Assert.Contains("outside the archive", error.Message);
        Assert.False(File.Exists(Path.Combine(_folder, "outside.txt")));
    }

    [Fact]
    public void A_zip_with_too_many_entries_is_refused()
    {
        var zip = Path.Combine(_folder, "many.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            for (var i = 0; i <= GisFiles.MaxEntries; i++)
            {
                archive.CreateEntry($"{i}.txt");
            }
        }

        var error = Assert.Throws<PipeException>(() => GisFiles.Unzip(zip, Path.Combine(_folder, "out")));

        Assert.Contains("entries", error.Message);
    }

    [Fact]
    public async Task The_guess_widens_numbers_and_falls_back_to_text()
    {
        PipeItem Item(JsonObject properties) => new(new JsonObject
        {
            ["type"] = "Feature",
            ["geometry"] = new JsonObject { ["type"] = "Point", ["coordinates"] = new JsonArray(16, 48) },
            ["properties"] = properties
        });
        var items = new[]
        {
            Item(new JsonObject { ["a"] = 1, ["b"] = "x", ["c"] = 3_000_000_000L, ["d"] = true, ["e"] = null }),
            Item(new JsonObject { ["a"] = 2.5, ["b"] = 5, ["c"] = 1, ["d"] = false, ["e"] = "long text" })
        };

        var schema = await GisSchemaGuess.FromInputAsync(new GisInput(null!, items, false), "t", 31256, CancellationToken.None);

        var types = schema["fields"]!.AsArray().ToDictionary(f => f!["name"]!.ToString(), f => f!["type"]!.ToString());
        Assert.Equal("double", types["a"]);
        Assert.Equal("text", types["b"]);
        Assert.Equal("bigInteger", types["c"]);
        Assert.Equal("boolean", types["d"]);
        Assert.Equal("text", types["e"]);
        Assert.Equal(9, schema["fields"]!.AsArray().Single(f => f!["name"]!.ToString() == "e")!["size"]!.GetValue<int>());
        Assert.Equal("point", schema["geometryType"]!.ToString());
        Assert.Equal(31256, schema["srs"]!.GetValue<int>());
    }

    [Fact]
    public void The_format_comes_from_the_extension()
    {
        Assert.Equal(GisFileFormat.GeoPackage, GisFiles.FormatOf("a.GPKG"));
        Assert.Equal(GisFileFormat.Shape, GisFiles.FormatOf("a.zip"));
        Assert.Equal(GisFileFormat.GeoJson, GisFiles.FormatOf("a.json"));
        Assert.Equal(GisFileFormat.Gml, GisFiles.FormatOf("a.xml"));
        Assert.Equal(GisFileFormat.Kml, GisFiles.FormatOf("a.KMZ"));
        Assert.Equal(GisFileFormat.Dxf, GisFiles.FormatOf("a.dxf"));
        Assert.Equal(GisFileFormat.Auto, GisFiles.FormatOf("a.csv"));
        Assert.Equal("a.kmz", GisFiles.TargetFileName("a.kmz", "x", GisFileFormat.Kml));
        Assert.Equal("a.kml", GisFiles.TargetFileName("a.gpkg", "x", GisFileFormat.Kml));
        Assert.Equal("x.dxf", GisFiles.TargetFileName("", "x", GisFileFormat.Dxf));
        Assert.Equal("lines.zip", GisFiles.TargetFileName("lines.shp", "x", GisFileFormat.Shape));
        Assert.Equal("x.gpkg", GisFiles.TargetFileName("", "x", GisFileFormat.GeoPackage));
        Assert.Equal("evil.gpkg", GisFiles.TargetFileName("../../evil.gpkg", "x", GisFileFormat.GeoPackage));
    }

    #endregion
}
