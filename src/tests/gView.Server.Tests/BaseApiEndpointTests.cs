using gView.Server.EndPoints.GeoJsonService;

namespace gView.Server.Tests;

/// <summary>
/// The operation of a GeoJson services url decides the right a user needs: the layer id must not be taken as operation
/// </summary>
public class BaseApiEndpointTests
{
    [Theory]
    [InlineData("/geojsonservice/v1/services/sqlite/net/query/0", "query")]
    [InlineData("/geojsonservice/v1/services/net/features/12", "features")]
    [InlineData("/geojsonservice/v1/services/sqlite/net/map", "map")]
    [InlineData("/geojsonservice/v1/services/sqlite/net/legend", "legend")]
    [InlineData("/geojsonservice/v1/services/sqlite/net/capabilities", "capabilities")]
    [InlineData("", "")]
    public void RequestMethod_IsTheOperation_NotTheLayerId(string path, string method)
        => Assert.Equal(method, BaseApiEndpoint.RequestMethod(path));
}
