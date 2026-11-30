using System.Runtime.CompilerServices;
using gView.Framework.Common;

namespace gView.Interoperability.OGC.Tests;

/// <summary>
/// Symbols and map images (WMS) need a registered <c>GraphicsEngine.Current.Engine</c>.
/// </summary>
internal static class TestSetup
{
    [ModuleInitializer]
    internal static void RegisterGraphicsEngine()
    {
        if (gView.GraphicsEngine.Current.Engine == null)
        {
            SystemInfo.RegisterDefaultGraphicEngines();
        }
    }
}
