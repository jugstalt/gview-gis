using gView.Framework.Common;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Plugins;
using gView.Pipe.Plugins.Gis.FeatureSets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// Points gView at the folder this plugin was loaded from: the PlugInManager looks for the data sources
/// there instead of in the folder of the host (gview-pipe ADR 0044). Brings the geometries of record sets (WKB) and
/// the sets Read Features reads on demand (gview-pipe ADR 0049), and the projection for the map (gview-pipe ADR 0052).
/// </summary>
public sealed class GisPluginStartup : IPipePluginStartup
{
    public void ConfigureServices(IServiceCollection services)
    {
        PlugInManager.PluginDirectory = Path.GetDirectoryName(typeof(GisPluginStartup).Assembly.Location);
        PlugInManager.InitSilent = true;
        SystemInfo.RegisterApplicationEnvironment(SystemInfo.App.Command);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPipeRecordBinaryConverter, GisWkbConverter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPipeRecordSource, GisRecordSource>());
        // the map of the data inspector draws other srs than 4326 (gview-pipe ADR 0052)
        services.AddSingleton<IPipeGeometryPreview, GisGeometryPreview>();
        // Render Map and Seed Tile Cache: one client per gView Server keeps its token (ADR 0013)
        services.TryAddSingleton<IGisServerConnector, GisServerConnector>();

        // temp folders of files that a stopped service left behind (ADR 0010)
        GisTempFolder.CleanUp(TimeSpan.FromDays(1));
    }
}
