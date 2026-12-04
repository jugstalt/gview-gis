using gView.DataSources.Gml.Wfs;
using gView.Framework.Core.Data;
using gView.Framework.Data.Filters;
using gView.Framework.Geometry;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;

namespace gView.DataSources.Files.Tests;

public class WfsClientTests
{
    [Fact]
    public void WhereClauseBecomesFes20()
    {
        var filter = WfsFilterWriter.Write(WfsFilterWriter.Where("name = 'A' and (lanes >= 2 or name like 'B%') and code in ('1', '2') and x is not null"),
            null, null, null, false, WfsClientVersion.V200)!;

        Assert.Contains("<fes:PropertyIsEqualTo><fes:ValueReference>name</fes:ValueReference><fes:Literal>A</fes:Literal></fes:PropertyIsEqualTo>", filter);
        Assert.Contains("<fes:PropertyIsGreaterThanOrEqualTo><fes:ValueReference>lanes</fes:ValueReference><fes:Literal>2</fes:Literal>", filter);
        Assert.Contains("<fes:PropertyIsLike wildCard=\"%\" singleChar=\"_\" escapeChar=\"\\\">", filter);
        Assert.Contains("<fes:Not><fes:PropertyIsNull><fes:ValueReference>x</fes:ValueReference></fes:PropertyIsNull></fes:Not>", filter);
        Assert.Contains("<fes:Literal>1</fes:Literal>", filter);
    }

    [Fact]
    public void EnvelopeBecomesBboxNorthingFirstWhereTheSrsSaysSo()
    {
        var filter = WfsFilterWriter.Write(null, new Envelope(16, 48, 17, 49), "geom", "urn:ogc:def:crs:EPSG::4326", true, WfsClientVersion.V110)!;

        Assert.Contains("<ogc:BBOX><ogc:PropertyName>geom</ogc:PropertyName><gml:Envelope srsName=\"urn:ogc:def:crs:EPSG::4326\"><gml:lowerCorner>48 16</gml:lowerCorner><gml:upperCorner>49 17</gml:upperCorner>", filter);
    }

    [Fact]
    public void WhatCql2CantSayIsRefused()
        => Assert.Throws<ArgumentException>(() => WfsFilterWriter.Write(WfsFilterWriter.Where("a + 1 = 2"), null, null, null, false, WfsClientVersion.V200));

    [Fact]
    public async Task FeaturesComePageByPageWithTheFilter()
    {
        using var server = new FakeWfs(total: 5);
        var dataset = new WfsDataset();
        await dataset.SetConnectionString($"url={server.Url};pagesize=2");
        Assert.True(await dataset.Open(), dataset.LastErrorMessage);

        var element = await dataset.Element("app:stops");
        var featureClass = Assert.IsAssignableFrom<WfsFeatureClass>(element.Class);
        Assert.Equal(FieldType.integer, featureClass.FindField("rank").type);
        Assert.Equal("geom", featureClass.GeometryProperty);
        Assert.Equal(5, await featureClass.CountFeatures());

        var ranks = new List<int>();
        using (var cursor = await featureClass.GetFeatures(new QueryFilter { SubFields = "*" }))
        {
            while (await cursor.NextFeature() is { } feature)
            {
                ranks.Add((int)feature["rank"]);
            }
        }
        Assert.Equal([1, 2, 3, 4, 5], ranks);
        Assert.Equal(["0", "2", "4"], server.StartIndexes);

        using (var cursor = await featureClass.GetFeatures(new QueryFilter { SubFields = "*", WhereClause = "rank = 3" }))
        {
            while (await cursor.NextFeature() is not null)
            {
            }
        }
        Assert.Contains("PropertyIsEqualTo", server.LastFilter);
    }

    /// <summary>A WFS 2.0 on localhost with one feature type of <paramref name="total"/> points, paging.</summary>
    private sealed class FakeWfs : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly int _total;
        private readonly Task _loop;

        public FakeWfs(int total)
        {
            _total = total;
            var port = FreePort();
            Url = $"http://localhost:{port}/wfs";
            _listener.Prefixes.Add($"http://localhost:{port}/");
            _listener.Start();
            _loop = Task.Run(Loop);
        }

        public string Url { get; }

        public List<string> StartIndexes { get; } = new();

        public string LastFilter { get; private set; } = "";

        static private int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private async Task Loop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }
                var query = HttpUtility.ParseQueryString(context.Request.Url!.Query);
                var body = query["REQUEST"] switch
                {
                    "GetCapabilities" => Capabilities(),
                    "DescribeFeatureType" => Schema(),
                    "GetFeature" => Features(query),
                    _ => "<ExceptionReport><Exception>unknown request</Exception></ExceptionReport>"
                };
                var bytes = Encoding.UTF8.GetBytes(body);
                context.Response.ContentType = "text/xml";
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        private string Capabilities() => $"""
            <wfs:WFS_Capabilities version="2.0.0" xmlns:wfs="http://www.opengis.net/wfs/2.0" xmlns:ows="http://www.opengis.net/ows/1.1" xmlns:xlink="http://www.w3.org/1999/xlink" xmlns:app="http://example.com/app">
              <ows:OperationsMetadata>
                <ows:Operation name="GetFeature"><ows:DCP><ows:HTTP><ows:Get xlink:href="{Url}?"/></ows:HTTP></ows:DCP></ows:Operation>
                <ows:Operation name="DescribeFeatureType"><ows:DCP><ows:HTTP><ows:Get xlink:href="{Url}?"/></ows:HTTP></ows:DCP></ows:Operation>
                <ows:Constraint name="ImplementsResultPaging"><ows:NoValues/><ows:DefaultValue>TRUE</ows:DefaultValue></ows:Constraint>
                <ows:Constraint name="CountDefault"><ows:NoValues/><ows:DefaultValue>1000</ows:DefaultValue></ows:Constraint>
              </ows:OperationsMetadata>
              <wfs:FeatureTypeList>
                <wfs:FeatureType>
                  <wfs:Name>app:stops</wfs:Name><wfs:Title>Stops</wfs:Title>
                  <wfs:DefaultCRS>urn:ogc:def:crs:EPSG::4326</wfs:DefaultCRS>
                  <ows:WGS84BoundingBox><ows:LowerCorner>16 48</ows:LowerCorner><ows:UpperCorner>17 49</ows:UpperCorner></ows:WGS84BoundingBox>
                </wfs:FeatureType>
              </wfs:FeatureTypeList>
            </wfs:WFS_Capabilities>
            """;

        static private string Schema() => """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:gml="http://www.opengis.net/gml/3.2" xmlns:app="http://example.com/app" targetNamespace="http://example.com/app" elementFormDefault="qualified">
              <xs:element name="stops" type="app:stopsType" substitutionGroup="gml:AbstractFeature"/>
              <xs:complexType name="stopsType"><xs:complexContent><xs:extension base="gml:AbstractFeatureType"><xs:sequence>
                <xs:element name="rank" type="xs:int" minOccurs="0"/>
                <xs:element name="name" type="xs:string" minOccurs="0"/>
                <xs:element name="geom" type="gml:PointPropertyType" minOccurs="0"/>
              </xs:sequence></xs:extension></xs:complexContent></xs:complexType>
            </xs:schema>
            """;

        private string Features(System.Collections.Specialized.NameValueCollection query)
        {
            if (query["RESULTTYPE"] == "hits")
            {
                return $"""<wfs:FeatureCollection xmlns:wfs="http://www.opengis.net/wfs/2.0" numberMatched="{_total}" numberReturned="0"/>""";
            }
            var start = int.Parse(query["STARTINDEX"] ?? "0");
            var count = int.Parse(query["COUNT"] ?? "1000");
            StartIndexes.Add(query["STARTINDEX"] ?? "");
            LastFilter = query["FILTER"] ?? "";
            var members = new StringBuilder();
            for (var i = start; i < Math.Min(_total, start + count); i++)
            {
                members.Append($"""
                    <wfs:member><app:stops gml:id="stops.{i + 1}"><app:rank>{i + 1}</app:rank><app:name>Stop {i + 1}</app:name>
                    <app:geom><gml:Point gml:id="p{i + 1}" srsName="urn:ogc:def:crs:EPSG::4326"><gml:pos>48.{i} 16.{i}</gml:pos></gml:Point></app:geom></app:stops></wfs:member>
                    """);
            }
            var returned = Math.Max(0, Math.Min(_total, start + count) - start);
            return $"""
                <wfs:FeatureCollection xmlns:wfs="http://www.opengis.net/wfs/2.0" xmlns:gml="http://www.opengis.net/gml/3.2" xmlns:app="http://example.com/app" numberMatched="{_total}" numberReturned="{returned}">
                {members}
                </wfs:FeatureCollection>
                """;
        }

        public void Dispose()
        {
            _listener.Stop();
            _listener.Close();
            _loop.Wait(TimeSpan.FromSeconds(5));
        }
    }
}
